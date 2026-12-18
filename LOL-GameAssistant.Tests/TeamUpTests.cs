using System.Text.Json;
using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Infrastructure.WeGame;
using Xunit;

namespace LOL_GameAssistant.Tests;

/// <summary>
/// 人才市场：9 组真实抓包回归（2026-12-03 由 pallas 钩子采集）。
/// 只要这组数据全绿，说明 key 派生 + AES 解密 + UUID 校验整条链没跑偏。
/// </summary>
public sealed class TeamUpCryptoTests
{
    public sealed record Sample(string HostId, string RoomId, string PartyId);

    public static TheoryData<Sample> RealSamples => new()
    {
        new("2951834565", "ZeA5btmzPbljRbCALyjru7UOktSNT5X2jl1da3jW08O+n/vBun+0prL/9gHki9uT", "7644b7e0-6bda-4379-a6f7-e5616ab230b6"),
        new("2481161732287264", "CqwdZcWHsKWZw13FoHI3b8EM/vM2wR62hzJcErJS6jtT+joZweDNZkyqG7RfpHEA", "e9fc6ecd-6d53-47eb-b1dd-26701dab6aab"),
        new("4012763366", "paj6QiQmS7gJEl0uR8+FagxmHKEVcGLbSwo8HS6jPTWPuGBvCoBkWfmvmu+zcRPi", "9bbbbba3-e1c7-4a2e-ac1f-814475fcdef0"),
        new("2768575327729696", "khpohVWAj2hI9TXUF02o+X7gVeARIvTJbjxnNL/K6/NnR0rI0oBLKi9DcZ4hKsH3", "4e8d8bbc-aa63-4c96-9f87-612d74ee39f2"),
        new("2278566705441248", "7BwAXYun04kv2L2yNTbdWCSqf9c1QYqrIQfhzXWnubpftzOMNUVFqx/SiyP5icUu", "c034889d-5d81-4303-97f1-a67674bd8704"),
        new("3816919235045760", "+OFAGvNigIx2xKhF97CMNopiOjAdXrkeBJqvAEaUm6A7DykVO5Jw9LdcxIexJvkp", "a4713afc-9d70-47e6-91a1-f382a6caf17f"),
        new("2930001416", "ijyRjpgI/yI66xRRQFJ7A9F2uOi2NInZrsZ0/tc34vJJcHSesBbloLfD5KbWz9yC", "287fa3f1-1139-4f76-b6ec-189eb6f13c03"),
        new("4009905380", "ois+0W6X1xngMGhTZpLZg9yIUbQ6SEcsRFmnWAeTufADLDIhVvp9bn/GYt2c8U/2", "bb03a201-12d2-4597-91b8-6d9f173226ac"),
        new("2960934728", "dNe0hjYIsMNfcFEdyo5PGSbF/oA7i7V36hq8l5oApzptu0KNiKh5YRVk7SX9Ur0U", "2f23d909-9b3a-4513-b1c7-c3bb20b2a975"),
    };

    [Theory]
    [MemberData(nameof(RealSamples))]
    public void DecryptsRealRoomId(Sample sample)
    {
        bool ok = TeamUpCrypto.TryDecryptPartyId(
            sample.RoomId, long.Parse(sample.HostId), out string partyId);

        Assert.True(ok, $"解不开 room_id（host={sample.HostId}）");
        Assert.Equal(sample.PartyId, partyId);
    }

    [Theory]
    [InlineData(2951834565L, "d41d8cd98f00b204")]        // < 2^32 → 常量
    [InlineData(4009905380L, "d41d8cd98f00b204")]        // 仍未超 2^32
    [InlineData(2481161732287264L, "f6bbf1d27e330d5d")]  // >= 2^32 → md5(host)[:16]
    public void KeyForHostMatchesObserved(long hostId, string expected)
        => Assert.Equal(expected, TeamUpCrypto.KeyForHost(hostId));

    [Fact]
    public void RejectsTamperedRoomId()
    {
        const string roomId = "ZeA5btmzPbljRbCALyjru7UOktSNT5X2jl1da3jW08O+n/vBun+0prL/9gHki9uU";
        Assert.False(TeamUpCrypto.TryDecryptPartyId(roomId, 2951834565L, out _));
    }

    [Fact]
    public void RejectsGarbageInput()
    {
        Assert.False(TeamUpCrypto.TryDecryptPartyId("", 1, out _));
        Assert.False(TeamUpCrypto.TryDecryptPartyId("not-base64!!!", 1, out _));
        Assert.False(TeamUpCrypto.TryDecryptPartyId(null, 1, out _));
    }

    [Theory]
    [InlineData("7644b7e0-6bda-4379-a6f7-e5616ab230b6", true)]
    [InlineData("7644b7e0-6bda-4379-a6f7-e5616ab230b", false)]
    [InlineData("7644b7e0x6bda-4379-a6f7-e5616ab230b6", false)]
    [InlineData("", false)]
    public void UuidShape(string value, bool expected)
        => Assert.Equal(expected, TeamUpCrypto.IsUuid(value));
}

public sealed class TeamUpRankTests
{
    [Fact]
    public void EncodeBoundariesMatchServer()
    {
        // 实测房间 max_val = 105840640 = (100 << 20) + (15 << 16)，不是单纯的 100 << 20
        Assert.Equal(105840640, TeamUpRank.Encode(100, 0));
        Assert.Equal(0, TeamUpRank.Encode(255, 0));
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(6, 2)]
    [InlineData(1, 3)]
    [InlineData(255, 0)]
    public void EncodeDecodeRoundTrip(int tier, int queue)
    {
        int value = TeamUpRank.Encode(tier, queue);
        (int decodedTier, int decodedQueue) = TeamUpRank.Decode(value);
        Assert.Equal(tier, decodedTier);
        Assert.Equal(queue, decodedQueue);
    }

