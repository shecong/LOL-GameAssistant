using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattleIntelTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);

    private static MatchHistoryGame Game(int id, int pick = 22, bool? won = true, int team = 100) => new()
    {
        GameId = id, GameCreation = Now.AddDays(-id).ToUnixTimeMilliseconds(), GameDuration = 1700,
        QueueId = 420, GameMode = "CLASSIC", PlatformId = "CN1",
        Participants = [new MatchParticipant
        {
            participantId = 1, teamId = team, championId = pick,
            stats = new() { HasWinResult = won.HasValue, Win = won == true, kills = 4, assists = 8, deaths = 3 }
        }]
    };

    private static BattleIntel Read(MatchHistoryGame[] games, string owner = "me", int pick = 22,
        int queue = 420, string mode = "CLASSIC", int missing = 0, bool stale = false, int limit = 50,
        Func<LivePlayerProfile, LivePlayerProfile>? adjust = null)
    {
        var stats = MatchStatisticsCalculator.Calculate(games, owner, queue, mode, mode, pick, Now, new(limit));
        var profile = CompositeRating.Profile(stats, owner, queue, mode, Now, stale, missing);
        if (adjust != null) profile = adjust(profile);
        return BattleIntel.Create(stats, owner, pick, profile, games, Now, profile.Slice());
    }

    [Fact]
    public void OutcomesAndKdaUseIndependentSamplesAndUnknownDoesNotBridgeStreak()
    {
        var first = Game(1);
        first.Participants[0].stats!.deaths = 1;
        var unknown = Game(2, won: null);
        var noKda = Game(3);
        noKda.Participants[0].stats!.HasKdaResult = false;
        var missing = Game(4);
        missing.Participants[0].stats = null;
        var intel = Read([Game(5, 99, false), missing, noKda, unknown, first]);
        Assert.Equal(new bool?[] { true, null, true, null, false }, intel.Recent);
        Assert.Equal(1, intel.Streak);
        Assert.Equal(5, intel.ModeGames);
        Assert.Equal(5, intel.KnownPicks);
        Assert.Equal(4, intel.HeroGames);
        Assert.Equal(2, intel.HeroKnown);
        Assert.Equal(2, intel.HeroWins);
        Assert.Equal(2, intel.HeroKdaGames);
        Assert.Equal(6d, intel.HeroKda);
        Assert.Equal(first.GameCreation, intel.HeroLastPlayed);
        Assert.False(intel.Frequent);
        Assert.False(intel.HeroSlice!.CanDescribe);
    }

    [Fact]
    public void AmbiguousOwnersAndUnknownPicksNeverBecomeConfirmedChampionLosses()
    {
        var game = Game(1, won: false);
        game.Participants.Add(new() { participantId = 2, championId = 22, stats = new() { Win = false } });
        var intel = Read([game, Game(2, 0), Game(3, 99)]);
        Assert.Equal(new bool?[] { null, true, true }, intel.Recent);
        Assert.Equal(3, intel.ModeGames);
        Assert.Equal(1, intel.KnownPicks);
        Assert.Equal(0, intel.HeroGames);
        Assert.Equal(0, intel.Streak);
        Assert.Null(intel.HeroKda);
        Assert.Null(intel.HeroLastPlayed);
        Assert.DoesNotContain(intel.Encounters, encounter => encounter.GameId == 1);
        Assert.Null(Read([Game(1)], pick: 0).HeroSlice);
    }

    [Fact]
    public void CurrentModeDoesNotUseAllModeFallbackAsHeroPerformance()
    {
        var intel = Read([Game(1), Game(2)], queue: 450, mode: "ARAM");
        Assert.True(intel.Reference);
        Assert.Equal(0, intel.HeroGames);
        Assert.Empty(intel.Recent);
        Assert.Null(intel.Pattern);
        Assert.Equal(2, intel.Encounters.Count);
    }

    [Fact]
    public void UnspecifiedClassicQueueCannotEraseAValidPickWithMissingStats()
    {
        var unspecified = Game(2, won: false);
        unspecified.QueueId = 0;
        var gap = Game(3);
        gap.Participants[0].stats = null;
        var intel = Read([Game(1), unspecified, gap, Game(4)]);
        Assert.Equal(new bool?[] { true, null, true }, intel.Recent);
        Assert.Equal(3, intel.HeroGames);
        Assert.Equal(2, intel.HeroKnown);
        Assert.Equal(2, intel.HeroWins);
        Assert.Equal(1, intel.Streak);
    }

    [Fact]
    public void LegacyWinOnlySummaryRetainsCurrentHeroWithoutBorrowingAnotherModesKda()
    {
        var now = DateTimeOffset.UtcNow;
        var current = Game(1);
        current.GameCreation = now.AddDays(-1).ToUnixTimeMilliseconds();
        current.Participants[0].stats!.HasKdaResult = false;
        var foreign = Game(2, won: false);
        foreign.GameCreation = now.AddDays(-2).ToUnixTimeMilliseconds();
        foreign.QueueId = 450;
        foreign.GameMode = "ARAM";
        var history = BattleHistoryStatistics.Analyze([foreign, current], "me", 22, 420, "CLASSIC");
        Assert.True(history.Assessment!.UsesAllModes);
        Assert.Equal(2, history.ModeGames);
        var intel = history.Intel!;
        Assert.False(intel.Reference);
        Assert.Equal(new bool?[] { true }, intel.Recent);
        Assert.Equal(1, intel.HeroGames);
        Assert.Equal(1, intel.HeroWins);
        Assert.Null(intel.HeroKda);
        Assert.Null(history.OverlayRating);
        Assert.Null(history.Performance);
    }

    [Fact]
    public void ExtendedClassicHistoryDoesNotFillMissingOverlaySlotsWithOlderResults()
    {
        var now = DateTimeOffset.UtcNow;
        var games = Enumerable.Range(1, 60).Select(i =>
        {
            var game = Game(i, won: i <= 50);
            game.GameCreation = now.AddDays(-i).ToUnixTimeMilliseconds();
            game.Participants[0].Position = "TOP";
            if (i <= 15) game.Participants[0].stats = null;
            else if (i > 50) game.Participants[0].stats!.deaths = 20;
            return game;
        }).ToArray();
        var history = BattleHistoryStatistics.Analyze(games, "me", 22, 420, "CLASSIC", new(GameLimit: 60));
        var firstFifty = BattleHistoryStatistics.Analyze(games.Take(50), "me", 22, 420, "CLASSIC");
        Assert.Equal(60, history.ModeGames);
        Assert.Equal(45, history.Assessment!.SampleSize);
        Assert.Equal(50, history.Profile!.Considered);
        Assert.Equal(35, history.Profile.Games.Count);
        Assert.Equal(50, history.Intel!.HeroGames);
        Assert.Equal(35, history.Intel.HeroKnown);
        Assert.Equal(35, history.OverlayRating!.SampleSize);
        Assert.Equal(firstFifty.OverlayRating!.Score, history.OverlayRating.Score);
        Assert.NotNull(history.Performance);
        Assert.Equal(firstFifty.Performance, history.Performance);
    }

    [Fact]
    public void WindowsRespectAgeLimitsAndDiscardUnusableHistory()
    {
        var aborted = Game(3);
        aborted.IsRemake = true;
        var custom = Game(4);
        custom.GameType = "CUSTOM_GAME";
        var future = Game(5);
        future.GameCreation = Now.AddMinutes(1).ToUnixTimeMilliseconds();
        var intel = Read([Game(1), Game(1), aborted, custom, future, Game(90), Game(91)]);
        Assert.Equal(2, intel.ModeGames);
        Assert.Equal(2, intel.HeroGames);
        Assert.Equal(new long[] { 1, 90, 91 }, intel.Encounters.Select(g => g.GameId));
        var extended = Read(Enumerable.Range(1, 60).Select(i => Game(i, won: false)).ToArray(), limit: 60);
        Assert.Equal(50, extended.ModeGames);
        Assert.Equal(50, extended.HeroGames);
        Assert.Equal(50, extended.HeroSlice!.Total);
        Assert.Equal(50, extended.Encounters.Count);
        Assert.Equal(10, extended.Recent.Count);
        Assert.Equal(-10, extended.Streak);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void FrequentRequiresKnownCurrentModeShareAndDoesNotApplyToRandomPicks(int picks, bool frequent)
    {
        var games = Enumerable.Range(1, 20).Select(i => Game(i, i <= picks ? 22 : 99)).ToArray();
        var rift = Read(games);
        Assert.Equal(frequent, rift.Frequent);
        Assert.False(rift.HeroSlice!.CanDescribe);
        Assert.False(Read(games, missing: 1).Frequent);
        Assert.Equal(0, Read(games, missing: 1).Streak);
        foreach (var game in games) { game.QueueId = 450; game.GameMode = "ARAM"; }
        var aram = Read(games, queue: 450, mode: "ARAM");
        Assert.False(aram.Frequent);
        Assert.Equal(picks, aram.HeroGames);
    }

    [Fact]
    public void OldHeroUsageRemainsVisibleWithoutImplyingCurrentActivity()
    {
        var old = Enumerable.Range(35, 12).Select(i => Game(i)).ToArray();
        var idle = Read(old);
        Assert.Equal(0, idle.Streak);
        var playingOthers = Read([Game(1, 99), .. old]);
        Assert.Equal(12, playingOthers.HeroGames);
        Assert.Equal(old[0].GameCreation, playingOthers.HeroLastPlayed);
        Assert.False(playingOthers.Frequent);
        Assert.Equal(ProfileLimit.Outdated, playingOthers.HeroSlice!.Limit);
    }

    [Fact]
    public void HeroEvidenceRequiresPairedCoverageAndIsClearedWhenHistoryBecomesCached()
    {
        var games = Enumerable.Range(1, 15).Select(i => Game(i, i <= 10 ? 22 : 99)).ToArray();
        static LivePlayerProfile AddMetrics(LivePlayerProfile p) => p with
        {
            Games = p.Games.Select(g => g with { Damage = 30, Gold = 22, Participation = g.Id <= 6 ? 60 : 50 }).ToArray()
        };
        var intel = Read(games, adjust: AddMetrics);
        Assert.Equal(10, intel.ParticipationGames);
        Assert.Equal(6, intel.ParticipationHits);
        Assert.Equal(new PatternEvidence(TeamPattern.DamageConversion, 10, 10), intel.Pattern);
        var incomplete = Read(games, missing: 6, adjust: AddMetrics);
        Assert.Null(incomplete.ParticipationHits);
        Assert.Null(incomplete.Pattern);
        foreach (var stale in new[] { intel.AsCached(), Read(games, stale: true, adjust: AddMetrics) })
        {
            Assert.True(stale.IsCached);
            Assert.False(stale.Frequent);
            Assert.Equal(0, stale.Streak);
            Assert.Null(stale.ParticipationHits);
            Assert.Null(stale.Pattern);
            Assert.Equal(intel.HeroGames, stale.HeroGames);
        }
    }

    [Fact]
    public void RecentOutcomesCannotRefreshOldOrSingleDayHeroMetrics()
    {
        var games = Enumerable.Range(1, 13).Select(i => Game(i)).ToArray();
        static LivePlayerProfile AddMetrics(LivePlayerProfile p) => p with
        {
            Games = p.Games.Select(g => g.Id <= 3 ? g : g with { Damage = 30, Gold = 22, Participation = 80 }).ToArray()
        };
        foreach (var game in games.Skip(3)) game.GameCreation = Now.AddDays(-27 - game.GameId).ToUnixTimeMilliseconds();
        var previousMonth = Read(games, adjust: AddMetrics);
        Assert.True(previousMonth.HeroSlice!.CanDescribe);
        Assert.Null(previousMonth.ParticipationHits);
        Assert.Null(previousMonth.Pattern);
        games[3].GameCreation = Now.AddDays(-30).ToUnixTimeMilliseconds();
        var boundary = Read(games, adjust: AddMetrics);
        Assert.Equal(10, boundary.ParticipationHits);
        Assert.Equal(new PatternEvidence(TeamPattern.DamageConversion, 10, 10), boundary.Pattern);
        foreach (var game in games.Skip(3)) game.GameCreation = Now.AddDays(-5).ToUnixTimeMilliseconds();
        var singleDay = Read(games, adjust: AddMetrics);
        Assert.True(singleDay.HeroSlice!.CanDescribe);
        Assert.Null(singleDay.Pattern);
        Assert.Null(singleDay.ParticipationHits);
    }

    [Fact]
    public void CompareUsesLatestSharedGameAndGuardsAccountPlatformTimeAndCurrentGame()
    {
        var mine = Read([Game(1), Game(2), Game(3), Game(4), Game(5)]);
        var cross = Game(1);
        cross.PlatformId = "CN2";
        var collision = Game(2);
        collision.GameCreation = Now.AddHours(-3).ToUnixTimeMilliseconds();
        var latest = Game(3, team: 200, won: false);
        var peer = Read([Game(5), Game(4), latest, collision, cross], "friend");
        Assert.Null(BattleIntel.Compare(mine, mine));
        Assert.Null(BattleIntel.Compare(null, peer));
        Assert.Null(BattleIntel.Compare(mine.AsCached(), peer));
        Assert.Null(BattleIntel.Compare(mine, peer.AsCached()));
        Assert.Equal(new BattleEncounter(3, latest.GameCreation, false), BattleIntel.Compare(mine, peer));
        Assert.Equal(new BattleEncounter(2, Game(4).GameCreation, true), BattleIntel.Compare(mine, peer, 3));
    }

    [Fact]
    public void EncountersRespectLegacyTimestampsModeAliasesAndAccountFormats()
    {
        var a = Game(1);
        a.QueueId = 450;
        a.GameMode = "KIWI";
        var b = Game(1);
        b.QueueId = 2400;
        b.GameMode = "ARAM";
        b.GameCreation += 333;
        var account = Guid.NewGuid();
        var mine = Read([a], account.ToString("B"));
        Assert.Null(BattleIntel.Compare(mine, Read([b], account.ToString("N").ToUpperInvariant())));
        Assert.Equal(new BattleEncounter(1, b.GameCreation, true), BattleIntel.Compare(mine, Read([b], "friend")));
        b.QueueId = 450;
        Assert.Null(BattleIntel.Compare(mine, Read([b], "friend")));
        b.GameMode = "KIWI";
        b.GameCreation += 1_000;
        Assert.Null(BattleIntel.Compare(mine, Read([b], "friend")));
    }

    [Theory]
    [InlineData(420, "CLASSIC", 0)]
    [InlineData(1700, "CHERRY", 100)]
    public void UnconfirmedTeamsOrSeparateSquadsGiveEncountersWithoutAnAllyClaim(int queue, string mode, int team)
    {
        var game = Game(1, team: team);
        game.QueueId = queue;
        game.GameMode = mode;
        var mine = Read([game]);
        var peer = Read([game], "friend");
        Assert.Equal(new BattleEncounter(1, game.GameCreation, null), BattleIntel.Compare(mine, peer));
    }
}
