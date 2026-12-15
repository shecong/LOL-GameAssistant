using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Infrastructure.GameData;
using System.Collections.Concurrent;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>首页和对局共用的玩家资料缓存，接口空响应时按身份回退。</summary>
internal sealed class CachedPlayerProfileService : IPlayerProfileService
{
    private readonly IPlayerProfileService _inner;
    private readonly LocalDataCache<PlayerProfile> _cache;
    private readonly Func<CancellationToken, Task<string>> _context;
    private string? _currentPuuid, _currentIdentityKey;
    private long _generation, _profileRequest, _publishedProfileRequest;
    private readonly object _accountSync = new();

    public void ResetClientContext()
    { lock (_accountSync) { Interlocked.Increment(ref _generation); _currentPuuid = _currentIdentityKey = null; } _inner.ResetClientContext(); }

    internal CachedPlayerProfileService(IPlayerProfileService inner, string? root = null,
        Func<CancellationToken, Task<string>>? context = null)
    {
        _inner = inner;
        _context = context ?? (_ => Task.FromResult(PlayerHistorySession.Key));
        _cache = new(Path.Combine(root ?? LocalDataCache<PlayerProfile>.Root, "player-data", "profiles"),
            TimeSpan.FromDays(30), value => !string.IsNullOrWhiteSpace(value.Puuid));
    }

    public async Task<PlayerProfile?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        long generation = Volatile.Read(ref _generation);
        long observation = Interlocked.Increment(ref _profileRequest);
        var identity = PlayerHistorySession.Current.Capture();
        PlayerProfile? player = await _inner.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        string? puuid;
        lock (_accountSync)
        {
            if (generation != Volatile.Read(ref _generation) || identity.Token.IsCancellationRequested ||
                observation < _publishedProfileRequest) return null;
            if (!string.IsNullOrWhiteSpace(player?.Puuid))
            {
                if (!PlayerHistorySession.Current.ConfirmAccount(identity, player.Puuid, out var bound)) return null;
                identity = bound;
                _publishedProfileRequest = observation;
                _currentPuuid = player.Puuid;
                _currentIdentityKey = bound.Key;
            }
            puuid = _currentIdentityKey == identity.Key ? _currentPuuid : null;
        }
        // 尚未确认本次客户端登录身份时，不以其他账号的资料替代当前账号。
        var result = puuid == null ? player : await ReadWithMetadata(
            $"puuid:{puuid}", _ => Task.FromResult(player), cancellationToken, share: false).ConfigureAwait(false);
        return generation == Volatile.Read(ref _generation) && identity.Key == PlayerHistorySession.Key &&
            !identity.Token.IsCancellationRequested ? result : null;
    }

    public Task<PlayerProfile?> GetByPuuidAsync(string puuid, CancellationToken cancellationToken = default) =>
        ReadWithMetadata($"puuid:{puuid}",
            token => _inner.GetByPuuidAsync(puuid, token), cancellationToken);

    internal Task<PlayerProfile?> GetRecentAsync(string puuid, CancellationToken token) =>
        ReadWithMetadata($"puuid:{puuid}", request => _inner.GetByPuuidAsync(puuid, request), token,
            freshness: TimeSpan.FromMinutes(2));

    public Task<PlayerProfile?> FindByRiotIdAsync(string gameName, string tagLine, CancellationToken cancellationToken = default) =>
        ReadWithMetadata($"riot:{gameName.Trim()}#{tagLine.Trim().TrimStart('#')}",
            token => _inner.FindByRiotIdAsync(gameName, tagLine, token), cancellationToken);

    public Task<PlayerProfile?> FindByNameAsync(string gameName, CancellationToken cancellationToken = default) =>
        ReadWithMetadata($"name:{gameName.Trim()}",
            token => _inner.FindByNameAsync(gameName, token), cancellationToken);

    private async Task<PlayerProfile?> ReadWithMetadata(string key, Func<CancellationToken, Task<PlayerProfile?>> read,
        CancellationToken token, bool share = true, TimeSpan? freshness = null)
    {
        long generation = Volatile.Read(ref _generation);
        string session = PlayerHistorySession.Key;
        string scope = await _context(token).ConfigureAwait(false);
        if (generation != Volatile.Read(ref _generation) || session != PlayerHistorySession.Key) return null;
        async Task<PlayerProfile?> Read(CancellationToken requestToken)
        {
            var value = await read(requestToken).ConfigureAwait(false);
            return generation == Volatile.Read(ref _generation) && session == PlayerHistorySession.Key ? value : null;
        }

        string cacheKey = $"v2:{scope}:{key}";
        var result = share
            ? await _cache.GetSharedLatestWithMetadataAsync(cacheKey, $"{session}:{generation}", Read, token, freshness).ConfigureAwait(false)
            : await _cache.GetLatestWithMetadataAsync(cacheKey, () => Read(token), token).ConfigureAwait(false);
        if (generation != Volatile.Read(ref _generation) || session != PlayerHistorySession.Key) return null;
        return result.Value is { } profile ? profile with { IsCached = result.Cached, AcquiredAt = result.AcquiredAt } : null;
    }
}

