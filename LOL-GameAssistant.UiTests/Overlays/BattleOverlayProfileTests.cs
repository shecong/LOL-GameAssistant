using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Ranked;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattleOverlayProfileTests
{
    private static readonly GameTeamMember Member = new() { Puuid = "self", ChampionId = 22, SummonerName = "me" };
    private static readonly ActiveGameSnapshot Rift = new() { QueueId = 420, GameMode = "CLASSIC", TeamOne = [Member] };

    private static MatchHistoryResponse Page(int count = 14, int missing = 0)
    {
        var now = DateTimeOffset.UtcNow;
        return new()
        {
            Games = new()
            {
                MissingSummaryCount = missing, GameCount = count + missing,
                Games = Enumerable.Range(1, count).Select(id => new MatchHistoryGame
                {
                    GameId = id, GameCreation = now.AddHours(-8 * id).ToUnixTimeMilliseconds(),
                    QueueId = 420, GameMode = "CLASSIC", GameDuration = 1800,
                    Participants = [new()
                    {
                        participantId = 1, championId = 22, Position = "BOTTOM",
                        stats = new() { kills = 4, deaths = 2, assists = 8, Win = id % 2 == 0 }
                    }]
                }).ToList()
            }
        };
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public async Task MissingSummariesLowerCoverageWithoutTriggeringExtraReads(int missing, bool eligible)
    {
        var fixture = new Fixture(Page(missing: missing));
        var player = await fixture.Load();
        Assert.False(player.HistoryComplete);
        Assert.False(player.NeedsRetry);
        Assert.Equal(14, player.ChampionGames);
        Assert.Equal(7, player.ChampionWins);
        Assert.Equal(6d, player.RecentKda);
        Assert.Equal(10, player.RecentResults.Count);
        foreach (var copy in new[] { player, fixture.Service.Recalculate(player, Rift) })
        {
            var profile = Assert.IsType<LivePlayerProfile>(copy.History.Profile);
            Assert.Equal(missing, profile.MissingSummaries);
            Assert.Equal(eligible, profile.Slice().CanDescribe);
            Assert.Equal(eligible, profile.Slice(22).CanDescribe);
            Assert.All(profile.Games, game => Assert.Null(game.Participation));
        }
        Assert.Equal("GetPageAsync", Assert.Single(fixture.Requests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldPageCacheIsNotFreshenedByRerating(bool hasTime)
    {
        var page = Page();
        page.IsCached = true;
        page.AcquiredAt = hasTime ? DateTimeOffset.UtcNow.AddDays(-2) : null;
        var fixture = new Fixture(page);
        var player = await fixture.Load();
        foreach (var copy in new[] { player, fixture.Service.Recalculate(player, Rift) })
        {
            Assert.True(copy.HistoryFromCache);
            Assert.False(copy.HistoryComplete);
            Assert.False(copy.NeedsRetry);
            Assert.Equal(page.AcquiredAt, copy.HistoryAcquiredAt);
            Assert.Equal(ProfileLimit.Cached, copy.History.Profile!.Slice().Limit);
            Assert.Equal(14, copy.ChampionGames);
        }
        Assert.Equal("GetPageAsync", Assert.Single(fixture.Requests));
    }

    [Fact]
    public async Task ReratingInAnotherQueueCanOnlyUseReferenceData()
    {
        var fixture = new Fixture(Page());
        var player = await fixture.Load();
        Assert.True(player.History.Profile!.Slice().CanDescribe);
        var aram = new ActiveGameSnapshot { QueueId = 450, GameMode = "ARAM", TeamOne = [Member] };
        var changed = fixture.Service.Recalculate(player, aram);
        Assert.True(changed.History.Assessment!.UsesAllModes);
        Assert.Equal(ProfileLimit.Reference, changed.History.Profile!.Slice().Limit);
        Assert.Empty(changed.History.Profile.Games);
        Assert.Equal("GetPageAsync", Assert.Single(fixture.Requests));
    }

    [Fact]
    public async Task PendingNameUpdateKeepsHistoryButNetworkFailureMarksItCachedUntilRecovery()
    {
        var fixture = new Fixture(Page());
        var player = await fixture.Load();
        var pending = BattleOverlayPlayer.Create(Member, "me", null, [], 420, "CLASSIC") with
        {
            HistoryComplete = false, HistoryLoaded = false
        };
        var first = pending.Merge(player);
        Assert.Same(player.History, first.History);
        Assert.False(first.HistoryFromCache);
        var failed = (pending with { RetryHistory = true }).Merge(first);
        Assert.True(failed.HistoryFromCache);
        Assert.Equal(ProfileLimit.Cached, failed.History.Profile!.Slice().Limit);
        Assert.True(failed.NeedsRetry);
        Assert.Equal(player.ChampionGames, failed.ChampionGames);
        var rerated = fixture.Service.Recalculate(failed, Rift);
        Assert.True(rerated.HistoryFromCache);
        Assert.False(rerated.History.Profile!.Slice().CanDescribe);
        var recovered = player.Merge(rerated);
        Assert.True(recovered.HistoryComplete);
        Assert.False(recovered.HistoryFromCache);
        Assert.True(recovered.History.Profile!.Slice().CanDescribe);
        Assert.False(recovered.NeedsRetry);
        Assert.Equal("GetPageAsync", Assert.Single(fixture.Requests));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(0)]
    public async Task RepeatedPartialUpdatesDoNotDisplaceTheLastCompleteSample(int returned)
    {
        var player = await new Fixture(Page()).Load();
        var partial = await new Fixture(Page(returned, 14 - returned)).Load();
        var merged = partial.Merge(partial.Merge(player));
        Assert.Equal(14, merged.ChampionGames);
        Assert.Equal(player.HistoryAcquiredAt, merged.HistoryAcquiredAt);
        Assert.True(merged.HistoryFromCache);
        Assert.False(merged.HistoryComplete);
        Assert.False(merged.History.Profile!.Slice().CanDescribe);
        Assert.False(merged.NeedsRetry);
    }

    private sealed class Fixture
    {
        internal List<string> Requests { get; } = [];
        internal BattleOverlayService Service { get; }

        internal Fixture(MatchHistoryResponse page)
        {
            Service = new(
                Proxy<IPlayerProfileService>((_, _) => Task.FromResult<PlayerProfile?>(new("self", "me", "CN1", 1, 30, 0, 0))),
                Proxy<IRankedStatsService>((_, _) => Task.FromResult<RankedOverview?>(new())),
                Proxy<IMatchHistoryService>((method, _) =>
                {
                    Requests.Add(method.Name);
                    return Task.FromResult<MatchHistoryResponse?>(page);
                }));
        }

        internal Task<BattleOverlayPlayer> Load() => Service.GetPlayerAsync(Member, Rift, CancellationToken.None);

        private static T Proxy<T>(Func<MethodInfo, object?[], object?> handler) where T : class
        {
            var proxy = DispatchProxy.Create<T, BattleOverlayTests.ServiceProxy>();
            ((BattleOverlayTests.ServiceProxy)(object)proxy).Handler = handler;
            return proxy;
        }
    }
}
