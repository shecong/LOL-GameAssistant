using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using Newtonsoft.Json.Linq;
using System.Net;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class RewardCollectionTests
{
    [Theory]
    [InlineData(1, 1, 1, true)]
    [InlineData(2, 1, 2, true)]
    [InlineData(2, 2, 2, true)]
    [InlineData(2, 1, 1, false)]
    [InlineData(3, 1, 2, false)]
    [InlineData(0, 1, 1, false)]
    [InlineData(1, 2, 2, false)]
    public async Task ClaimAllIncludesEveryRewardWhenNoCandidatesMustBeExcluded(int count, int minimum, int maximum, bool canClaimAll)
    {
        var lcu = new Sender();
        var ids = Enumerable.Range(1, count).Select(i => "reward" + i).ToArray();
        lcu.Data["/lol-rewards/v1/grants"] = new JArray(new JObject
        {
            ["info"] = new JObject { ["id"] = "grant", ["status"] = "PENDING_SELECTION" },
            ["rewardGroup"] = new JObject
            {
                ["id"] = "group",
                ["selectionStrategyConfig"] = new JObject { ["minSelectionsAllowed"] = minimum, ["maxSelectionsAllowed"] = maximum },
                ["rewards"] = new JArray(ids.Select(id => new JObject { ["id"] = id }))
            }
        }).ToString();
        lcu.Data["/lol-rso-auth/v1/authorization"] = "{}";
        var service = new LcuClientFeatureService(lcu);
        var scan = await service.ScanRewardsAsync();
        Assert.Equal(!canClaimAll, Assert.Single(scan.Rewards).RequiresSelection);
        var result = await service.ClaimAllPendingRewardsAsync();
        Assert.Equal(canClaimAll, result.Succeeded);
        if (canClaimAll)
        {
            Assert.Equal("/lol-rewards/v1/grants/grant/select", Assert.Single(lcu.Writes));
            Assert.Equal(ids, JObject.Parse(Assert.Single(lcu.Bodies))["selections"]!.Values<string>());
        }
        else Assert.Empty(lcu.Writes);
    }

    [Fact]
    public async Task ScanIncludesDailyBoxAndEveryBattlePassLevelWithoutWriting()
    {
        var lcu = new Sender();
        lcu.Data["/lol-event-hub/v1/events"] = "[{\"eventId\":\"pass\",\"eventInfo\":{\"eventName\":\"测试战令\"}}]";
        lcu.Data[Root + "/progress"] = "{\"level\":2,\"totalLevels\":3}";
        lcu.Data[Root + "/items"] = "[{\"threshold\":1,\"rewardOptions\":[{\"rewardName\":\"精粹\",\"state\":\"Selected\"}]},{\"threshold\":2,\"rewardOptions\":[{\"rewardName\":\"箱子\",\"state\":\"Unlocked\"}]},{\"threshold\":3,\"rewardOptions\":[{\"rewardName\":\"法球\",\"state\":\"Locked\"}]}]";
        lcu.Data[Root + "/unclaimed-rewards"] = "{\"rewardsCount\":1}";
        using var http = new HttpClient(new MallHandler());
        var scan = await new LcuClientFeatureService(lcu, rewardHttpClient: http).ScanRewardsAsync();
        Assert.Equal(2, scan.Rewards.Count);
        Assert.All(scan.Rewards, reward => Assert.False(reward.RequiresSelection));
        string detail = Assert.Single(scan.Sources, s => s.Source == "测试战令").Message;
        Assert.Contains("第 1 级", detail); Assert.Contains("已领取", detail);
        Assert.Contains("第 2 级", detail); Assert.Contains("第 3 级", detail);
        Assert.Contains(scan.Sources, s => s.Source == "好运魄罗");
        Assert.Empty(lcu.Writes);
    }

    [Fact]
    public async Task DailyClaimUsesOnlyFreePaymentAndChecksBusinessResponseAndRemaining()
    {
        var handler = new MallHandler();
        using var http = new HttpClient(handler);
        var service = new LcuClientFeatureService(new Sender(), rewardHttpClient: http);
        var result = await service.ClaimRewardAsync("mall:daily-essence", []);
        Assert.True(result.Succeeded); Assert.Contains("领取完成", result.Message);
        Assert.Equal(1, handler.Claims);
        Assert.False((await service.ClaimRewardAsync("mall:daily-essence", [])).Succeeded);
        Assert.Equal(1, handler.Claims);
    }

    [Fact]
    public async Task MallBusinessFailureIsNotTreatedAsSuccessOrRetried()
    {
        var handler = new MallHandler { RejectClaim = true };
        using var http = new HttpClient(handler);
        var service = new LcuClientFeatureService(new Sender(), rewardHttpClient: http);
        Assert.False((await service.ClaimRewardAsync("mall:daily-essence", [])).Succeeded);
        Assert.Equal(1, handler.Claims);
    }

    [Fact]
    public async Task UnavailableSourceDoesNotHideOtherRewards()
    {
        var lcu = new Sender(); lcu.Data["/lol-event-hub/v1/events"] = "invalid";
        using var http = new HttpClient(new MallHandler());
        var scan = await new LcuClientFeatureService(lcu, rewardHttpClient: http).ScanRewardsAsync();
        Assert.Single(scan.Rewards);
        Assert.Contains(scan.Sources, s => s.Source == "战令" && s.Message.Contains("未完成"));
    }

    [Fact]
    public async Task StaleOrLockedBattlePassCannotBeClaimed()
    {
        var lcu = new Sender();
        lcu.Data["/lol-event-hub/v1/events"] = "[{\"eventId\":\"pass\"}]";
        lcu.Data[Root + "/unclaimed-rewards"] = "{\"rewardsCount\":0}";
        var service = new LcuClientFeatureService(lcu);
        Assert.False((await service.ClaimRewardAsync("event:pass", [])).Succeeded);
        Assert.False((await service.ClaimRewardAsync("event:foreign", [])).Succeeded);
        Assert.Empty(lcu.Writes);
        lcu.Data[Root + "/unclaimed-rewards"] = "{\"rewardsCount\":1}";
        Assert.True((await service.ClaimRewardAsync("event:pass", [])).Succeeded);
        Assert.Equal(Root + "/claim-all", Assert.Single(lcu.Writes));
    }

    [Fact]
    public async Task UnsupportedRegionNeverSendsTencentRequest()
    {
        var lcu = new Sender(); lcu.Data["/lol-rso-auth/v1/authorization"] = "{\"currentPlatformId\":\"UNKNOWN\"}";
        var handler = new MallHandler(); using var http = new HttpClient(handler);
        var result = await new LcuClientFeatureService(lcu, rewardHttpClient: http).ClaimRewardAsync("mall:daily-essence", []);
        Assert.False(result.Succeeded); Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task MissingRelayStillShowsPublicCatalogsWithoutGrantingRewards()
    {
        var lcu = new Sender();
        lcu.Data["/lol-tencent-cookie-relay/v1/tft-cookies"] = "{}";
        var handler = new TokenMallHandler();
        using var http = new HttpClient(handler);
        var scan = await new LcuClientFeatureService(lcu, http, new Rpc()).ScanRewardsAsync();
        Assert.Contains(scan.Sources, s => s.Source == "商城每日精粹箱" && s.Message.Contains("商城登录信息"));
        Assert.Contains(scan.Sources, s => s.Source == "好运魄罗" && s.Message.Contains("官方月表"));
        Assert.Contains(scan.Sources, s => s.Source == "掌盟活动目录" && s.Message.Contains("目录读取完成"));
        Assert.Null(handler.Cookie);
        Assert.Empty(scan.Rewards);
        Assert.Empty(lcu.Writes);
    }

    [Fact]
    public async Task TemporaryRelayGapRecoversBeforeReadingDailyCount()
    {
        var lcu = new Sender { MissingFirstRelay = true };
        var handler = new MallHandler();
        using var http = new HttpClient(handler);
        var scan = await new LcuClientFeatureService(lcu, rewardHttpClient: http).ScanRewardsAsync();
        Assert.Contains(scan.Rewards, r => r.GrantId == "mall:daily-essence");
        Assert.Equal(0, handler.Claims);
    }

    [Fact]
    public async Task TokenRelayUsesQqNumberFromRpcsAsMallRoleAndTokenCookie()
    {
        // 16.24 客户端把商城登录态从 uin/skey 换成 lol.qq.com 开放令牌；roleid 仍必须是 QQ 号。
        var lcu = new Sender();
        lcu.Data["/lol-tencent-cookie-relay/v1/tft-cookies"] =
            "{\"https://lol.qq.com\":{\"access_token\":\"82C36DD9\",\"openid\":\"1D868BAE\",\"appid\":\"1110657564\",\"acctype\":\"qc\"}}";
        var handler = new TokenMallHandler();
        using var http = new HttpClient(handler);
        var scan = await new LcuClientFeatureService(lcu, http, new Rpc()).ScanRewardsAsync();
        Assert.Contains(scan.Rewards, r => r.GrantId == "mall:daily-essence");
        Assert.Equal("access_token=82C36DD9; openid=1D868BAE; appid=1110657564; acctype=qc", handler.Cookie);
        Assert.Equal("2395547393", handler.RoleId);
        Assert.Contains(scan.Sources, s => s.Source == "好运魄罗" && s.Message.Contains("账号查询未完成"));
        Assert.Contains(scan.Sources, s => s.Source == "好运魄罗" && s.Message.Contains("猎人赏银 × 30"));
        Assert.DoesNotContain(scan.Rewards, r => r.GrantId.StartsWith("poro:"));
        Assert.Empty(lcu.Writes);
    }

    [Fact]
    public void ChampionInventoryDoesNotTreatMissingResponsesAsUnowned()
    {
        var icons = JArray.Parse("[{itemId:7124,ownershipType:'OWNED'}]");
        var emotes = JArray.Parse("[{itemId:5071,ownershipType:'OWNED'}]");
        Assert.Equal("库存未确认", LcuClientFeatureService.ChampionInventory(null, emotes));
        Assert.Equal("库存未确认", LcuClientFeatureService.ChampionInventory(icons, new JArray()));
        Assert.Equal("库存未见：总决赛图标、总决赛表情", LcuClientFeatureService.ChampionInventory(icons, emotes));
        icons.Add(JObject.Parse("{itemId:7356,ownershipType:'OWNED'}"));
        emotes.Add(JObject.Parse("{itemId:5237,ownershipType:'OWNED'}"));
        Assert.Equal("四件均已拥有", LcuClientFeatureService.ChampionInventory(icons, emotes));
    }

    [Fact]
    public void PalmEstimateExcludesRemakesDuplicatesAndPractice()
    {
        var row = JObject.Parse("{gameId:1,gameCreation:1796976000000,gameType:'MATCHED_GAME',queueId:2400,gameDuration:900,participants:[{stats:{win:true,gameEndedInEarlySurrender:false}}]}");
        var practice = (JObject)row.DeepClone(); practice["gameId"] = 2; practice["gameType"] = "CUSTOM_GAME";
        var remake = (JObject)row.DeepClone(); remake["gameId"] = 3; remake["gameDuration"] = 100;
        var old = (JObject)row.DeepClone(); old["gameId"] = 4; old["gameCreation"] = 1;
        Assert.Equal((1, 1), LcuClientFeatureService.CountPalmGames(new JArray(row, row.DeepClone(), practice, remake, old), 19));
    }

    private const string Root = "/lol-event-hub/v1/events/pass/reward-track";

    private sealed class Sender : ILcuRequestSender
    {
        public Dictionary<string, string> Data { get; } = new()
        {
            ["/lol-rewards/v1/grants"] = "[]",
            ["/lol-event-hub/v1/events"] = "[]",
            ["/lol-rso-auth/v1/authorization"] = "{\"currentPlatformId\":\"HN1\"}",
            ["/lol-tencent-cookie-relay/v1/tft-cookies"] = "{\"https://apps.game.qq.com\":{\"uin\":\"o0012345\",\"skey\":\"dummy\"}}"
        };

        public List<string> Writes { get; } = [];
        public List<string> Bodies { get; } = [];

        public bool MissingFirstRelay;
        public Task<string?> GetStringAsync(string endpoint, CancellationToken cancellationToken = default)
        {
            if (MissingFirstRelay && endpoint == "/lol-tencent-cookie-relay/v1/tft-cookies")
            {
                MissingFirstRelay = false;
                return Task.FromResult<string?>("{}");
            }
            return Task.FromResult(Data.GetValueOrDefault(endpoint));
        }

        public Task<byte[]?> GetBytesAsync(string endpoint, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);

        public Task<bool> PostAsync(string endpoint, string jsonBody, CancellationToken cancellationToken = default)
        { Writes.Add(endpoint); Bodies.Add(jsonBody); Data[Root + "/unclaimed-rewards"] = "{\"rewardsCount\":0}"; return Task.FromResult(true); }

        public Task<bool> PutAsync(string endpoint, string jsonBody, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> PatchAsync(string endpoint, string jsonBody, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> DeleteAsync(string endpoint, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Rpc : ITencentClientRpc
    {
        public Task<TencentClientIdentity> GetIdentityAsync(CancellationToken token) =>
            Task.FromResult(new TencentClientIdentity("1", "2395547393", 257));

        public Task<TencentRewardSignature> SignRewardAsync(string stage, TencentClientIdentity expected, CancellationToken token) =>
            Task.FromResult(new TencentRewardSignature("1", 1, new string('a', 32)));
    }

    private sealed class TokenMallHandler : HttpMessageHandler
    {
        public string? Cookie, RoleId;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "mlol.qt.qq.com")
                return Task.FromResult(Json("{\"code\":0,\"data\":{\"result\":0,\"next\":\"0\",\"feedsInfo\":[]}}"));
            if (request.RequestUri.Host == "lol.qq.com")
            {
                Assert.False(request.Headers.Contains("Cookie"));
                if (!request.RequestUri.AbsolutePath.Contains("LOL_SignInReward"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                string month = Path.GetFileNameWithoutExtension(request.RequestUri.AbsolutePath)[^6..];
                return Task.FromResult(Json("var LOLSignInReward = {date:" + month + ", 'stage-reward':[{stage:1,rewards:[{name:'猎人赏银',amount:30}]}]};"));
            }
            Assert.Equal("apps.game.qq.com", request.RequestUri.Host);
            var query = request.RequestUri.Query.TrimStart('?').Split('&').Select(s => s.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));
            Cookie = request.Headers.GetValues("Cookie").Single();
            RoleId = query["roleid"];
            return Task.FromResult(Json(query["_service"] == "goods.hs.items"
                ? "{\"result\":0,\"data\":{\"goods\":[{\"userLeft\":1}]}}" : "{\"result\":0}"));
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private sealed class MallHandler : HttpMessageHandler
    {
        public int Claims, Requests;
        public bool RejectClaim;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (request.RequestUri!.Host == "mlol.qt.qq.com")
            {
                Assert.Equal(HttpMethod.Get, request.Method); Assert.False(request.Headers.Contains("Cookie"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("{\"code\":0,\"data\":{\"result\":0,\"next\":\"0\",\"feedsInfo\":[]}}") });
            }
            Assert.Equal("apps.game.qq.com", request.RequestUri!.Host);
            Assert.Contains("skey=dummy", request.Headers.GetValues("Cookie").Single());
            var query = request.RequestUri.Query.TrimStart('?').Split('&').Select(s => s.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));
            Assert.Equal("1", query["areaid"]); Assert.Equal("12345", query["roleid"]);
            string body;
            if (query["_service"] == "goods.hs.items") body = $"{{\"result\":0,\"data\":{{\"goods\":[{{\"userLeft\":{(Claims == 0 || RejectClaim ? 1 : 0)}}}]}}}}";
            else if (query["_service"] == "goods.hs.res") body = "{\"data\":{\"sfileMD5\":\"version\"}}";
            else
            {
                Assert.Equal("buy.plug.svr.sysc_ext", query["_service"]);
                Assert.Equal("8", query["paytype"]); Assert.Equal("338943", query["propid"]);
                Assert.Equal("1", query["buyNum"]);
                var extra = JObject.Parse(query["appext"]);
                Assert.Equal(0, extra.Value<int>("user_price")); Assert.Equal("version", extra.Value<string>("sfileMD5"));
                Claims++; body = RejectClaim ? "{\"ret\":-1}" : "{\"ret\":0}";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}