/// <summary>排位数据为空时复用该玩家的本地段位；无段位的非空队列仍正常更新。</summary>
internal sealed class CachedRankedStatsService : IRankedStatsService
{
    private string? _currentPuuid;

    public void ResetClientContext()
    { _currentPuuid = null; _inner.ResetClientContext(); }

    private readonly IRankedStatsService _inner;
    private readonly LocalDataCache<Snapshot> _cache;
    private readonly Func<CancellationToken, Task<string>> _context;
    // 显式快照保证只读字典属性中的队列数据也能从磁盘完整恢复。
    private sealed record Snapshot(Dictionary<string, RankedQueue> Queues, Dictionary<string, DateTime> SeasonEndsAt);

    internal CachedRankedStatsService(IRankedStatsService inner, string? root = null,
        Func<CancellationToken, Task<string>>? context = null)
    {
        _inner = inner;
        _context = context ?? (_ => Task.FromResult(PlayerHistorySession.Key));
        _cache = new(Path.Combine(root ?? LocalDataCache<Snapshot>.Root, "player-data", "ranked"),
            TimeSpan.FromDays(30), value => value.Queues?.Count > 0 && value.SeasonEndsAt != null);
    }

    public Task<RankedOverview?> GetAsync(string puuid, bool isCurrentUser = false, CancellationToken cancellationToken = default) =>
        ReadAsync(puuid, isCurrentUser, cancellationToken);

    internal Task<RankedOverview?> GetRecentAsync(string puuid, CancellationToken token) =>
        ReadAsync(puuid, false, token, TimeSpan.FromMinutes(2));

    private async Task<RankedOverview?> ReadAsync(string puuid, bool isCurrentUser, CancellationToken cancellationToken,
        TimeSpan? freshness = null)
    {
        string session = PlayerHistorySession.Key;
        string scope = await _context(cancellationToken).ConfigureAwait(false);
        if (session != PlayerHistorySession.Key) return null;
        if (isCurrentUser) _currentPuuid = puuid;
        bool readCurrent = isCurrentUser || _currentPuuid == puuid;
        var readResult = await _cache.GetSharedLatestWithMetadataAsync($"record-v3:{scope}:{puuid}", $"{session}:{readCurrent}", async token =>
        {
            var ranked = await _inner.GetAsync(puuid, readCurrent, token).ConfigureAwait(false);
            return ranked == null || session != PlayerHistorySession.Key ? null : new Snapshot(ranked.Queues, ranked.SeasonEndsAt);
        }, cancellationToken, freshness).ConfigureAwait(false);
        var value = readResult.Value;
        if (value == null || session != PlayerHistorySession.Key) return null;
        var result = new RankedOverview { IsCached = readResult.Cached, AcquiredAt = readResult.AcquiredAt };
        foreach (var item in value.Queues) result.Queues[item.Key] = item.Value;
        foreach (var item in value.SeasonEndsAt) result.SeasonEndsAt[item.Key] = item.Value;
        return result;
    }
}