    [Fact]
    public void RangeTextCoversUnlimitedPairs()
    {
        Assert.Equal("不限段位", TeamUpRank.RangeText(0, 0));
        Assert.Contains("~", TeamUpRank.RangeText(TeamUpRank.Encode(1, 3), TeamUpRank.Encode(6, 0)));
    }

    [Theory]
    [InlineData(420, "单双排")]
    [InlineData(430, "匹配模式")]
    [InlineData(450, "极地大乱斗")]
    [InlineData(2400, "海克斯大乱斗")]
    public void ModeNames(int mode, string expected)
        => Assert.Equal(expected, TeamUpMode.Name(mode));
}

public sealed class WeGameCookieTests
{
    [Fact]
    public void ParsesAndKeepsOnlyValidatedFields()
    {
        WeGameCookie? cookie = WeGameCookie.Parse(
            "tgp_id=54469493; tgp_biz_ticket=" + new string('A', 146) + "; uin=o02395547393; tgp_user_type=0");

        Assert.NotNull(cookie);
        Assert.Equal("54469493", cookie!.TgpId);
        Assert.Equal(146, cookie.Ticket.Length);
        Assert.True(cookie.IsUsable);
        Assert.Equal("tgp_id=54469493; tgp_biz_ticket=" + new string('A', 146), cookie.ToHeader());
    }

    [Fact]
    public void NormalizesTicketCase()
    {
        WeGameCookie? cookie = WeGameCookie.Parse("tgp_id=1; tgp_biz_ticket=" + new string('a', 146));
        Assert.NotNull(cookie);
        Assert.Equal(new string('A', 146), cookie!.Ticket);
    }

    [Theory]
    [InlineData("tgp_id=1; tgp_biz_ticket=ABC")]          // 太短
    [InlineData("tgp_id=1; tgp_biz_ticket=" + "Z" + "A")]
    [InlineData("")]
    public void RejectsIncompleteCookie(string raw)
    {
        WeGameCookie? cookie = WeGameCookie.Parse(raw);
        Assert.True(cookie is null || !cookie.IsUsable);
    }
}

public sealed class TeamUpRoomParserTests
{
    private const string RoomJson = """
    {
      "room_info": {
        "room_id": "jCyJbprR7hwhdJK80YV0x4uCCvz4Q8jb6I0y0q33IVC61zOSSZ5IEXCzk1aVpQ4k",
        "room_name": "来会玩的 开战绩的不要辅助",
        "mode": 420,
        "min_val": 0,
        "max_val": 104857600,
        "privacy": 0,
        "state": 1,
        "owner": 504879659,
        "owner_name": "仙女小念熙#37211",
        "area": 1,
        "create_time": "2026-12-03 18:20:51",
        "update_time": "2026-12-03 18:25:00"
      },
      "members": [
        {
          "openid": "522Sz/d1N/IWjen23l603g==",
          "roleid": "3286626263524768",
          "tgpid": "504879659",
          "name": "仙女小念熙",
          "position": "mid",
          "tier": 6,
          "queue": 2,
          "total": 120,
          "win": 66,
          "gender": 1
        }
      ]
    }
    """;

    [Fact]
    public void ParsesRoomAndPicksHostRoleId()
    {
        using JsonDocument doc = JsonDocument.Parse(RoomJson);
        TeamUpRoom? room = TeamUpRoomParser.Parse(doc.RootElement);

        Assert.NotNull(room);
        Assert.Equal(420, room!.Mode);
        Assert.Equal("单双排", room.ModeName);
        Assert.True(room.IsJoinable);
        Assert.Equal(504879659L, room.OwnerTgid);
        // 关键：host 用的是成员 roleid（64 位），不是 owner 的 10 位 QQ 号
        Assert.Equal(3286626263524768L, room.HostRoleId);

        TeamUpMember member = Assert.Single(room.Members);
        Assert.Equal("仙女小念熙", member.Name);
        Assert.Equal(0.55, member.WinRate!.Value, 3);
    }

    [Fact]
    public void ParsesRoomList()
    {
        using JsonDocument doc = JsonDocument.Parse($$"""{"total":1,"rooms":[{{RoomJson}}]}""");
        List<TeamUpRoom> rooms = TeamUpRoomParser.ParseList(doc.RootElement);
        Assert.Single(rooms);
    }

    [Fact]
    public void SkipsRoomWithoutId()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"room_info":{"room_name":"x"}}""");
        Assert.Null(TeamUpRoomParser.Parse(doc.RootElement));
    }
}

public sealed class TeamUpApiExceptionTests
{
    [Fact]
    public void ClassifiesErrorCodes()
    {
        Assert.True(new TeamUpApiException(8025004, "").IsAuthExpired);
        Assert.True(new TeamUpApiException(8000102, "").IsAuthExpired);
        Assert.True(new TeamUpApiException(8000022, "").IsRateLimited);
        Assert.False(new TeamUpApiException(8256202, "").IsAuthExpired);
        Assert.Contains("建房门槛", TeamUpApiException.Describe(8256202));
    }
}

public sealed class TeamUpCryptoEncryptTests
{
    [Theory]
    [InlineData(4012044355L)]
    [InlineData(3286626263524768L)]
    public void EncryptPartyIdRoundTripsWithVerifiedKeyDerivation(long hostId)
    {
        string partyId = Guid.NewGuid().ToString();
        string roomId = TeamUpCrypto.EncryptPartyId(partyId, hostId);

        Assert.Equal(64, roomId.Length);
        Assert.True(TeamUpCrypto.TryDecryptPartyId(roomId, hostId, out string decrypted));
        Assert.Equal(partyId, decrypted);
    }
}
