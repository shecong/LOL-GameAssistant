using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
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
        Assert.Equal(40L, board.Red.Kills);
    }

    [Fact]
    public void ConflictingPositionsAndIncompleteSixPlayerRostersNeverAlign()
    {
        var partial = Build(expected: 6);
        Assert.False(partial.Aligned);
        AssertNoTotals(partial.Blue);
        AssertNoTotals(partial.Red);
        _scores[0] = _scores[0] with { Position = "TOP" };
        var conflict = Build();
        Assert.False(conflict.Aligned);
        Assert.Empty(conflict.Blue.Rows[0].Lane);
        Assert.Equal(15L, conflict.Blue.Kills);
        Assert.Equal(_red, conflict.Red.Rows.Select(row => row.Member));
    }

    [Fact]
    public void TwoLegacyNamesMatchingOneLiveSlotCannotDuplicateAPlayersScore()
    {
        _blue[0] = Member(1, "MID", "player1");
        _blue[1] = Member(2, "TOP", "player1");
        _scores[0] = _scores[0] with { RiotId = "" };
        var board = Build();
        Assert.All(board.Blue.Rows.Where(row => row.Member.Puuid is "p1" or "p2"), row => Assert.Null(row.Live));
        Assert.Equal(new[] { "p3", "p4", "p5" },
            board.Blue.Rows.Where(row => row.Live != null).Select(row => row.Member.Puuid).Order());
        AssertNoTotals(board.Blue);
        Assert.Equal(40L, board.Red.Kills);
    }

    [Fact]
    public void PartialLiveFieldsSuppressOnlyTheirOwnTeamTotals()
    {
        _scores[0] = _scores[0] with { IsDead = null, VisionScore = null };
        _scores[5] = _scores[5] with { Kills = null, CreepScore = null };
        var board = Build();
        Assert.Equal(15L, board.Blue.Kills);
        Assert.Equal(65L, board.Blue.Cs);
        Assert.Null(board.Blue.Vision);
        Assert.Null(board.Blue.Alive);
        Assert.Null(board.Red.Kills);
        Assert.Null(board.Red.Cs);
        Assert.Equal(20d, board.Red.Vision);
        Assert.Equal(4, board.Red.Alive);
        Assert.All(board.Red.Rows, row => Assert.Null(row.Participation(board.Red.Kills)));
    }

    [Fact]
    public void ParticipationNeedsConfirmedTeamKillsAndPlausibleKillsAndAssists()
    {
        _scores[1] = _scores[1] with { Assists = null };
        _scores[2] = _scores[2] with { Assists = 13 };
        _scores[3] = _scores[3] with { Assists = 11 };
        var team = Build().Blue;
        Assert.Equal(15L, team.Kills);
        Assert.Equal(3, team.Alive);
        Assert.Equal(7.5, team.Vision);
        double? Participation(string id) => team.Rows.Single(row => row.Member.Puuid == id).Participation(team.Kills);
        Assert.Equal(20d, Participation("p1"));
        Assert.Null(Participation("p2"));
        Assert.Null(Participation("p3"));
        Assert.Equal(100d, Participation("p4"));
        for (int i = 0; i < 5; i++) _scores[i] = _scores[i] with { Kills = 0, Assists = 0, IsDead = true };
        var zero = Build().Blue;
        Assert.Equal(0L, zero.Kills);
        Assert.Equal(0, zero.Alive);
        Assert.All(zero.Rows, row => Assert.Null(row.Participation(zero.Kills)));
    }

    [Theory]
    [InlineData(1700, "")]
    [InlineData(0, "CHERRY")]
    [InlineData(0, "ARENA")]
    public void SeparateSquadsKeepIndividualDataAndNeverShareLargeTeamTotals(int queue, string mode)
    {
        var board = Build(queue, mode);
        Assert.True(board.SeparateSquads);
        AssertNoTotals(board.Blue);
        AssertNoTotals(board.Red);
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
        Assert.All(board.Blue.Rows.Concat(board.Red.Rows), row => Assert.Empty(row.Lane));
        Assert.Equal(15L, board.Blue.Kills);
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
        AssertNoTotals(board.Blue);
        AssertNoTotals(board.Red);
    }

    [Fact]
    public void OldSessionsCannotTurnPartialRostersIntoConfirmedSmallTeams()
    {
        var partial = Build(count: 3);
        AssertNoTotals(partial.Blue);
        AssertNoTotals(partial.Red);
        var known = Build(count: 3, expected: 3);
        Assert.False(known.Aligned);
        Assert.Equal(6L, known.Blue.Kills);
        Assert.Equal(21L, known.Red.Kills);
    }

    private static void AssertNoTotals(BattleBoardTeam team)
    {
        Assert.Null(team.Kills);
        Assert.Null(team.Cs);
        Assert.Null(team.Vision);
        Assert.Null(team.Alive);
    }
}