/// <summary>按玩家、分页区间和对局 ID 保存战绩，空响应不覆盖已有记录。</summary>
internal sealed partial class CachedMatchHistoryService : IMatchHistoryService, IPlayerHistorySnapshotSource, ICompletePlayerHistoryStore
{
    private readonly IMatchHistoryService _inner;
    private readonly LocalDataCache<MatchHistoryResponse> _pages;
    private readonly LocalDataCache<MatchDetail> _details;
    private sealed record StoredBatch(DateTimeOffset AcquiredAt, MatchHistoryResponse Data);
    private readonly LocalDataCache<StoredBatch> _snapshots;
    private readonly Func<CancellationToken, Task<string>> _context;
    private readonly ConcurrentDictionary<(string Session, string Puuid, int Begin, int End), Lazy<Task<MatchHistoryResponse?>>> _pendingPages = new();

    internal CachedMatchHistoryService(IMatchHistoryService inner, string? root = null,
        Func<CancellationToken, Task<string>>? context = null)
    {
        _inner = inner;
        _context = context ?? (_ => Task.FromResult(PlayerHistorySession.Key));
        string directory = root ?? LocalDataCache<MatchHistoryResponse>.Root;
        _pages = new(Path.Combine(directory, "player-data", "history"), TimeSpan.FromDays(30),
            value => value.Games is { Games: not null } data &&
                (data.Games.Count > 0 || data.MissingSummaryCount > 0 ||
                 data.IsTotalKnown && !data.HasMore && data.GameIndexEnd < data.GameIndexBegin) &&
                data.Games.All(game => game != null && game.GameId > 0));
        _details = new(Path.Combine(directory, "player-data", "details"), TimeSpan.FromDays(30),
            value => value.GameId > 0 && value.participants?.Count > 0);
        _snapshots = new(Path.Combine(directory, "player-data", "snapshots"), TimeSpan.FromDays(30),
            value => value.Data?.Games != null);
        _completeHistory = new(Path.Combine(directory, "player-data", "complete-history"), TimeSpan.FromDays(30),
            value => value.Content is { Length: > 0 });
    }

    public Task<PlayerHistorySnapshot> ReadSnapshotAsync(string puuid, CancellationToken cancellationToken) =>
        ReadSnapshotAsync(puuid, null, cancellationToken);

    public Task<PlayerHistorySnapshot> ReadSnapshotAsync(string puuid,
        Action<IReadOnlyList<MatchHistoryGame>>? preview, CancellationToken cancellationToken) =>
        ReadSnapshotAsync(puuid, MatchDataPolicy.SummaryLimit, preview, cancellationToken);

    public async Task<PlayerHistorySnapshot> ReadSnapshotAsync(string puuid, int limit,
        Action<IReadOnlyList<MatchHistoryGame>>? preview, CancellationToken cancellationToken)
    {
        if (limit is not (MatchDataPolicy.LiveSummaryLimit or MatchDataPolicy.SummaryLimit))
            throw new ArgumentOutOfRangeException(nameof(limit));
        bool fresh = false;
        Exception? failure = null;
        string session = PlayerHistorySession.Key;
        string scope = await _context(cancellationToken).ConfigureAwait(false);
        if (session != PlayerHistorySession.Key) throw new OperationCanceledException("客户端会话已变化。");
        var stored = await _snapshots.GetLatestOrCachedAsync($"v3:{scope}:{puuid}:limit:{limit}", async () =>
        {
            try
            {
                var page = await (_inner is IProgressiveMatchHistoryService progressive && preview != null
                    ? progressive.GetPageAsync(puuid, 0, limit - 1, preview, cancellationToken)
                    : _inner.GetPageAsync(puuid, 0, limit - 1, cancellationToken)).ConfigureAwait(false);
                if (session != PlayerHistorySession.Key) throw new OperationCanceledException("客户端会话已变化。");
                if (page?.Games == null) throw new IOException("战绩摘要未返回有效数据");
                fresh = true;
                return new StoredBatch(DateTimeOffset.UtcNow, page);
            }
            catch (Exception error) { failure = error; throw; }
        }, cancellationToken).ConfigureAwait(false);
        if (session != PlayerHistorySession.Key) throw new OperationCanceledException("客户端会话已变化。");
        return new(puuid, stored?.Data, stored?.AcquiredAt ?? DateTimeOffset.UtcNow,
            stored == null ? HistoryDataState.Unavailable : fresh ? HistoryDataState.Ready : HistoryDataState.Cached, failure?.Message)
            { IsPermanentFailure = failure != null && PlayerHistorySnapshot.IsPermanent(failure), RequestedCount = limit };
    }

