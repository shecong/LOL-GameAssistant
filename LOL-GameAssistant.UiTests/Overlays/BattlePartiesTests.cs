using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattlePartiesTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 20, 0, 0, 0, TimeSpan.Zero);
    private readonly Dictionary<string, BattleEncounterGame[]> _recent = [];

    private static GameTeamMember Player(string id, string party = "", bool bot = false) =>
        new() { Puuid = id, SummonerName = "同名", IsBot = bot, PartyId = party, TeamParticipantId = 4 };

    private BattleParties Read(GameTeamMember[] blue, GameTeamMember[]? red = null,
        int queue = 420, string mode = "CLASSIC", long current = 1000) =>
        BattleParties.Build(new ActiveGameSnapshot
        {
            GameId = current, TeamOne = blue, TeamTwo = red ?? [], QueueId = queue, GameMode = mode
        }, m => _recent.GetValueOrDefault(m.Puuid), Now);

    private static BattleEncounterGame[] Games(int count, int first = 1, int queue = 420, string mode = "CLASSIC") =>
        Enumerable.Range(first, count).Select(i => new BattleEncounterGame(i, "CN1",
            Now.AddHours(-i).ToUnixTimeMilliseconds(), queue, mode, 1800, new(22, 100, null, true))).ToArray();

    [Fact]
    public void ConfirmedPartiesStayOnTheirOwnTeamAndRetainLettersWhenRowsMove()
    {
        GameTeamMember[] blue = [Player("x"), Player("b", " left "), Player("a", "left")];
        GameTeamMember[] red = [Player("d", "r"), Player("c", "r"), Player("e", "r2"), Player("f", "r2")];
        var original = Read(blue, red);
        Assert.Equal(new[] { "A", "B", "C" }, original.Groups.Select(g => g.Label));
        Assert.Equal(new[] { 0, 1, 1 }, original.Groups.Select(g => g.TeamIndex));
        Assert.All(original.Groups, g => Assert.False(g.IsInferred));
        Assert.Null(original.Find("x"));
        Assert.Same(original.Find("a"), original.Find("b"));
        var reversed = Read(blue.Reverse().ToArray(), red.Reverse().ToArray());
        foreach (var group in original.Groups)
            foreach (string p in group.Puuids) Assert.Equal(group.Label, reversed.Find(p)?.Label);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("0000")]
    [InlineData("-1")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData(" UNKNOWN ")]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("TRUE")]
    [InlineData("N/A")]
    [InlineData("-")]
    [InlineData("0.0")]
    public void PlaceholderRoomsAndEqualParticipantIdsNeverConfirmGroups(string party) =>
        Assert.Empty(Read([Player("a", party), Player("b", party)]).Groups);

    [Fact]
    public void ASharedPlaceholderAcrossTeamsIsIgnoredWithoutHidingOtherRooms()
    {
        var groups = Read([Player("a", "bad"), Player("b", "bad"), Player("c", "good"), Player("d", "good")],
            [Player("e", "BAD"), Player("f", "BAD")]);
        Assert.Equal(new[] { "c", "d" }, Assert.Single(groups.Groups).Puuids);
    }

    [Fact]
    public void AmbiguousOrMissingIdentitiesAndBotsNeverBecomeParties()
    {
        Assert.Empty(Read([Player("a", "x"), Player("a", "x"), Player("b", "x")]).Groups);
        Assert.Empty(Read([Player("a", "x"), Player("b", "x")], [Player("a")]).Groups);
        Assert.Empty(Read([Player("a", "x"), Player("", "x")]).Groups);
        Assert.Empty(Read([Player("a", "x"), Player("bot", "x", true)]).Groups);
    }

    [Fact]
    public void AliasFormsOfOneAccountDoNotCountAsTwoPlayers()
    {
        const string owner = "a4c27300-f970-4bc6-af54-008464b8de01";
        string legacy = Guid.Parse(owner).ToString("B").ToUpperInvariant();
        Assert.Empty(Read([Player(owner, "x"), Player(legacy, "x")]).Groups);
        Assert.Empty(Read([Player(owner, "x"), Player("b", "x")], [Player(legacy)]).Groups);
        Assert.Empty(Read([Player("opaque", "x"), Player(" opaque ", "x")]).Groups);
        Assert.Single(Read([Player("opaque", owner), Player("Opaque", legacy)]).Groups);
    }

    [Theory]
    [InlineData(" CHERRY ")]
    [InlineData(" arena ")]
    public void SeparateSquadsAreExcludedEvenWithPaddedModeNames(string mode) =>
        Assert.Empty(Read([Player("a", "x"), Player("b", "x")], queue: 0, mode: mode).Groups);

    [Theory]
    [InlineData(420, 3, false)]
    [InlineData(440, 3, true)]
    [InlineData(440, 4, false)]
    [InlineData(440, 5, true)]
    [InlineData(3110, 2, false)]
    [InlineData(1700, 2, false)]
    public void ExplicitGroupsRespectQueueRules(int queue, int size, bool accepted)
    {
        var members = Enumerable.Range(1, size).Select(i => Player($"p{i}", "group")).ToArray();
        Assert.Equal(accepted, Read(members, queue: queue).Groups.Any());
    }

    [Fact]
    public void ExplicitEvidenceBlocksExpansionAndInferenceOnlyOnThatSide()
    {
        foreach (string id in new[] { "a", "b", "c", "d", "e" }) _recent[id] = Games(8);
        var result = Read([Player("a", "room"), Player("b", "room"), Player("c")], [Player("d"), Player("e")]);
        Assert.False(result.Find("a")!.IsInferred);
        Assert.Null(result.Find("c"));
        Assert.True(result.Find("e")!.IsInferred);
        Assert.NotEqual(result.Find("a")!.Label, result.Find("e")!.Label);
        Assert.Empty(Read([Player("a", "x"), Player("b", "y")]).Groups);
        Assert.Empty(Read([Player("a", "x"), Player("b"), Player("c")]).Groups);
    }

    [Fact]
    public void SuspectedGroupRequiresRepeatedDirectEvidenceAndCoverageOfLargerSample()
    {
        _recent["a"] = Games(3);
        _recent["b"] = Games(12);
        var match = Assert.Single(Read([Player("a"), Player("b")]).Groups);
        Assert.True(match.IsInferred);
        Assert.Equal(3, match.Together);
        Assert.Equal(12, match.SampleSize);
        _recent["b"] = Games(13);
        Assert.Empty(Read([Player("a"), Player("b")]).Groups);
        _recent["a"] = Games(2);
        _recent["b"] = Games(2);
        Assert.Empty(Read([Player("a"), Player("b")]).Groups);
        _recent["b"] = [.. Games(2), .. Games(2)];
        _recent["a"] = [.. Games(2), .. Games(2)];
        Assert.Empty(Read([Player("a"), Player("b")]).Groups);
    }

    [Fact]
    public void UnverifiedSameNumberOrOpposingTeamsAreNotEvidence()
    {
        _recent["a"] = Games(3);
        BattleParties Pair() => Read([Player("a"), Player("b")]);
        foreach (var game in new[]
        {
            Games(3)[0] with { Platform = "CN2" }, Games(3)[0] with { Platform = "" },
            Games(3)[0] with { Created = Now.ToUnixTimeMilliseconds() },
            Games(3)[0] with { Owner = new(11, 200, null, true) },
            Games(3)[0] with { Owner = new(11, 0, null, true) },
            Games(3)[0] with { Owner = new(11, 100, null, false) },
            Games(3)[0] with { Queue = 440 }, Games(3)[0] with { Mode = "CHERRY" }
        })
        {
            _recent["b"] = [game, .. Games(2, 2)];
            Assert.Empty(Pair().Groups);
        }
        _recent["a"] = _recent["b"] = [Games(3)[0] with { Platform = "CN2" }, .. Games(2, 2)];
        Assert.Empty(Pair().Groups);
        _recent["a"] = _recent["b"] = Games(3);
        Assert.Empty(Read([Player("a"), Player("b")], current: 2).Groups);
        Assert.Empty(Read([Player("a")], [Player("b")]).Groups);
    }

    [Fact]
    public void DiscardOpponentsAndExpiredOrOutOfWindowGames()
    {
        _recent["a"] = Games(6);
        _recent["b"] = [.. Games(3), .. Games(3, 4).Select(g => g with { Owner = new(7, 200, null, false) })];
        Assert.Empty(Read([Player("a"), Player("b")]).Groups);
        _recent["a"] = _recent["b"] = Games(10, 800);
        Assert.Empty(Read([Player("a"), Player("b")]).Groups);
        _recent["a"] = [.. Games(20), .. Games(8, 81)];
        _recent["b"] = Games(8, 81);
        Assert.Empty(Read([Player("a"), Player("b")]).Groups);
    }

    [Fact]
    public void LegacyWholeSecondsMatchOnlyWithinTheSameSecond()
    {
        GameTeamMember[] pair = [Player("a"), Player("b")];
        _recent["a"] = Games(3);
        _recent["b"] = Games(3).Select(g => g with { Created = g.Created + 600 }).ToArray();
        Assert.Equal(3, Assert.Single(Read(pair).Groups).Together);
        _recent["a"] = Games(3).Select(g => g with { Created = g.Created + 1 }).ToArray();
        Assert.Empty(Read(pair).Groups);
        _recent["a"] = Games(3);
        _recent["b"] = Games(3).Select(g => g with { Created = g.Created - 1 }).ToArray();
        Assert.Empty(Read(pair).Groups);
    }

    [Fact]
    public void WholeSecondsCannotBridgeTwoConflictingMillisecondSummaries()
    {
        _recent["a"] = Games(3, queue: 440);
        _recent["b"] = Games(6, queue: 440).Select(g => g with { Created = g.Created + 1 }).ToArray();
        _recent["c"] = _recent["b"].Select(g => g.GameId <= 3 ? g with { Created = g.Created + 1 } : g).ToArray();
        Assert.Empty(Read([Player("a"), Player("b"), Player("c")], queue: 440).Groups);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, false)]
    public void SharedGamesCannotHideFrequentOpponentsInTheGroup(int opposed, bool accepted)
    {
        _recent["a"] = Games(3 + opposed, queue: 440);
        _recent["b"] = [.. Games(3, queue: 440),
            .. Games(opposed, 4, 440).Select(g => g with { Owner = new(7, 200, null, false) })];
        _recent["c"] = Games(3, queue: 440);
        var groups = Read([Player("a"), Player("b"), Player("c")], queue: 440).Groups;
        if (accepted) Assert.Equal(3, Assert.Single(groups).Puuids.Length);
        else Assert.Empty(groups);
    }

    [Fact]
    public void PairwiseOverlapDoesNotBuildAChainOrInventASoloQueueTrio()
    {
        GameTeamMember[] members = [Player("a"), Player("b"), Player("c")];
        _recent["a"] = Games(4, queue: 440);
        _recent["b"] = Games(8, queue: 440);
        _recent["c"] = Games(4, 5, queue: 440);
        Assert.Empty(Read(members, queue: 440).Groups);
        _recent["c"] = Games(4, queue: 440);
        var triple = Assert.Single(Read(members, queue: 440).Groups);
        Assert.Equal(3, triple.Puuids.Length);
        Assert.Equal(4, triple.Together);
        foreach (var m in members) _recent[m.Puuid] = Games(8);
        Assert.Empty(Read(members).Groups);
    }

    [Fact]
    public void AramRequiresMoreEvidenceAndNeverBorrowsMayhemRecords()
    {
        GameTeamMember[] members = [Player("a"), Player("b")];
        _recent["a"] = Games(10, queue: 450, mode: "ARAM");
        _recent["b"] = Games(3, queue: 450, mode: "ARAM");
        Assert.Empty(Read(members, queue: 450, mode: "ARAM").Groups);
        _recent["b"] = Games(4, queue: 450, mode: "ARAM");
        Assert.True(Assert.Single(Read(members, queue: 450, mode: "ARAM").Groups).IsInferred);
        _recent["b"] = Games(10, queue: 450, mode: "KIWI");
        Assert.Empty(Read(members, queue: 450, mode: "ARAM").Groups);
        _recent["a"] = Games(10, queue: 2400, mode: "ARAM");
        Assert.True(Assert.Single(Read(members, queue: 2400, mode: "KIWI").Groups).IsInferred);
    }
}
