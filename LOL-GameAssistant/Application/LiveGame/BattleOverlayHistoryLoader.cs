using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Application.LiveGame;

internal sealed record BattleHistoryBatch(IReadOnlyList<MatchHistoryGame> Games, bool Loaded,
    DateTimeOffset? AcquiredAt, bool FromCache, int MissingSummaries, bool ShouldRetry)
{
    internal bool Complete => Loaded && !FromCache && MissingSummaries == 0;
    internal int WindowGames => Games.Count;
}

/// <summary>兼容浮窗加载入口，委托所有窗口共享的战绩仓库。</summary>
internal sealed class BattleOverlayHistoryLoader(IMatchHistoryService history)
{
    private readonly PlayerHistoryRepository _repository = PlayerHistoryRepository.For(history);
    private int _generation;

    internal (int Entries, long Bytes) MeasureCache() => _repository.Measure();

    internal void ClearCache()
    {
        Interlocked.Increment(ref _generation);
        _repository.Clear();
    }

    internal async Task<BattleHistoryBatch> LoadAsync(GameTeamMember member, ActiveGameSnapshot session, CancellationToken token)
    {
        int generation = Volatile.Read(ref _generation);
        var snapshot = await _repository.GetBatchAsync(member.Puuid, token, limit: MatchDataPolicy.LiveSummaryLimit);
        // Retry unavailable or stale data; an empty but successful history is valid.
        for (int retry = 1; retry <= 2 && snapshot.ShouldRetry; retry++)
        {
            if (generation != Volatile.Read(ref _generation)) break;
            await Task.Delay(TimeSpan.FromSeconds(retry), token);
            if (generation != Volatile.Read(ref _generation)) break;
            snapshot = await _repository.GetBatchAsync(member.Puuid, token, limit: MatchDataPolicy.LiveSummaryLimit);
        }
        return Read(snapshot, member.Puuid);
    }

    internal BattleHistoryBatch? Peek(string puuid) =>
        _repository.Peek(puuid, MatchDataPolicy.LiveSummaryLimit) is { Available: true } snapshot
            ? Read(snapshot, puuid) : null;

    private static BattleHistoryBatch Read(PlayerHistorySnapshot snapshot, string puuid)
    {
        // Data 会反序列化整个快照。旧分页源可能仅在返回的页面标记缓存和原始时间。
        if (snapshot.Puuid != puuid || snapshot.Data is not { Games: { } page } data)
            return new([], false, null, false, 0, snapshot.ShouldRetry);
        var games = LOL_GameAssistant.Domain.LiveGame.BattleHistoryStatistics.SelectWindow(page.Games);
        var acquired = data.AcquiredAt ?? (data.IsCached && !snapshot.IsStale ? (DateTimeOffset?)null : snapshot.AcquiredAt);
        return new(games, true, acquired, data.IsCached || snapshot.IsStale,
            Math.Max(0, page.MissingSummaryCount), snapshot.ShouldRetry);
    }
}