    public async Task<MatchHistoryResponse?> GetPageAsync(string puuid, int beginIndex, int endIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string session = PlayerHistorySession.Key;
        string scope = await _context(cancellationToken).ConfigureAwait(false);
        if (session != PlayerHistorySession.Key) return null;
        var key = (session, puuid, beginIndex, endIndex);
        Lazy<Task<MatchHistoryResponse?>>? candidate = null;
        candidate = new(() => ReadPageAsync(key, scope, candidate!));
        // A closed card only cancels its own wait, not the batch shared with another view.
        var result = await _pendingPages.GetOrAdd(key, candidate).Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        return session == PlayerHistorySession.Key ? result : null;
    }

    private async Task<MatchHistoryResponse?> ReadPageAsync((string Session, string Puuid, int Begin, int End) key, string scope,
        Lazy<Task<MatchHistoryResponse?>> request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var result = await _pages.GetLatestWithMetadataAsync($"v3:{scope}:{key.Puuid}:{key.Begin}:{key.End}", async () =>
            {
                var value = await _inner.GetPageAsync(key.Puuid, key.Begin, key.End, deadline.Token).ConfigureAwait(false);
                return key.Session == PlayerHistorySession.Key ? value : null;
            }, deadline.Token).ConfigureAwait(false);
            return result.Value == null ? null : new MatchHistoryResponse
            {
                Games = result.Value.Games,
                IsCached = result.Cached,
                AcquiredAt = result.AcquiredAt
            };
        }
        finally { _pendingPages.TryRemove(new KeyValuePair<(string, string, int, int), Lazy<Task<MatchHistoryResponse?>>>(key, request)); }
    }

    // 全量导出仍要求完整读取，不将历史分页缓存当作完整的导出结果。
    public Task<MatchHistoryResponse?> GetAllAsync(string puuid, int maxGames = 5000, CancellationToken cancellationToken = default) =>
        _inner.GetAllAsync(puuid, maxGames, cancellationToken);

    public async Task<MatchDetail?> GetDetailAsync(long gameId, bool useCache = true, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string session = PlayerHistorySession.Key;
        string scope = await _context(cancellationToken).ConfigureAwait(false);
        if (session != PlayerHistorySession.Key) return null;
        // v4 includes full-roster provenance and the previously omitted killing-spree field.
        string key = $"v4:{scope}:" + gameId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Task<MatchDetail?> read = useCache
            ? _details.GetAsync(key, () => ReadDetailAsync(gameId, useCache, session), cancellationToken, requestContext: session)
            : _details.GetLatestOrCachedAsync(key, () => ReadDetailAsync(gameId, useCache, session));
        var result = await read.WaitAsync(cancellationToken).ConfigureAwait(false);
        return session == PlayerHistorySession.Key ? result : null;
    }

    private async Task<MatchDetail?> ReadDetailAsync(long gameId, bool useCache, string session)
    {
        // The download belongs to the shared cache, not to the first window waiting for it.
        using var deadline = new CancellationTokenSource(MatchDataPolicy.DetailTimeout);
        var value = await _inner.GetDetailAsync(gameId, useCache, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
        if (session != PlayerHistorySession.Key) throw new OperationCanceledException("客户端会话已变化。");
        return value;
    }

    public void ClearDetailCache()
    {
        foreach (var cache in LocalCacheRegistry.Find(_details.DirectoryPath)) cache.Clear();
        _inner.ClearDetailCache();
    }
}
