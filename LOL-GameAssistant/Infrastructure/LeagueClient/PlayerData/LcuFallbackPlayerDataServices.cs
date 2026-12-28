using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Ranked;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

// Only use these adapters for the current region: LCU cannot target another shard.
internal sealed class LcuFallbackMatchHistoryService(IMatchHistoryService sgp, IMatchHistoryService lcu) : IMatchHistoryService, IProgressiveMatchHistoryService
{
    public Task<MatchHistoryResponse?> GetPageAsync(string puuid, int beginIndex, int endIndex, CancellationToken cancellationToken = default) =>
        LcuPlayerDataFallback.ReadAsync(
            () => sgp.GetPageAsync(puuid, beginIndex, endIndex, cancellationToken),
            () => lcu.GetPageAsync(puuid, beginIndex, endIndex, cancellationToken), cancellationToken);

    public Task<MatchHistoryResponse?> GetPageAsync(string puuid, int beginIndex, int endIndex,
        Action<IReadOnlyList<MatchHistoryGame>>? preview, CancellationToken cancellationToken)
    {
        bool previewPublished = false;
        Action<IReadOnlyList<MatchHistoryGame>>? publish = preview == null ? null : page =>
        {
            previewPublished = true;
            preview(page);
        };
        return LcuPlayerDataFallback.ReadAsync(
            () => sgp is IProgressiveMatchHistoryService progressive
                ? progressive.GetPageAsync(puuid, beginIndex, endIndex, publish, cancellationToken)
                : sgp.GetPageAsync(puuid, beginIndex, endIndex, cancellationToken),
            // If SGP already delivered a preview, don't split LCU just to show it again.
            () => !previewPublished && publish != null && lcu is IProgressiveMatchHistoryService progressive
                ? progressive.GetPageAsync(puuid, beginIndex, endIndex, publish, cancellationToken)
                : lcu.GetPageAsync(puuid, beginIndex, endIndex, cancellationToken), cancellationToken);
    }

    public Task<MatchHistoryResponse?> GetAllAsync(string puuid, int maxGames = 5000, CancellationToken cancellationToken = default) =>
        LcuPlayerDataFallback.ReadAsync(
            () => sgp.GetAllAsync(puuid, maxGames, cancellationToken),
            () => lcu.GetAllAsync(puuid, maxGames, cancellationToken), cancellationToken);

    public Task<MatchDetail?> GetDetailAsync(long gameId, bool useCache = true, CancellationToken cancellationToken = default) =>
        LcuPlayerDataFallback.ReadAsync(
            () => sgp.GetDetailAsync(gameId, useCache, cancellationToken),
            () => lcu.GetDetailAsync(gameId, useCache, cancellationToken), cancellationToken);

    public void ClearDetailCache()
    {
        sgp.ClearDetailCache();
        lcu.ClearDetailCache();
    }
}

internal sealed class LcuFallbackRankedStatsService(IRankedStatsService sgp, IRankedStatsService lcu) : IRankedStatsService
{
    public Task<RankedOverview?> GetAsync(string puuid, bool isCurrentUser = false, CancellationToken cancellationToken = default) =>
        LcuPlayerDataFallback.ReadAsync(
            () => sgp.GetAsync(puuid, isCurrentUser, cancellationToken),
            () => lcu.GetAsync(puuid, isCurrentUser, cancellationToken), cancellationToken);

    public void ResetClientContext()
    {
        sgp.ResetClientContext();
        lcu.ResetClientContext();
    }
}

internal static class LcuPlayerDataFallback
{
    internal static async Task<T?> ReadAsync<T>(Func<Task<T?>> readSgp, Func<Task<T?>> readLcu, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        string session = PlayerHistorySession.Key;
        try
        {
            var result = await readSgp().ConfigureAwait(false);
            CheckSession();
            return result;
        }
        catch (Exception sgpError) when (sgpError is HttpRequestException or IOException or Newtonsoft.Json.JsonException
            or NotSupportedException or InvalidOperationException or TimeoutException)
        {
            CheckSession();
            T? result;
            try
            {
                long started = HistoryTiming.Start();
                HistoryTiming.Retry("fallback", sgpError is HttpRequestException { StatusCode: System.Net.HttpStatusCode.ServiceUnavailable }
                    ? "sgp-503" : "sgp-failure");
                try { result = await readLcu().ConfigureAwait(false); }
                finally { HistoryTiming.End(started, "lcu", "fallback"); }
            }
            catch (Exception lcuError) when (lcuError is not OperationCanceledException)
            {
                CheckSession();
                throw new IOException($"SGP 读取失败（{sgpError.Message}）；LCU 兜底也失败（{lcuError.Message}）。",
                    new AggregateException(sgpError, lcuError));
            }
            CheckSession();
            return result ?? throw new IOException($"SGP 读取失败（{sgpError.Message}）；LCU 兜底未返回数据。", sgpError);
        }

        void CheckSession()
        {
            token.ThrowIfCancellationRequested();
            if (session != PlayerHistorySession.Key) throw new OperationCanceledException("客户端会话已变化。");
        }
    }
}
