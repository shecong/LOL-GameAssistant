using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattlePerformanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private const string Owner = "player-1";

    private static MatchHistoryGame[] Games(int count = 20, string role = "TOP") =>
        Enumerable.Range(1, count).Select(id =>
        {
            var game = new MatchHistoryGame
            {
                GameId = id, GameCreation = Now.AddDays(-id).ToUnixTimeMilliseconds(), GameDuration = 1800,
                QueueId = 420, GameMode = "CLASSIC", HasFullParticipants = true
            };
            for (int i = 1; i <= 10; i++)
            {
                game.ParticipantIdentities.Add(new() { ParticipantId = i, Player = new() { Puuid = $"player-{i}" } });
                game.Participants.Add(new()
                {
                    participantId = i, teamId = i <= 5 ? 100 : 200, championId = i, Position = i == 1 ? role : "",
                    stats = new()
                    {
                        Win = (i <= 5) == (id % 2 == 0), kills = 4, deaths = 3, assists = 8,
                        HasDamageResult = true, totalDamageDealtToChampions = 10000,
                        HasGoldResult = true, goldEarned = 10000, DamageDealtToObjectives = 1000
                    }
                });
            }
            return game;
        }).ToArray();

    private static BattlePerformance? Evaluate(MatchHistoryGame[] games, bool stale = false, int missing = 0,
        int queue = 420, string mode = "CLASSIC", MatchAnalysisPolicy? policy = null)
    {
        var stats = MatchStatisticsCalculator.Calculate(games, Owner, queue, mode, mode, 1, Now, policy);
        var profile = CompositeRating.Profile(stats, Owner, queue, mode, Now, stale, missing);
        return BattlePerformance.Calculate(stats, Owner, profile);
    }

    [Fact]
    public void HealthyTeamGivesSixBoundedScoresInPanelOrder()
    {
        var games = Games();
        var stats = MatchStatisticsCalculator.Calculate(games, Owner, 420, "CLASSIC", "Ranked", 1, Now);
        var profile = CompositeRating.Profile(stats, Owner, 420, "CLASSIC", Now);
        var result = Assert.IsType<BattlePerformance>(BattlePerformance.Calculate(stats, Owner, profile, profile.Slice()));
        Assert.Equal(70, result[0]); // 20% 英雄伤害
        Assert.Equal(84, result[1]); // 每 30 分钟 3 死亡
        Assert.Equal(67, result[2]); // 20% 金币
        Assert.Equal(95, result[3]); // 60% 参团
        Assert.Equal(70, result[4]); // 20% 目标伤害
        Assert.Equal(100, result[5]); // 每场个人表现相同，交替胜负不影响波动
        for (int i = 0; i < 6; i++) Assert.InRange(result[i]!.Value, 0, 100);
        Assert.Null(BattlePerformance.Calculate(stats, "wrong-player", profile));
        Assert.Null(BattlePerformance.Calculate(stats, "player-2", profile));
        Assert.Null(BattlePerformance.Calculate(stats, Owner, profile with { IsStale = true }, profile.Slice()));
        Assert.Null(BattlePerformance.Calculate(stats, Owner, profile with { MissingSummaries = 10 }, profile.Slice()));
        Assert.Null(BattlePerformance.Calculate(stats, Owner, profile with { Minimum = 21 }, profile.Slice()));
    }

    [Fact]
    public void ConsistencyMeasuresSpreadNotAveragePerformance()
    {
        // 单人摘要下路的逐局分只取 KDA。1.5、2.2 和 16/3 分别对应 30、60 和 90 分。
        static BattlePerformance History(params (int Kills, int Deaths)[] values)
        {
            var games = Games(role: "BOTTOM");
            for (int i = 0; i < games.Length; i++)
            {
                var game = games[i];
                game.HasFullParticipants = false;
                game.Participants = [game.Participants[0]];
                game.ParticipantIdentities.Clear();
                var s = game.Participants[0].stats!;
                (s.kills, s.deaths) = values[i % values.Length];
                s.assists = 0;
            }
            return Assert.IsType<BattlePerformance>(Evaluate(games));
        }

        Assert.Equal(100, History((3, 2)).Stability);
        Assert.Equal(100, History((16, 3)).Stability);
        Assert.Equal(100, History((11, 5)).Stability);
        Assert.Equal(40, History((3, 2), (16, 3)).Stability); // 与 60 分恒定局同均值，标准差 30
        Assert.Equal(0, History((0, 1), (7, 1)).Stability);
    }

    [Fact]
    public void MissingPositionCannotAssignALaneSpecificBenchmark()
    {
        var scores = Assert.IsType<BattlePerformance>(Evaluate(Games(role: "FILL")));
        Assert.Null(scores.Survival);
        Assert.Null(scores.Growth);
        Assert.Null(scores.Damage);
        Assert.Null(scores.Teamfight);
        Assert.Null(scores.Objectives);
        Assert.NotNull(scores.Stability);
    }

    [Theory]
    [InlineData("UTILITY", " support ")]
    [InlineData("BOTTOM", "ADC")]
    [InlineData("BOTTOM", "bot")]
    [InlineData("TOP", "top")]
    [InlineData("JUNGLE", "jungle")]
    [InlineData("MIDDLE", "MID")]
    public void LegacyPositionAliasesUseCanonicalBenchmarksWithoutAlteringHistory(string role, string alias)
    {
        var games = Games(role: role);
        var expected = Assert.IsType<BattlePerformance>(Evaluate(games));
        foreach (var game in games.Take(10)) game.Participants[0].Position = alias;
        Assert.Equal(expected, Evaluate(games));
        Assert.All(games.Take(10), game => Assert.Equal(alias, game.Participants[0].Position));
    }

    [Fact]
    public void EachGameUsesItsOwnPositionAndClampsBeforeAveraging()
    {
        var support = Assert.IsType<BattlePerformance>(Evaluate(Games(role: "UTILITY")));
        var carry = Assert.IsType<BattlePerformance>(Evaluate(Games(role: "BOTTOM")));
        Assert.Equal(100, support.Damage);
        Assert.Equal(54, carry.Damage);
        Assert.True(support.Growth > carry.Growth);
        Assert.True(support.Survival > carry.Survival);
        Assert.True(support.Teamfight < carry.Teamfight);
        var mixed = Games(role: "UTILITY");
        foreach (var game in mixed.Take(10)) game.Participants[0].Position = "BOTTOM";
        Assert.Equal(77, Evaluate(mixed)!.Damage);
    }

    [Fact]
    public void MissingFieldsAffectOnlyTheirAxisAndTrueZeroRemainsZero()
    {
        var games = Games();
        foreach (var game in games)
        {
            game.Participants[0].stats!.totalDamageDealtToChampions = 0;
            game.Participants[2].stats!.HasGoldResult = false;
            game.Participants[3].stats!.DamageDealtToObjectives = null;
            game.GameDuration = 0;
        }
        var scores = Assert.IsType<BattlePerformance>(Evaluate(games));
        Assert.Equal(0, scores.Damage);
        Assert.Null(scores.Growth);
        Assert.Null(scores.Objectives);
        Assert.Null(scores.Survival);
        Assert.NotNull(scores.Teamfight);
        Assert.NotNull(scores.Stability);
    }

    [Fact]
    public void ZeroTeamTotalsAreUnavailableWhilePersonalZeroCountsRemainValid()
    {
        var games = Games();
        foreach (var game in games)
        {
            foreach (var player in game.Participants.Take(5))
            {
                var stats = player.stats!;
                stats.kills = stats.assists = stats.totalDamageDealtToChampions = 0;
                stats.DamageDealtToObjectives = 0;
            }
            game.Participants[0].stats!.deaths = 0;
            game.Participants[0].stats!.goldEarned = 0;
        }
        var scores = Assert.IsType<BattlePerformance>(Evaluate(games));
        Assert.Null(scores.Damage);
        Assert.Null(scores.Objectives);
        Assert.Null(scores.Teamfight);
        Assert.Equal(0, scores.Growth);
        Assert.Equal(100, scores.Survival);
    }

    [Fact]
    public void ParticipationCannotExceedAllTeamKills()
    {
        var games = Games();
        foreach (var game in games) game.Participants[0].stats!.assists = 17;
        var scores = Assert.IsType<BattlePerformance>(Evaluate(games));
        Assert.Null(scores.Teamfight);
        Assert.Equal(70, scores.Damage);
    }

    [Fact]
    public void OldSinglePlayerSummariesRetainOnlyPersonalAxes()
    {
        var games = Games();
        foreach (var game in games)
        {
            game.HasFullParticipants = false;
            game.ParticipantIdentities.Clear();
            game.Participants = [game.Participants[0]];
        }
        var scores = Assert.IsType<BattlePerformance>(Evaluate(games, policy: new(UseTraditionalKdaRating: true)));
        Assert.Null(scores.Damage);
        Assert.Null(scores.Growth);
        Assert.Null(scores.Teamfight);
        Assert.Null(scores.Objectives);
        Assert.NotNull(scores.Survival);
        Assert.NotNull(scores.Stability);
    }

    [Theory]
    [InlineData(450, "ARAM")]
    [InlineData(2400, "KIWI")]
    [InlineData(1700, "CHERRY")]
    public void OtherModesCannotInheritRiftRoleOrObjectiveScores(int queue, string mode)
    {
        var games = Games(role: "UTILITY");
        foreach (var game in games) { game.QueueId = queue; game.GameMode = mode; }
        var scores = Assert.IsType<BattlePerformance>(Evaluate(games, queue: queue, mode: mode));
        Assert.Null(scores.Objectives);
        Assert.NotNull(scores.Stability);
        if (queue == 1700)
        {
            Assert.Null(scores.Survival);
            Assert.Null(scores.Damage);
            Assert.Null(scores.Growth);
            Assert.Null(scores.Teamfight);
        }
        else
        {
            Assert.Equal(70, scores.Damage);
            Assert.Equal(70, scores.Growth);
            Assert.Equal(60, scores.Teamfight);
        }
    }

    [Fact]
    public void NoProfileForReferenceStaleOrInadequateHistory()
    {
        Assert.Null(Evaluate(Games(9)));
        Assert.Null(Evaluate(Games(), stale: true));
        Assert.Null(Evaluate(Games(), queue: 450, mode: "ARAM"));
        Assert.Null(Evaluate(Games(), policy: new(MinimumRatingGames: 21)));
        Assert.Null(Evaluate(Games(14), missing: 7));
        Assert.NotNull(Evaluate(Games(14), missing: 6));
        var games = Games();
        foreach (var game in games) game.GameCreation = Now.AddDays(-1).ToUnixTimeMilliseconds();
        Assert.Null(Evaluate(games));
    }

    [Fact]
    public void OneAxisRequiresSeventyPercentCoverageAndRecentObservationsOfItsOwn()
    {
        var games = Games();
        foreach (var game in games.Take(6)) game.Participants[1].stats!.HasDamageResult = false;
        Assert.NotNull(Evaluate(games)!.Damage);
        games[6].Participants[1].stats!.HasDamageResult = false;
        Assert.Null(Evaluate(games)!.Damage);
        games[6].Participants[1].stats!.HasDamageResult = true;
        foreach (var game in games.Skip(6)) game.GameCreation = Now.AddDays(-31 - game.GameId).ToUnixTimeMilliseconds();
        var scores = Assert.IsType<BattlePerformance>(Evaluate(games));
        Assert.Null(scores.Damage);
        Assert.NotNull(scores.Growth);
    }
}
