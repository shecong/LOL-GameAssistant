using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class LivePlayerProfileTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static MatchHistoryGame[] Games(int count, int queue = 420, string mode = "CLASSIC") =>
        Enumerable.Range(1, count).Select(id => new MatchHistoryGame
        {
            GameId = id, GameCreation = Now.AddHours(-id * 8).ToUnixTimeMilliseconds(),
            QueueId = queue, GameMode = mode, GameDuration = 1800,
            Participants = [new()
            {
                participantId = 1, teamId = 100, championId = 22, Position = "BOTTOM",
                stats = new() { kills = 4, deaths = 2, assists = 8, Win = id % 2 == 0 }
            }]
        }).ToArray();

    private static LivePlayerProfile Profile(IEnumerable<MatchHistoryGame> games, int queue = 420,
        string mode = "CLASSIC", int minimum = 10, bool stale = false, bool traditional = false)
    {
        var stats = MatchStatisticsCalculator.Calculate(games, "self", queue, mode, mode, 22, Now,
            new(MinimumRatingGames: minimum, UseTraditionalKdaRating: traditional));
        return CompositeRating.Profile(stats, "self", queue, mode, Now, stale);
    }

    [Theory]
    [InlineData(9, 1, 10, false)]
    [InlineData(10, 1, 10, true)]
    [InlineData(14, 15, 15, false)]
    [InlineData(15, 15, 15, true)]
    public void MinimumNeverUndercutsTenOrTheConfiguredThreshold(int count, int minimum, int expected, bool describe)
    {
        var profile = Profile(Games(count), minimum: minimum);
        Assert.Equal(expected, profile.Minimum);
        Assert.Equal(describe, profile.Slice().CanDescribe);
    }

    [Fact]
    public void MissingWinsAndMissingKdaAreIndependentAndDoNotCountAsPairs()
    {
        var games = Games(20);
        foreach (var game in games.Take(3)) game.Participants[0].stats!.HasKdaResult = false;
        foreach (var game in games.Skip(3).Take(3)) game.Participants[0].stats!.HasWinResult = false;
        var slice = Profile(games).Slice();
        Assert.Equal(14, slice.Paired);
        Assert.True(slice.CanDescribe);
        Assert.Null(slice.Trend);
        var first = slice.Games.Single(g => g.Id == 1);
        Assert.False(first.Won);
        Assert.Null(first.Kda);
        var fourth = slice.Games.Single(g => g.Id == 4);
        Assert.Null(fourth.Won);
        Assert.Equal(6d, fourth.Kda);
        games[6].Participants[0].stats!.HasWinResult = false;
        Assert.False(Profile(games).Slice().CanDescribe);
    }

    [Fact]
    public void UnreadableOrUnclassifiedMatchesOnlyReduceConfidenceAndNeverAddLosses()
    {
        var games = Games(14);
        var stats = MatchStatisticsCalculator.Calculate(games, "self", 420, "CLASSIC", "CLASSIC", 22, Now);
        var profile = CompositeRating.Profile(stats, "self", 420, "CLASSIC", Now, missingSummaries: 6);
        Assert.True(profile.Slice().CanDescribe);
        var incomplete = (profile with { MissingSummaries = 7 }).Slice();
        Assert.Equal(ProfileLimit.LowCoverage, incomplete.Limit);
        Assert.Equal(14, incomplete.Total);
        Assert.Equal(7, incomplete.Games.Count(g => g.Won == false));
        var mixed = Games(20);
        foreach (var g in mixed.Take(7)) g.Participants[0].Position = "";
        var subset = Profile(mixed).Slice(position: "BOTTOM");
        Assert.Equal(7, subset.Unclassified);
        Assert.Equal(13, subset.Total);
        Assert.Equal(ProfileLimit.LowCoverage, subset.Limit);
        Assert.True(Profile(mixed).Slice(22).CanDescribe);
    }

    [Fact]
    public void StaleCacheOldMatchesAndTwoDayBurstsDoNotSupportDescriptions()
    {
        var games = Games(12);
        Assert.False(Profile(games, stale: true).Slice().CanDescribe);
        foreach (var game in games) game.GameCreation = Now.AddDays(-31 - game.GameId).ToUnixTimeMilliseconds();
        Assert.False(Profile(games).Slice().CanDescribe);
        foreach (var game in games) game.GameCreation = Now.AddDays(-1 - game.GameId % 2).ToUnixTimeMilliseconds();
        games[0].GameCreation = Now.AddDays(-91).ToUnixTimeMilliseconds();
        Assert.False(Profile(games).Slice().CanDescribe);
        games[0].GameCreation = Now.AddDays(-3).ToUnixTimeMilliseconds();
        Assert.True(Profile(games).Slice().CanDescribe);
    }

    [Fact]
    public void HeroAndPositionViewsUseTheirOwnEvidenceRatherThanTheWholeProfile()
    {
        var games = Games(20);
        foreach (var game in games.Take(10)) game.Participants[0].championId = 99;
        foreach (var game in games.Where(g => g.GameId % 2 == 0)) game.Participants[0].Position = "MIDDLE";
        var profile = Profile(games);
        Assert.True(profile.HasLanes);
        Assert.True(profile.Slice(99).CanDescribe);
        Assert.True(profile.Slice(position: "MIDDLE").CanDescribe);
        var subset = profile.Slice(99, "MIDDLE");
        Assert.Equal(5, subset.Paired);
        Assert.False(subset.CanDescribe);
        Assert.All(subset.Games, g => { Assert.Equal(99, g.Champion); Assert.Equal("MIDDLE", g.Position); });
        Assert.Empty(profile.Slice(777).Games);
    }

    [Theory]
    [InlineData(450, "ARAM")]
    [InlineData(3110, "CLASSIC")]
    [InlineData(830, "COOP_VS_AI")]
    [InlineData(0, "")]
    public void AllModeFallbackCustomAiAndUnknownQueuesNeverBuildAModeProfile(int queue, string mode)
    {
        var games = queue == 830 ? Games(20, queue, mode) : Games(20);
        var profile = Profile(games, queue, mode, traditional: queue == 830);
        Assert.True(profile.IsReference);
        Assert.Empty(profile.Games);
        Assert.False(profile.Slice().CanDescribe);
    }

    [Fact]
    public void KiwiCombinesBothQueueIdsWithoutBorrowingAramOrRiftLanes()
    {
        var games = Games(12, 2400, "KIWI");
        foreach (var game in games.Skip(6)) game.QueueId = 3270;
        games[^1].QueueId = 450;
        games[^1].GameMode = "ARAM";
        var profile = Profile(games, 3270, "KIWI");
        Assert.False(profile.HasLanes);
        Assert.False(profile.IsArena);
        Assert.Equal(11, profile.Slice().Paired);
        Assert.DoesNotContain(profile.Games, game => game.Id == 12);
    }

    [Theory]
    [InlineData(420, "ARAM")]
    [InlineData(450, "CLASSIC")]
    [InlineData(440, "CHERRY")]
    [InlineData(900, "CLASSIC")]
    [InlineData(99999, "CLASSIC")]
    public void ConflictingOrUnconfirmedQueuesDoNotCreateProfiles(int queue, string mode)
    {
        var profile = Profile(Games(12, queue, mode), queue, mode);
        Assert.True(profile.IsReference);
        Assert.Empty(profile.Games);
    }

    [Fact]
    public void RiftRejectsContradictoryOrUnspecifiedQueuesButAllowsAnAbsentModeCode()
    {
        var games = Games(13);
        games[0].GameMode = "ARAM";
        games[1].GameMode = "CHERRY";
        games[2].GameMode = "URF";
        games[3].QueueId = 0;
        games[3].GameType = "MATCHED_GAME";
        games[4].GameMode = "";
        var profile = Profile(games);
        Assert.Equal(9, profile.Slice().Paired);
        Assert.False(profile.Slice().CanDescribe);
        Assert.Contains(profile.Games, g => g.Id == 5);
    }

    [Theory]
    [InlineData(420, "")]
    [InlineData(440, "CLASSIC")]
    [InlineData(430, "CLASSIC")]
    [InlineData(490, "CLASSIC")]
    [InlineData(400, "CLASSIC")]
    [InlineData(2400, "ARAM")]
    [InlineData(3270, "")]
    [InlineData(450, "")]
    [InlineData(450, "KIWI")]
    [InlineData(420, "选人阶段")]
    public void KnownQueuesKeepLegacyModeCompatibility(int queue, string mode)
    {
        var profile = Profile(Games(12, queue, mode), queue, mode);
        Assert.False(profile.IsReference);
        Assert.Equal(12, profile.Slice().Paired);
        Assert.True(profile.Slice().CanDescribe);
    }

    [Fact]
    public void ExplicitKiwiWithoutQueueSurvivesInMatchedHistory()
    {
        var games = Games(12, 0, "KIWI_ARAM");
        foreach (var game in games) game.GameType = "MATCHED_GAME";
        Assert.True(Profile(games, 3270, "KIWI").Slice().CanDescribe);
    }

    [Fact]
    public void FreshnessAndNinetyDayCutoffsIncludeTheirBoundaryButNeverFutureGames()
    {
        var games = Games(13);
        foreach (var game in games) game.GameCreation = Now.AddDays(-30 - game.GameId).ToUnixTimeMilliseconds();
        games[0].GameCreation = Now.AddDays(-30).ToUnixTimeMilliseconds();
        games[1].GameCreation = Now.AddDays(-90).ToUnixTimeMilliseconds();
        games[2].GameCreation = games[1].GameCreation - 1;
        games[3].GameCreation = Now.ToUnixTimeMilliseconds() + 1;
        var slice = Profile(games).Slice();
        Assert.True(slice.CanDescribe);
        Assert.Equal(11, slice.Paired);
        Assert.DoesNotContain(slice.Games, g => g.Id is 3 or 4);
        games[0].GameCreation--;
        Assert.Equal(ProfileLimit.Outdated, Profile(games).Slice().Limit);
    }

    [Fact]
    public void AChangeInTheMainLaneSuppressesTrendWithoutSuppressingTheOverallProfile()
    {
        var games = Games(20);
        foreach (var game in games.Take(6)) game.Participants[0].Position = "UTILITY";
        var slice = Profile(games).Slice();
        Assert.True(slice.CanDescribe);
        Assert.Null(slice.Comparison);
        Assert.Null(slice.Trend);
    }

    [Fact]
    public void ArenaPreservesRealPlacementsWithoutAssigningRiftPositions()
    {
        var games = Games(12, 1700, "CHERRY");
        games[0].Participants[0].stats!.Placement = 2;
        var profile = Profile(games, 1700, "CHERRY");
        Assert.True(profile.IsArena);
        Assert.False(profile.HasLanes);
        Assert.Equal(2, profile.Games.Single(g => g.Id == 1).Placement);
        Assert.Null(profile.Games.Single(g => g.Id == 2).Placement);
    }

    [Fact]
    public void TraditionalRatingDoesNotAdmitAfkOrAmbiguousParticipantsIntoProfile()
    {
        var games = Games(12);
        games[0].Participants[0].stats!.WasAfk = true;
        games[1].ParticipantIdentities =
        [
            new() { ParticipantId = 1, Player = new() { Puuid = "self" } },
            new() { ParticipantId = 1, Player = new() { Puuid = "other" } }
        ];
        var profile = Profile(games, traditional: true);
        Assert.DoesNotContain(profile.Games, g => g.Id is 1 or 2);
        Assert.Equal(10, profile.Slice().Paired);
    }

    [Fact]
    public void OnlyCompleteTeamsYieldSharesAndEachMetricRequiresItsOwnInputs()
    {
        var games = Games(12);
        foreach (var game in games.Take(2))
        {
            game.HasFullParticipants = true;
            for (int i = 1; i <= 10; i++)
            {
                game.ParticipantIdentities.Add(new() { ParticipantId = i, Player = new() { Puuid = i == 1 ? "self" : $"p{i}" } });
                if (i > 1) game.Participants.Add(new() { participantId = i, teamId = i <= 5 ? 100 : 200,
                    stats = new() { kills = 4, deaths = 3, assists = 4, Win = i <= 5 } });
                var stats = game.Participants[i - 1].stats!;
                stats.Win = i <= 5;
                stats.HasDamageResult = true;
                stats.totalDamageDealtToChampions = 5000;
            }
        }
        games[1].Participants[4].stats!.HasDamageResult = false;
        var profile = Profile(games);
        Assert.Equal(60d, profile.Games.Single(g => g.Id == 1).Participation);
        Assert.Equal(20d, profile.Games.Single(g => g.Id == 1).Damage);
        Assert.Equal(60d, profile.Games.Single(g => g.Id == 2).Participation);
        Assert.Null(profile.Games.Single(g => g.Id == 2).Damage);
        Assert.Null(profile.Games.Single(g => g.Id == 3).Participation);
        Assert.Null(profile.Games.Single(g => g.Id == 3).Damage);
    }

    [Theory]
    [InlineData(12, 20, true)]
    [InlineData(11, 20, false)]
    [InlineData(13, 13, false)]
    [InlineData(14, 14, true)]
    public void TeamPatternsRequireBothCoverageAndRepeatedHits(int hits, int available, bool expected)
    {
        var profile = Profile(Games(20));
        profile = profile with
        {
            Games = profile.Games.Select(g => g with
            {
                Taken = 25, Control = g.Id > available ? null : g.Id <= hits ? 25 : 24
            }).ToArray()
        };
        var patterns = profile.Slice().Patterns;
        if (expected)
            Assert.Equal(new PatternEvidence(TeamPattern.FrontlineControl, hits, available), Assert.Single(patterns));
        else Assert.Empty(patterns);
        Assert.Empty((profile with { IsStale = true }).Slice().Patterns);
    }

    [Fact]
    public void SeparatePeaksAcrossGamesDoNotMakeACombinedPattern()
    {
        var profile = Profile(Games(20));
        var games = profile.Games.Select(g => g with
        {
            Taken = g.Id <= 12 ? 30 : 15, Control = g.Id > 8 ? 30 : 15,
            Damage = 25, Gold = 20.1, Heal = 33, Participation = null
        }).ToArray();
        Assert.Empty((profile with { Games = games }).Slice().Patterns);
    }

    [Theory]
    [InlineData(32.3, 27.3, true)]
    [InlineData(32.299, 27.3, false)]
    [InlineData(25, 20, true)]
    [InlineData(24.999, 19, false)]
    public void DamageConversionIncludesAnExactFivePointDifference(double damage, double gold, bool qualifies)
    {
        var profile = Profile(Games(12));
        var rows = profile.Games.Select(g => g with { Damage = damage, Gold = gold }).ToArray();
        var patterns = (profile with { Games = rows }).Slice().Patterns;
        if (qualifies) Assert.Equal(TeamPattern.DamageConversion, Assert.Single(patterns).Pattern);
        else Assert.Empty(patterns);
    }

    [Theory]
    [InlineData(4.8, 4.0, 6, 4, 1)]
    [InlineData(3.2, 4.0, 4, 6, -1)]
    [InlineData(4.799, 4.0, 6, 4, 0)]
    [InlineData(3.201, 4.0, 4, 6, 0)]
    [InlineData(1.5, 1.0, 6, 4, 1)]
    [InlineData(1.499, 1.0, 6, 4, 0)]
    [InlineData(4.8, 4.0, 5, 4, 0)]
    public void TrendIncludesExactKdaAndWinThresholds(double recent, double earlier, int newWins, int oldWins, int expected)
    {
        Assert.Equal(expected, new ProfileComparison(recent, earlier, newWins, oldWins).Direction);
    }

    [Fact]
    public void TeamsShowEverySupportedPatternButOnlyRiftHasVisionAndObjectives()
    {
        var profile = Profile(Games(12));
        profile = profile with
        {
            Games = profile.Games.Select(g => g with
            {
                Vision = 25, Control = 25, Taken = 25, Objectives = 30,
                Damage = 25, Gold = 20, Heal = 30, Participation = 60
            }).ToArray()
        };
        Assert.Equal(Enum.GetValues<TeamPattern>(), profile.Slice().Patterns.Select(p => p.Pattern).Order());
        Assert.Equal(new[] { TeamPattern.FrontlineControl, TeamPattern.DamageConversion, TeamPattern.Healing },
            (profile with { HasLanes = false }).Slice().Patterns.Select(p => p.Pattern).Order());
        Assert.Empty((profile with { IsArena = true }).Slice().Patterns);
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, false, -1)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    public void TrendRequiresBothWinAndMedianKdaChangesInTheSameDirection(bool kdaUp, bool winsUp, int expected)
    {
        var games = Games(20);
        foreach (var game in games)
        {
            bool recent = game.GameId <= 10;
            var stats = game.Participants[0].stats!;
            stats.Win = recent == winsUp;
            stats.kills = recent == kdaUp ? 16 : 1;
            stats.assists = 1;
        }
        Assert.Equal(expected, Profile(games.Reverse()).Slice().Trend);
        Assert.Null(Profile(games.Take(19)).Slice().Trend);
        // 单场极端值能翻转均值，不应改变中位数方向。
        games[kdaUp ? 10 : 0].Participants[0].stats!.kills = 200;
        Assert.Equal(expected, Profile(games).Slice().Trend);
    }
}
