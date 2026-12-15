using LOL_GameAssistant.Domain.Matches;
using System.Text.Json;

namespace LOL_GameAssistant.Application.Matches;

public enum HistoryDataState
{ Ready, Cached, Unavailable }

/// <summary>不可变的摘要快照。读模型按需复制，窗口不能修改其他窗口使用的样本。</summary>
public sealed record PlayerHistorySnapshot
{
    private readonly byte[]? _payload;
    internal int PayloadBytes => _payload?.Length ?? 0;
    public string Puuid { get; init; }
    public DateTimeOffset AcquiredAt { get; init; }
    public HistoryDataState State { get; init; }
    public string? Error { get; init; }
    public MatchHistoryResponse? Data => _payload == null ? null : JsonSerializer.Deserialize<MatchHistoryResponse>(_payload);
    public int RequestedCount { get; init; } = MatchDataPolicy.SummaryLimit;
    public int ReturnedCount { get; }
    public string DataWarning { get; }
    public bool Available { get; }
    public bool IsStale => State == HistoryDataState.Cached;
    public bool IsPermanentFailure { get; init; }
    public bool ShouldRetry => State != HistoryDataState.Ready && !IsPermanentFailure;
    public bool IsCompleteHistory => false;
    public DateTimeOffset? OldestGame { get; }
    public DateTimeOffset? LatestGame { get; }
    public string ScopeText => $"{(IsStale ? "缓存" : "已获取")} {ReturnedCount} 场 · {AcquiredAt.ToLocalTime():MM-dd HH:mm} · 有限样本" +
        (DataWarning.Length > 0 ? $" · {DataWarning}" : "");
    public PlayerHistorySnapshot(string puuid, MatchHistoryResponse? data, DateTimeOffset acquiredAt,
        HistoryDataState state, string? error = null)
    {
        Puuid = puuid; AcquiredAt = acquiredAt; State = state; Error = error;
        Available = data?.Games != null;
        ReturnedCount = data?.Games?.Games.Count ?? 0;
        DataWarning = data?.Games?.DataWarning ?? "";
        _payload = data == null ? null : JsonSerializer.SerializeToUtf8Bytes(data);
        var dates = data?.Games?.Games.Select(game => game.GameCreation)
            .Where(value => value > 0 && value <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()).ToArray() ?? [];
        OldestGame = dates.Length == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(dates.Min());
        LatestGame = dates.Length == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(dates.Max());
    }

    internal static bool IsPermanent(Exception error) => error switch
    {
        NotSupportedException or ArgumentException or InvalidOperationException => true,
        HttpRequestException { StatusCode: { } status } => (int)status is 400 or 403 or 404 or 410 or 422,
        _ => false
    };
}

/// <summary>Optionally publishes the first validated page of the same request, not another fetch.</summary>
public interface IProgressiveMatchHistoryService
{
    Task<MatchHistoryResponse?> GetPageAsync(string puuid, int beginIndex, int endIndex,
        Action<IReadOnlyList<MatchHistoryGame>>? preview, CancellationToken cancellationToken);
}

public interface IPlayerHistorySnapshotSource
{
    Task<PlayerHistorySnapshot> ReadSnapshotAsync(string puuid, CancellationToken cancellationToken);

    Task<PlayerHistorySnapshot> ReadSnapshotAsync(string puuid,
        Action<IReadOnlyList<MatchHistoryGame>> preview, CancellationToken cancellationToken) =>
        ReadSnapshotAsync(puuid, cancellationToken);

    async Task<PlayerHistorySnapshot> ReadSnapshotAsync(string puuid, int limit,
        Action<IReadOnlyList<MatchHistoryGame>> preview, CancellationToken cancellationToken)
    {
        if (limit == MatchDataPolicy.SummaryLimit)
            return await ReadSnapshotAsync(puuid, preview, cancellationToken).ConfigureAwait(false);
        // Sources without a scoped snapshot use their existing bounded page reader.
        if (this is not IMatchHistoryService pages) throw new NotSupportedException("Source has no bounded page reader.");
        var data = await pages.GetPageAsync(puuid, 0, limit - 1, cancellationToken).ConfigureAwait(false);
        return new(puuid, data, DateTimeOffset.UtcNow, data?.Games == null ? HistoryDataState.Unavailable : HistoryDataState.Ready)
            { RequestedCount = limit };
    }
}
