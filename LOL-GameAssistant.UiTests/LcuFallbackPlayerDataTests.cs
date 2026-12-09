using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class LcuFallbackPlayerDataTests
{
    [Fact]
    public async Task SgpEmptyPageIsValidAndDoesNotCallLcu()
    {
        var sgp = new History("SGP");
        var lcu = new History("LCU");
        var service = new LcuFallbackMatchHistoryService(sgp, lcu);

        var page = await service.GetPageAsync("p1", 10, 19);

        Assert.Equal("SGP", page!.Games!.Source);
        Assert.Empty(page.Games.Games);
        Assert.Empty(lcu.Calls);
    }

    [Fact]
    public async Task HistoryRetriesFailedPageBatchAndDetailWithOriginalArguments()
    {
        var sgp = new History("SGP", new HttpRequestException("HTTP 503"));
        var lcu = new History("LCU");
        var service = new LcuFallbackMatchHistoryService(sgp, lcu);

        Assert.Equal("LCU", (await service.GetPageAsync("p1", 10, 19))!.Games!.Source);
        Assert.Equal("LCU", (await service.GetAllAsync("p2", 123))!.Games!.Source);
        Assert.Equal(42, (await service.GetDetailAsync(42, useCache: false))!.GameId);
        service.ClearDetailCache();

        Assert.Equal(new[] { "page:p1:10:19", "all:p2:123", "detail:42:False", "clear" }, lcu.Calls);
        Assert.Equal(lcu.Calls.ToArray(), sgp.Calls.ToArray());
    }

    [Fact]
    public async Task RankedRetriesParseFailureAndPreservesCurrentAccountFlag()
    {
        var sgp = new Ranked(new Newtonsoft.Json.JsonReaderException("invalid response"));
        var lcu = new Ranked();
        var service = new LcuFallbackRankedStatsService(sgp, lcu);

        Assert.Same(lcu.Result, await service.GetAsync("p1", isCurrentUser: true));
        Assert.Equal(("p1", true), lcu.LastCall);
    }

    [Fact]
    public async Task CallerCancellationDoesNotTriggerLcu()
    {
        using var cancellation = new CancellationTokenSource();
        var lcu = new Ranked();
        var sgp = new Ranked(new IOException("request failed"), cancellation.Cancel);
        var service = new LcuFallbackRankedStatsService(sgp, lcu);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAsync("p1", cancellationToken: cancellation.Token));
        Assert.Null(lcu.LastCall);
    }

    [Fact]
    public async Task FailureOfBothSourcesReportsBothErrors()
    {
        var service = new LcuFallbackMatchHistoryService(
            new History("SGP", new HttpRequestException("HTTP 503")),
            new History("LCU", new IOException("client unavailable")));

        var error = await Assert.ThrowsAsync<IOException>(() => service.GetPageAsync("p1", 0, 9));
        Assert.Contains("HTTP 503", error.Message);
        Assert.Contains("client unavailable", error.Message);
    }

    [Fact]
    public async Task CompleteHistoryDoesNotMergeIndexesFromDifferentSources()
    {
        var seed = new MatchHistoryResponse
        {
            Games = new()
            {
                Source = "SGP", HasMore = true, GameIndexEnd = 0, GameCount = 2,
                Games = [new() { GameId = 1 }]
            }
        };
        var error = await Assert.ThrowsAsync<IOException>(() => CompletePlayerHistoryReader.ReadAsync(
            new History("LCU"), "p1", seed, _ => { }, CancellationToken.None));
        Assert.Contains("不能混用", error.Message);
    }

    private sealed class History(string source, Exception? failure = null) : IMatchHistoryService
    {
        public List<string> Calls { get; } = [];

        private Task<T?> Reply<T>(string call, T value) where T : class
        {
            Calls.Add(call);
            return failure == null ? Task.FromResult<T?>(value) : Task.FromException<T?>(failure);
        }

        public Task<MatchHistoryResponse?> GetPageAsync(string puuid, int beginIndex, int endIndex, CancellationToken cancellationToken = default) =>
            Reply<MatchHistoryResponse>($"page:{puuid}:{beginIndex}:{endIndex}", new() { Games = new() { Source = source } });
        public Task<MatchHistoryResponse?> GetAllAsync(string puuid, int maxGames = 5000, CancellationToken cancellationToken = default) =>
            Reply<MatchHistoryResponse>($"all:{puuid}:{maxGames}", new() { Games = new() { Source = source } });
        public Task<MatchDetail?> GetDetailAsync(long gameId, bool useCache = true, CancellationToken cancellationToken = default) =>
            Reply<MatchDetail>($"detail:{gameId}:{useCache}", new() { GameId = gameId });
        public void ClearDetailCache() => Calls.Add("clear");
    }

    private sealed class Ranked(Exception? failure = null, Action? onCall = null) : IRankedStatsService
    {
        public (string Puuid, bool IsCurrentUser)? LastCall { get; private set; }
        public RankedOverview Result { get; } = new();

        public Task<RankedOverview?> GetAsync(string puuid, bool isCurrentUser = false, CancellationToken cancellationToken = default)
        {
            LastCall = (puuid, isCurrentUser);
            onCall?.Invoke();
            return failure == null ? Task.FromResult<RankedOverview?>(Result) : Task.FromException<RankedOverview?>(failure);
        }
    }
}
