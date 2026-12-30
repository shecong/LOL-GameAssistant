using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Settings;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattleBoardTests
{
    private static GameTeamMember Member(int id, string lane, string? name = null, bool bot = false) => new()
    {
        Puuid = $"p{id}", SummonerName = name ?? $"player{id}#CN", Position = lane, IsBot = bot
    };

    private readonly GameTeamMember[] _blue =
        [Member(1, "mid"), Member(2, "TOP"), Member(3, "support"), Member(4, "JUNGLE"), Member(5, "ADC")];
    private readonly GameTeamMember[] _red =
        [Member(6, "bot"), Member(7, "jungle"), Member(8, "UTILITY"), Member(9, "MIDDLE"), Member(10, "TOP")];
    private readonly LiveScoreboardPlayer[] _scores = Enumerable.Range(1, 10)
        .Select(i => new LiveScoreboardPlayer($"player{i}#CN", $"player{i}", i <= 5 ? "ORDER" : "CHAOS",
            i, 0, 2, 10 + i, i * .5) { IsDead = i is 1 or 5 or 8 }).ToArray();

    private BattleBoard Build(int queue = 420, string mode = "CLASSIC", string? account = "p8",
        int count = 5, int expected = 0) =>
        BattleBoard.Build(new ActiveGameSnapshot
        {
            QueueId = queue, GameMode = mode, ExpectedPlayersPerTeam = expected,
            TeamOne = _blue[..count], TeamTwo = _red[..count]
        }, _scores.Where((_, i) => i % 5 < count).Reverse().ToArray(), account, _ => null);

    [Theory]
    [InlineData(420, "CLASSIC")]
    [InlineData(430, "")]
    public void OnlyCompletePositionsSortBothTeamsAndSelfStaysOnItsActualSide(int queue, string mode)
    {
        _blue[0] = Member(1, "NONE");
        _scores[0] = _scores[0] with { Position = "MID" };
        var board = Build(queue, mode);
        Assert.True(board.Aligned);
        string[] lanes = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"];
        Assert.Equal(lanes, board.Blue.Rows.Select(row => row.Lane));
        Assert.Equal(lanes, board.Red.Rows.Select(row => row.Lane));
        Assert.Equal(new[] { "p2", "p4", "p1", "p5", "p3" }, board.Blue.Rows.Select(row => row.Member.Puuid));
        Assert.Equal(new[] { "p10", "p7", "p9", "p6", "p8" }, board.Red.Rows.Select(row => row.Member.Puuid));
        Assert.False(board.Blue.HasSelf);
        Assert.True(board.Red.HasSelf);
        var self = Assert.Single(board.Red.Rows, row => row.Self);
        Assert.Same(_red[2], self.Member);
        Assert.Same(_scores[7], self.Live);
        Assert.Equal("UTILITY", self.Lane);
    }

    [Fact]
    public void NoSelfMarkForUnknownAccountDuplicatePuuidOrBot()
    {
        foreach (var account in new[] { null, "", "unknown", "player8#CN" })
        {
            var board = Build(account: account);
            Assert.False(board.Red.HasSelf || board.Blue.HasSelf);
        }
        _blue[0] = Member(8, "MID", "player1#CN");
        var ambiguous = Build();
        Assert.False(ambiguous.Red.HasSelf || ambiguous.Blue.HasSelf);
        _blue[0] = Member(1, "MID");
        _red[2] = Member(8, "UTILITY", bot: true);
        Assert.False(Build().Red.HasSelf);
    }

    [Theory]
    [InlineData("")]
    [InlineData("FILL")]
    [InlineData("TOP")]
    public void MissingOrDuplicatePositionOnOneSidePreservesBothClientOrders(string lane)
    {
        _red[0] = Member(6, lane);
        var board = Build();
        Assert.False(board.Aligned);
        Assert.Equal(_blue, board.Blue.Rows.Select(row => row.Member));
        Assert.Equal(_red, board.Red.Rows.Select(row => row.Member));
        Assert.Same(_scores[5], board.Red.Rows[0].Live);
    }

    [Fact]
    public void ConflictingPositionsAndIncompleteSixPlayerRostersNeverAlign()
    {
        var partial = Build(expected: 6);
        Assert.False(partial.Aligned);
        Assert.Equal(_blue, partial.Blue.Rows.Select(row => row.Member));
        Assert.Equal(_red, partial.Red.Rows.Select(row => row.Member));
        _scores[0] = _scores[0] with { Position = "TOP" };
        var conflict = Build();
        Assert.False(conflict.Aligned);
        Assert.Empty(conflict.Blue.Rows[0].Lane);
        Assert.Same(_scores[0], conflict.Blue.Rows[0].Live);
        Assert.Equal(_red, conflict.Red.Rows.Select(row => row.Member));
    }

    [Fact]
    public void LateTeamSizePreventsAligningTwoIncompleteRostersAndSurvivesMissingMetadata()
    {
        ActiveGameSnapshot Roster(int expected) => new()
        {
            GameId = 7, QueueId = 420, ExpectedPlayersPerTeam = expected,
            TeamOne = _blue, TeamTwo = _red
        };
        var initial = Roster(0);
        Assert.True(BattleBoard.Build(initial, null, null, _ => null).Aligned);
        var updated = BattleBoard.Supplement(initial, Roster(6));
        Assert.Equal(6, updated.ExpectedPlayersPerTeam);
        var board = BattleBoard.Build(updated, null, null, _ => null);
        Assert.False(board.Aligned);
        // 补读会把 mid、ADC 等别名标准化。按账号验证两边的行序，并校验标准化后的分路。
        Assert.Equal(_blue.Select(m => m.Puuid), board.Blue.Rows.Select(row => row.Member.Puuid));
        Assert.Equal(_red.Select(m => m.Puuid), board.Red.Rows.Select(row => row.Member.Puuid));
        Assert.Equal(new[] { "MIDDLE", "TOP", "UTILITY", "JUNGLE", "BOTTOM" }, board.Blue.Rows.Select(row => row.Lane));
        Assert.Equal(6, BattleBoard.Supplement(updated, Roster(0)).ExpectedPlayersPerTeam);
    }

    [Fact]
    public void TwoLegacyNamesMatchingOneLiveSlotCannotBorrowItsLane()
    {
        _blue[0] = Member(1, "", "player1");
        _blue[1] = Member(2, "", "player1");
        _scores[0] = _scores[0] with { RiotId = "", Position = "MID" };
        var board = Build();
        Assert.False(board.Aligned);
        Assert.All(board.Blue.Rows.Where(row => row.Member.Puuid is "p1" or "p2"), row =>
        {
            Assert.Null(row.Live);
            Assert.Empty(row.Lane);
        });
        Assert.Equal(new[] { "p3", "p4", "p5" },
            board.Blue.Rows.Where(row => row.Live != null).Select(row => row.Member.Puuid).Order());
        Assert.All(board.Red.Rows, row => Assert.Equal(row.Member.SummonerName, row.Live?.RiotId));
    }

    [Fact]
    public void MissingCombatFieldsDoNotLoseTheMatchedHeroOrLane()
    {
        _blue[0] = Member(1, "");
        _red[0] = Member(6, "");
        _scores[0] = _scores[0] with { IsDead = null, VisionScore = null, Position = "MID", ChampionName = "Ahri" };
        _scores[5] = _scores[5] with { Kills = null, CreepScore = null, Position = "ADC", ChampionName = "Jinx" };
        var board = Build();
        Assert.True(board.Aligned);
        Assert.Equal("Ahri", Assert.Single(board.Blue.Rows, r => r.Lane == "MIDDLE").Live?.ChampionName);
        Assert.Equal("Jinx", Assert.Single(board.Red.Rows, r => r.Lane == "BOTTOM").Live?.ChampionName);
    }

    [Fact]
    public void ClassicRepaintsOnlyWhenAnIndividualDisplayedVisionValueChanges()
    {
        var before = _scores[..2].Select(s => s with { VisionScore = 1.1 }).ToArray();
        var after = before.Select(s => s with { VisionScore = 1.4 }).ToArray();
        // 全队合计取整从 2 变为 3，但两个玩家显示的都是 1。
        Assert.True(BattleOverlayController.SameDisplayedScores(before, after, BattleOverlayLayout.Classic));
        after[1] = after[1] with { VisionScore = 1.6 };
        Assert.False(BattleOverlayController.SameDisplayedScores(before, after, BattleOverlayLayout.Classic));
        after[1] = after[1] with { VisionScore = null };
        Assert.False(BattleOverlayController.SameDisplayedScores(before, after, BattleOverlayLayout.Classic));
    }

    [Theory]
    [InlineData(BattleOverlayLayout.Classic)]
    [InlineData(BattleOverlayLayout.Compact)]
    [InlineData(BattleOverlayLayout.Standard)]
    public void RefreshFollowsOnlyTheFieldsUsedByTheLayout(BattleOverlayLayout layout)
    {
        var player = _scores[0];
        bool Unchanged(LiveScoreboardPlayer next) =>
            BattleOverlayController.SameDisplayedScores([player], [next], layout);
        Assert.True(Unchanged(player with { IsDead = false, Level = 12, RespawnSeconds = 0 }));
        Assert.False(Unchanged(player with { ChampionName = "Ahri" }));
        Assert.False(Unchanged(player with { Position = "TOP" }));
        Assert.False(Unchanged(player with { Team = "CHAOS" }));
        Assert.False(Unchanged(player with { RiotId = "other#CN" }));
        bool intel = layout != BattleOverlayLayout.Classic;
        Assert.Equal(intel, Unchanged(player with { Kills = 0 }));
        Assert.Equal(intel, Unchanged(player with { Deaths = null }));
        Assert.Equal(intel, Unchanged(player with { Assists = null }));
        Assert.Equal(intel, Unchanged(player with { CreepScore = null }));
        Assert.Equal(intel, Unchanged(player with { VisionScore = 8 }));
        Assert.Equal(intel, Unchanged(player with { Loadout = new(null, null, null, new(4, "Flash"), null) }));
    }

    [Theory]
    [InlineData(1700, "")]
    [InlineData(0, "CHERRY")]
    [InlineData(0, "ARENA")]
    [InlineData(0, " cherry ")]
    [InlineData(0, " ARENA ")]
    public void SeparateSquadsKeepIndividualDataAndDoNotAlignByLane(int queue, string mode)
    {
        var board = Build(queue, mode);
        Assert.True(board.SeparateSquads);
        Assert.False(board.Aligned);
        Assert.Same(_red[2], Assert.Single(board.Red.Rows, row => row.Self).Member);
        Assert.All(board.Blue.Rows.Concat(board.Red.Rows), row =>
        {
            Assert.NotNull(row.Live);
            Assert.Empty(row.Lane);
        });
    }

    [Theory]
    [InlineData(0, "CLASSIC")]
    [InlineData(450, "ARAM")]
    [InlineData(2400, "KIWI")]
    [InlineData(420, "ARAM")]
    public void UnconfirmedRiftOrNonRiftQueuesKeepLiveScoresWithoutInventingLanes(int queue, string mode)
    {
        var board = Build(queue, mode);
        Assert.False(board.Aligned);
        Assert.Equal(_blue, board.Blue.Rows.Select(row => row.Member));
        Assert.All(board.Blue.Rows.Concat(board.Red.Rows), row =>
        {
            Assert.Empty(row.Lane);
            Assert.Equal(row.Member.SummonerName, row.Live?.RiotId);
        });
    }

    [Fact]
    public void LegacySessionWithoutLiveDataRetainsRosterAndSelfMark()
    {
        var board = BattleBoard.Build(new ActiveGameSnapshot { TeamOne = _blue, TeamTwo = _red },
            null, "p1", _ => null);
        Assert.False(board.Aligned);
        Assert.Same(_blue[0], Assert.Single(board.Blue.Rows, row => row.Self).Member);
        Assert.Equal(_red, board.Red.Rows.Select(row => row.Member));
        Assert.All(board.Blue.Rows.Concat(board.Red.Rows), row => Assert.Null(row.Live));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void SmallAndPartialTeamsKeepClientOrderAndMatchedPlayers(int expected)
    {
        var board = Build(count: 3, expected: expected);
        Assert.False(board.Aligned);
        Assert.Equal(_blue[..3], board.Blue.Rows.Select(row => row.Member));
        Assert.Equal(_red[..3], board.Red.Rows.Select(row => row.Member));
        Assert.All(board.Blue.Rows.Concat(board.Red.Rows), row => Assert.Equal(row.Member.SummonerName, row.Live?.RiotId));
    }
}
