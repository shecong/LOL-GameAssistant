using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class CompositeRatingTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static RecentModePerformanceAssessment Rate(IEnumerable<MatchHistoryGame> games,
        int queue = 420, string mode = "CLASSIC", int champion = 0, MatchAnalysisPolicy? policy = null) =>
        MatchStatisticsCalculator.Calculate(games, "self", queue, mode, mode, champion, Now, policy).Assessment;

    private static MatchHistoryGame[] Games(int count = 20, int kills = 10, bool? win = true) =>
        Enumerable.Range(1, count).Select(id => new MatchHistoryGame
        {
            GameId = id, GameCreation = Now.AddHours(-id).ToUnixTimeMilliseconds(),
            QueueId = 420, GameMode = "CLASSIC", GameDuration = 1800,
            Participants = [new()
            {
                participantId = 1, teamId = 100, championId = 22,
                stats = new() { kills = kills, deaths = 2, Win = win ?? false, HasWinResult = win.HasValue }
            }]
        }).ToArray();

    private static void AddTeams(MatchHistoryGame game, string position = "")
    {
        game.HasFullParticipants = true;
        game.ParticipantIdentities.Add(new() { ParticipantId = 1, Player = new() { Puuid = "self" } });
        game.Participants[0].Position = position;
        game.Participants[0].stats = new() { kills = 4, assists = 8, deaths = 2, Win = true };
        for (int i = 2; i <= 10; i++)
        {
            game.ParticipantIdentities.Add(new() { ParticipantId = i, Player = new() { Puuid = $"p{i}" } });
            game.Participants.Add(new()
            {
                participantId = i, teamId = i <= 5 ? 100 : 200,
                stats = new() { kills = 4, deaths = 5, assists = 2, Win = i <= 5 }
            });
        }
    }

    [Fact]
    public void SameCumulativeKdaDoesNotHideVolatilityOrLossesAndClassicModeStillWorks()
    {
        var steady = Rate(Games());
        var volatileGames = Games();
        foreach (var game in volatileGames) game.Participants[0].stats!.kills = game.GameId % 2 == 0 ? 20 : 0;
        var uneven = Rate(volatileGames);
        var losses = Rate(Games(win: false));
        var classic = Rate(volatileGames, policy: new(UseTraditionalKdaRating: true));
        Assert.True(steady.IsComposite);
        Assert.False(classic.IsComposite);
        Assert.Equal(5d, steady.Kda);
        Assert.Equal(steady.Kda, uneven.Kda);
        Assert.Equal(steady.Kda, losses.Kda);
        Assert.Equal(steady.Kda, classic.Kda);
        Assert.Equal(RecentPerformanceLabel.Upper, steady.Label);
        Assert.Equal(RecentPerformanceLabel.Upper, classic.Label);
        Assert.True(steady.Score > uneven.Score);
        Assert.True(steady.Score > losses.Score);
        Assert.Contains("发挥不稳", uneven.Tags);
        Assert.Contains("低于 40 分的有 10 场", uneven.GetTagExplanation("发挥不稳"));
        Assert.Contains("10 straight losses", losses.GetTagExplanation("连败中", english: true));
        Assert.Empty(classic.Components);
        Assert.Empty(classic.GetTagExplanation("发挥不稳"));
    }

    [Theory]
    [InlineData(20, 84, RecentPerformanceLabel.Medium, RecentPerformanceLabel.Upper)]
    [InlineData(0, 30, RecentPerformanceLabel.Lower, RecentPerformanceLabel.Human)]
    public void LoweringMinimumDoesNotUnlockExtremeTiersBeforeTenGames(int kills, int guardedScore,
        RecentPerformanceLabel guarded, RecentPerformanceLabel complete)
    {
        var games = Games(10, kills, win: kills > 0);
        var few = games.Take(9);
        var missing = Rate(few);
        Assert.False(missing.HasEnoughSample);
        Assert.Equal(RecentPerformanceLabel.InsufficientData, missing.Label);
        Assert.Empty(missing.Components);
        var partial = Rate(few, policy: new(MinimumRatingGames: 5));
        Assert.True(partial.HasEnoughSample);
        Assert.Equal(guarded, partial.Label);
        Assert.Equal(guardedScore, partial.Score);
        Assert.Empty(partial.Tags);
        Assert.Equal(complete, Rate(games).Label);
    }

    [Theory]
    [InlineData(20, 6, 84, RecentPerformanceLabel.Upper)]
    [InlineData(0, 4, 30, RecentPerformanceLabel.Human)]
    public void ExtremeTiersRequireSixtyPercentMatchingGames(int extreme, int ordinary, int cap,
        RecentPerformanceLabel label)
    {
        var games = Games(10, ordinary, win: extreme > 0);
        foreach (var game in games.Take(5)) game.Participants[0].stats!.kills = extreme;
        Assert.Equal(cap, Rate(games).Score);
        games[5].Participants[0].stats!.kills = extreme;
        Assert.Equal(label, Rate(games).Label);
    }

    [Fact]
    public void UnknownResultsAndIncompleteRostersDoNotProduceLossesOrInventTeamShares()
    {
        var games = Games(win: null);
        var rating = Rate(games);
        Assert.False(rating.HasWinRate);
        Assert.Null(rating.ParticipationRate);
        Assert.Null(rating.DamageShare);
        Assert.DoesNotContain(rating.Components, c => c.Name is "参团" or "团队贡献" or "胜负");
        Assert.Equal(100d, rating.Components.Sum(c => c.Weight), 6);
        Assert.True(rating.Score > Rate(Games(win: false)).Score);

        foreach (var game in games.Take(6)) AddTeams(game);
        games[0].Participants.RemoveAt(9);
        var partial = Rate(games);
        Assert.Equal(60d, partial.ParticipationRate);
        var participation = Assert.Single(partial.Components, c => c.Name == "参团");
        Assert.Equal(5, participation.Samples);
        Assert.InRange(participation.Weight, 0.01, 14.99);
        Assert.Equal(6, partial.WinSampleSize);
        Assert.Equal(100d, partial.WinRate);
        Assert.DoesNotContain(partial.Components, c => c.Name == "团队贡献");
    }

    [Theory]
    [InlineData("TOP", "上单")]
    [InlineData("JUNGLE", "打野")]
    [InlineData("MIDDLE", "中单")]
    [InlineData("BOTTOM", "下路")]
    [InlineData("UTILITY", "辅助")]
    public void RoleContributionRespondsToTheRelevantAvailableMetric(string position, string label)
    {
        void SetMetric(MatchParticipantStats stats, int value)
        {
            switch (position)
            {
                case "TOP": stats.HasDamageTakenResult = true; stats.totalDamageTaken = value; break;
                case "JUNGLE": stats.DamageDealtToObjectives = value; break;
                case "MIDDLE": stats.HasControlResult = true; stats.totalTimeCrowdControlDealt = value; break;
                case "BOTTOM": stats.HasFarmResult = true; stats.totalMinionsKilled = value; break;
                case "UTILITY": stats.HasVisionResult = true; stats.visionScore = value; break;
            }
        }
        var games = Games();
        foreach (var game in games)
        {
            AddTeams(game, position);
            foreach (var player in game.Participants) SetMetric(player.stats!, 20);
            SetMetric(game.Participants[0].stats!, 0);
        }
        var weaker = Rate(games);
        foreach (var game in games) SetMetric(game.Participants[0].stats!, 80);
        var stronger = Rate(games);
        Assert.Contains(label, stronger.Detail);
        Assert.Equal(weaker.Kda, stronger.Kda);
        Assert.True(stronger.Components.Single(c => c.Name == "团队贡献").Points >
            weaker.Components.Single(c => c.Name == "团队贡献").Points);
    }

    [Theory]
    [InlineData(420, "CLASSIC", 35, 20, 15)]
    [InlineData(440, "CLASSIC", 30, 20, 20)]
    [InlineData(430, "CLASSIC", 35, 15, 15)]
    [InlineData(450, "ARAM", 30, 15, 20)]
    [InlineData(2400, "KIWI", 30, 15, 15)]
    public void FullRostersUseModeSpecificWeightsAndExplainAllSixComponents(int queue, string mode,
        double mechanics, double results, double participation)
    {
        var games = Games(25);
        foreach (var game in games)
        {
            game.QueueId = queue;
            game.GameMode = mode;
            AddTeams(game);
            foreach (var player in game.Participants)
            {
                player.stats!.HasDamageResult = true;
                player.stats.totalDamageDealtToChampions = 10000;
            }
        }
        var rating = Rate(games, queue, mode);
        Assert.Equal("高", rating.Confidence);
        Assert.Equal(20d, rating.DamageShare);
        Assert.Equal(6, rating.Components.Count);
        Assert.Equal(mechanics, rating.Components.Single(c => c.Name == "逐局KDA").Weight);
        Assert.Equal(results, rating.Components.Single(c => c.Name == "胜负").Weight);
        Assert.Equal(participation, rating.Components.Single(c => c.Name == "参团").Weight);
        Assert.Equal(100d, rating.Components.Sum(c => c.Weight), 6);
        Assert.All(rating.Components, c => Assert.Contains(c.Name, rating.Detail));
        Assert.Contains("Contribution", rating.EnglishDetail);
    }

    [Fact]
    public void ArenaUsesKnownPlacementsAndDoesNotInventMissingOnes()
    {
        var games = Games();
        foreach (var game in games) { game.QueueId = 1700; game.GameMode = "CHERRY"; }
        var unknown = Rate(games, 1700, "CHERRY");
        Assert.DoesNotContain("平均名次", unknown.Detail);
        foreach (var game in games) game.Participants[0].stats!.Placement = 1;
        var winner = Rate(games, 1700, "CHERRY");
        foreach (var game in games) game.Participants[0].stats!.Placement = 8;
        Assert.True(winner.Score > Rate(games, 1700, "CHERRY").Score);
        Assert.Contains("平均名次", winner.Detail);
        Assert.DoesNotContain(winner.Components, c => c.Name is "参团" or "团队贡献");
    }

    [Fact]
    public void TrendUsesNewestTenRegardlessOfInputOrderAndTagsStayCompact()
    {
        var games = Games();
        foreach (var game in games.Skip(10)) game.Participants[0].stats!.kills = 0;
        var rising = Rate(games.Reverse());
        Assert.Equal("状态上升", rising.TrendText);
        Assert.Contains("状态火热", rising.Tags);
        Assert.Contains("此前 10 场", rising.GetTagExplanation("状态火热"));
        Assert.Contains("最近连续 10 场胜利", rising.GetTagExplanation("连胜中"));
        Assert.Equal(2, rising.Tags.Count);
        Assert.Empty(Rate(games.Take(14)).TrendText);
        foreach (var game in games) game.GameCreation = Now.AddHours(game.GameId - 21).ToUnixTimeMilliseconds();
        var falling = Rate(games);
        Assert.Equal("状态下降", falling.TrendText);
        Assert.Contains("下降至少 12 分", falling.GetTagExplanation("状态低迷"));
        Assert.True(rising.Score > falling.Score);
    }

    [Fact]
    public void ChampionTagsRequireKnownHistoryAndComparableSamples()
    {
        var games = Games();
        Assert.Contains("绝活哥", Rate(games, champion: 22).Tags);
        Assert.Contains("英雄生疏", Rate(games, champion: 99).Tags);
        Assert.Contains("其中 0 场使用当前英雄", Rate(games, champion: 99).GetTagExplanation("英雄生疏"));
        foreach (var game in games.Take(12)) game.Participants[0].championId = 0;
        Assert.DoesNotContain("英雄生疏", Rate(games, champion: 99).Tags);
        var hero = Rate(games, champion: 22);
        Assert.Contains("当前英雄 8 场", hero.ChampionSummary);
        Assert.Contains("绝活哥", hero.Tags);
        games[^1].Participants[0].stats!.HasKdaResult = false;
        Assert.DoesNotContain("绝活哥", Rate(games, champion: 22).Tags);
    }

    [Fact]
    public void ChampionEvidenceUsesOnlyResultsPairedWithKda()
    {
        var games = Games(kills: 6);
        foreach (var game in games.Skip(10)) game.Participants[0].championId = 99;
        foreach (var game in games.Skip(6)) game.Participants[0].stats!.Win = false;
        games[8].Participants[0].stats!.HasWinResult = false;
        games[8].Participants[0].stats!.kills = 0;
        games[9].Participants[0].stats!.HasKdaResult = false;
        var rating = Rate(games, champion: 22);
        Assert.Contains("当前英雄 10 场", rating.ChampionSummary);
        string evidence = rating.GetTagExplanation("绝活哥");
        Assert.Contains("有效 KDA 19 场", evidence);
        Assert.Contains("8 场同时具备胜负和 KDA", evidence);
        Assert.Contains("6 胜，胜率 75%", evidence);
        Assert.Contains("6 wins in 8 games", rating.GetTagExplanation("绝活哥", english: true));
        games[8].Participants[0].stats!.HasWinResult = true;
        Assert.Empty(Rate(games, champion: 22).GetTagExplanation("绝活哥"));
    }

    [Fact]
    public void TeamEvidenceDistinguishesVerifiableGamesFromAllRatedGames()
    {
        var games = Games(10, win: null);
        foreach (var game in games.Skip(5))
        {
            AddTeams(game, "MIDDLE");
            foreach (var player in game.Participants)
            {
                player.stats!.HasDamageResult = true;
                player.stats.totalDamageDealtToChampions = player.participantId == 1 ? 28 : 18;
            }
        }
        var rating = Rate(games);
        Assert.Equal(new[] { "大腿选手", "输出核心" }, rating.Tags);
        Assert.Contains("5 场可核实", rating.GetTagExplanation("大腿选手"));
        Assert.Contains("5/10 场", rating.GetTagExplanation("输出核心"));
        Assert.Contains("5/10 games", rating.GetTagExplanation("输出核心", english: true));
        Assert.Empty(rating.GetTagExplanation("团队基石"));
        games[5].Participants[1].stats!.HasDamageResult = false;
        Assert.Empty(Rate(games).GetTagExplanation("输出核心"));
    }

    [Fact]
    public void ParticipationLabelsExplainTheAdjustedScoresAndQualifiedGames()
    {
        var games = Games(10, win: null);
        foreach (var game in games.Skip(1))
        {
            AddTeams(game, "MIDDLE");
            foreach (var player in game.Participants)
            {
                player.stats!.HasControlResult = true;
                player.stats.totalTimeCrowdControlDealt = player.participantId == 1 ? 30 : 10;
            }
        }
        // 中路参团率 60%，按位置换算后得分为 82.5，不能按 80% 参团率判定。
        var rating = Rate(games);
        Assert.Contains("9/10 场的参团得分", rating.GetTagExplanation("团队基石"));
        foreach (var game in games.Skip(1)) game.Participants[0].stats!.assists = 0;
        var low = Rate(games);
        Assert.Contains("9/10 场参团得分低于 45 分", low.GetTagExplanation("低参团"));
        Assert.Empty(low.GetTagExplanation("团队基石"));
    }

    [Fact]
    public void TagPriorityAndEvidenceRespectLosingTeamMvp()
    {
        var games = Games(10);
        foreach (var game in games)
        {
            AddTeams(game);
            foreach (var player in game.Participants) player.stats!.Win = player.teamId == 200;
        }
        var rating = Rate(games);
        Assert.Equal(new[] { "尽力局常客", "大腿选手" }, rating.Tags);
        Assert.Contains("败方 MVP 共 10 场", rating.GetTagExplanation("尽力局常客"));
        Assert.Contains("含败方 10 场", rating.GetTagExplanation("大腿选手"));
        Assert.Empty(rating.GetTagExplanation("连败中"));
    }

    [Theory]
    [InlineData(420, "CLASSIC", 9)]
    [InlineData(450, "ARAM", 19)]
    public void DeathEvidenceUsesModeAndGameDuration(int queue, string mode, int threshold)
    {
        var games = Games(10, kills: 0, win: null);
        foreach (var game in games)
        {
            game.QueueId = queue;
            game.GameMode = mode;
            game.GameDuration = 3600;
            game.Participants[0].stats!.deaths = threshold * 2 - (game.GameId > 4 ? 1 : 0);
        }
        string text = Rate(games, queue, mode).GetTagExplanation("高死亡");
        Assert.Contains("4/10 场", text);
        Assert.Contains($"至少 {threshold} 次", text);
    }

    [Fact]
    public void ConfirmedLeaverIsSkippedButExplicitZeroKdaRemainsValid()
    {
        var games = Games(10, 0);
        games[0].Participants[0].stats!.WasAfk = true;
        var rating = Rate(games);
        Assert.Equal(9, rating.SampleSize);
        Assert.Equal(9, rating.WinSampleSize);
        Assert.False(rating.HasEnoughSample);
    }

    [Fact]
    public void BotPracticeAndRemakesCannotBoostTheCrossModeReference()
    {
        var games = Games();
        games[0].QueueId = 830;
        games[1].GameMode = "PRACTICETOOL";
        games[2].IsRemake = true;
        var reference = Rate(games, 450, "ARAM");
        Assert.Equal(17, reference.SampleSize);
        Assert.True(reference.UsesAllModes);
        Assert.False(reference.HasEnoughSample);
        Assert.Empty(reference.Components);
        var custom = Rate(games, 3110);
        Assert.Equal(17, custom.SampleSize);
        Assert.False(custom.HasEnoughSample);
    }
}
