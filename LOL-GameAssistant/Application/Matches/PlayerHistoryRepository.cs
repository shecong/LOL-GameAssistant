using LOL_GameAssistant.Domain.Matches;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace LOL_GameAssistant.Application.Matches;

/// <summary>所有窗口共用摘要、详情及在途请求；等待者取消不取消共享网络请求。</summary>
public sealed class PlayerHistoryRepository
{
    private static readonly ConditionalWeakTable<IMatchHistoryService, PlayerHistoryRepository> Instances = new();

    public static PlayerHistoryRepository For(IMatchHistoryService source) => Instances.GetValue(source, value => new(value));

    public static void ClearAll()
    { foreach (var instance in Instances) instance.Value.Clear(); }

    public static (int Entries, long Bytes) MeasureAll()
    {
        var sizes = Instances.Select(instance => instance.Value.Measure()).ToArray();
        return (sizes.Sum(size => size.Entries), sizes.Sum(size => size.Bytes));
    }

    private readonly IMatchHistoryService _source;
    private readonly TimeProvider _clock;
    private readonly Func<string> _context;
    private readonly ClientSessionContext? _clientSession;
    private readonly ConcurrentDictionary<(string Context, string Puuid, int Limit), PlayerHistorySnapshot> _snapshots = new();
    private readonly ConcurrentDictionary<(string Context, string Puuid, int Limit), Lazy<Task<PlayerHistorySnapshot>>> _batches = new();
    private readonly ConcurrentDictionary<(string Context, long Id), Lazy<Task<MatchDetail?>>> _details = new();
    private readonly SemaphoreSlim _detailGate = new(MatchDataPolicy.DetailConcurrency);
    // General query consumers keep their previous cache-warming behavior.
    // Live reads have an owner count so a retired roster need not finish paging.
    private sealed class LiveInterest
    {
        internal readonly CancellationTokenSource Stop = new();
        internal int Count;
    }
    private readonly Dictionary<Lazy<Task<PlayerHistorySnapshot>>, LiveInterest> _liveInterests = new();
    private long _generation, _snapshotBytes;
    private const int SnapshotByteBudget = 24 * 1024 * 1024;
    private readonly object _cacheGate = new();
    private readonly Dictionary<(string Context, long Id), MatchDetail> _completedSelections = new();

    public PlayerHistoryRepository(IMatchHistoryService source, TimeProvider? clock = null, Func<string>? context = null)
    {
        _source = source;
        _clock = clock ?? TimeProvider.System;
        _context = context ?? (() => PlayerHistorySession.Key);
        _clientSession = context == null ? PlayerHistorySession.Current : null;
    }

    public event Action<string>? Diagnostic;
    internal event Action<string, string, int, IReadOnlyList<MatchHistoryGame>>? PreviewReceived;

    public int AvailableDetailSlots => _detailGate.CurrentCount;

    public PlayerHistorySnapshot? Peek(string puuid, int limit = MatchDataPolicy.SummaryLimit) =>
        _snapshots.GetValueOrDefault((_context(), puuid, limit));

    public async Task<PlayerHistorySnapshot> GetBatchAsync(string puuid, CancellationToken token = default,
        bool refresh = false, int limit = MatchDataPolicy.SummaryLimit)
    {
        token.ThrowIfCancellationRequested();
        if (limit is not (MatchDataPolicy.LiveSummaryLimit or MatchDataPolicy.SummaryLimit))
            throw new ArgumentOutOfRangeException(nameof(limit));
        var session = _clientSession?.Capture();
        var key = (session?.Key ?? _context(), puuid, limit);
        if (!refresh && _snapshots.TryGetValue(key, out var previous) && !previous.IsStale &&
            _clock.GetUtcNow() - previous.AcquiredAt < MatchDataPolicy.Freshness) return previous;
        Lazy<Task<PlayerHistorySnapshot>>? candidate = null;
        Lazy<Task<PlayerHistorySnapshot>> pending;
        LiveInterest? interest = null;
        lock (_cacheGate)
        {
            long generation = _generation;
            if (!_batches.TryGetValue(key, out pending!))
            {
                var owner = limit == MatchDataPolicy.LiveSummaryLimit ? new LiveInterest() : null;
                candidate = new(() => ReadBatchAsync(key, generation, candidate!, owner, session?.Token ?? default));
                pending = _batches.GetOrAdd(key, candidate);
                if (owner != null) _liveInterests[pending] = owner;
            }
            if (_liveInterests.TryGetValue(pending, out interest)) interest.Count++;
        }
        try
        {
            var result = await pending.Value.WaitAsync(token).ConfigureAwait(false);
            if (_context() != key.Item1) throw new OperationCanceledException("客户端会话已变化。");
            return result;
        }
        finally
        {
            if (interest != null)
            {
                bool last;
                lock (_cacheGate) last = --interest.Count == 0 && _liveInterests.ContainsKey(pending);
                if (last) _ = RetireUnobservedAsync(key, pending, interest);
            }
        }
    }

    private async Task<PlayerHistorySnapshot> ReadBatchAsync((string Context, string Puuid, int Limit) key, long generation,
        Lazy<Task<PlayerHistorySnapshot>> request, LiveInterest? interest, CancellationToken session)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var deadline = interest == null
            ? CancellationTokenSource.CreateLinkedTokenSource(session)
            : CancellationTokenSource.CreateLinkedTokenSource(session, interest.Stop.Token);
        deadline.CancelAfter(MatchDataPolicy.LoadTimeout);
        PlayerHistorySnapshot result;
        try
        {
            if (_source is IPlayerHistorySnapshotSource snapshots)
                result = await snapshots.ReadSnapshotAsync(key.Puuid, key.Limit, page =>
                {
                    if (!deadline.IsCancellationRequested && _context() == key.Context &&
                        _batches.TryGetValue(key, out var owner) && ReferenceEquals(owner, request))
                        PreviewReceived?.Invoke(key.Context, key.Puuid, key.Limit, page);
                }, deadline.Token).ConfigureAwait(false);
            else
            {
                var data = await _source.GetPageAsync(key.Puuid, 0, key.Limit - 1, deadline.Token)
                    .WaitAsync(deadline.Token).ConfigureAwait(false);
                result = new(key.Puuid, data, _clock.GetUtcNow(), data?.Games == null ? HistoryDataState.Unavailable : HistoryDataState.Ready);
            }
            session.ThrowIfCancellationRequested();
            result = result with { RequestedCount = key.Limit };
            if (!result.Available)
            {
                Diagnostic?.Invoke($"摘要 {result.State} · {timer.ElapsedMilliseconds}ms");
                return _snapshots.TryGetValue(key, out var previous)
                    ? previous with { State = HistoryDataState.Cached, Error = result.Error, IsPermanentFailure = result.IsPermanentFailure }
                    : result;
            }
            lock (_cacheGate)
            {
                if (generation == _generation && !session.IsCancellationRequested && _context() == key.Context &&
                    _batches.TryGetValue(key, out var pending) && pending == request)
                {
                    if (result.PayloadBytes <= SnapshotByteBudget)
                    {
                        if (_snapshots.TryRemove(key, out var replaced)) _snapshotBytes -= replaced.PayloadBytes;
                        while (_snapshots.Count >= 128 || _snapshotBytes + result.PayloadBytes > SnapshotByteBudget)
                        {
                            var oldest = _snapshots.MinBy(entry => entry.Value.AcquiredAt);
                            if (_snapshots.TryRemove(oldest.Key, out var removed)) _snapshotBytes -= removed.PayloadBytes;
                        }
                        _snapshots[key] = result;
                        _snapshotBytes += result.PayloadBytes;
                    }
                }
            }
            Diagnostic?.Invoke($"摘要 {result.State} · 返回 {result.ReturnedCount}/{result.RequestedCount} · {timer.ElapsedMilliseconds}ms");
            return result;
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            Diagnostic?.Invoke($"摘要 {error.GetType().Name} · {timer.ElapsedMilliseconds}ms");
            return _snapshots.TryGetValue(key, out var previous)
                ? previous with { State = HistoryDataState.Cached, Error = error.Message, IsPermanentFailure = PlayerHistorySnapshot.IsPermanent(error) }
                : new(key.Puuid, null, _clock.GetUtcNow(), HistoryDataState.Unavailable, error.Message)
                    { IsPermanentFailure = PlayerHistorySnapshot.IsPermanent(error), RequestedCount = key.Limit };
        }
        finally
        {
            lock (_cacheGate)
            {
                _batches.TryRemove(new KeyValuePair<(string, string, int), Lazy<Task<PlayerHistorySnapshot>>>(key, request));
                _liveInterests.Remove(request);
            }
            interest?.Stop.Dispose();
        }
    }

    private async Task RetireUnobservedAsync((string Context, string Puuid, int Limit) key,
        Lazy<Task<PlayerHistorySnapshot>> request, LiveInterest interest)
    {
        // A roster can rebuild and reattach within one UI turn.
        await Task.Delay(300).ConfigureAwait(false);
        lock (_cacheGate)
        {
            if (interest.Count != 0 || !_liveInterests.ContainsKey(request)) return;
            _batches.TryRemove(new KeyValuePair<(string, string, int), Lazy<Task<PlayerHistorySnapshot>>>(key, request));
            _liveInterests.Remove(request);
        }
        try { await interest.Stop.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { /* request completed while relinquishing ownership */ }
    }

    public void InvalidatePlayer(string puuid)
    {
        string context = _context();
        lock (_cacheGate)
        {
            foreach (int limit in new[] { MatchDataPolicy.LiveSummaryLimit, MatchDataPolicy.SummaryLimit })
            {
                var key = (context, puuid, limit);
                if (_snapshots.TryRemove(key, out var expired)) _snapshotBytes -= expired.PayloadBytes;
                _batches.TryRemove(key, out _);
            }
        }
    }

    // Production sources already retain details on disk. Keep only a bounded fallback
    // for other sources that do not have their own completed-detail cache.
    public async Task<MatchDetail?> GetSelectedDetailAsync(long id, Func<MatchDetail, bool> validate,
        bool refresh, CancellationToken token)
    {
        var key = (_context(), id);
        long generation;
        lock (_cacheGate)
        {
            generation = _generation;
            if (refresh) _completedSelections.Remove(key);
            else if (_completedSelections.TryGetValue(key, out var existing) && validate(existing))
                return existing;
        }

        var detail = await _source.GetDetailAsync(id, !refresh, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (key.Item1 != _context()) throw new IOException("客户端会话已变化，请重新查询。");
        if (detail == null || !validate(detail)) return null;
        if (_source is not ICompletePlayerHistoryStore)
        {
            lock (_cacheGate)
            {
                if (generation == _generation)
                {
                    if (_completedSelections.Count >= 64 && !_completedSelections.ContainsKey(key))
                        _completedSelections.Remove(_completedSelections.Keys.First());
                    _completedSelections[key] = detail;
                }
            }
        }
        return detail;
    }

    public async Task<MatchDetail?> GetDetailAsync(long id, CancellationToken token = default, TimeSpan? requestTimeout = null)
    {
        token.ThrowIfCancellationRequested();
        var key = (_context(), id);
        Lazy<Task<MatchDetail?>>? candidate = null;
        candidate = new(() => ReadDetailAsync(key, candidate!, requestTimeout ?? MatchDataPolicy.DetailTimeout));
        return await _details.GetOrAdd(key, candidate).Value.WaitAsync(token).ConfigureAwait(false);
    }

    private async Task<MatchDetail?> ReadDetailAsync((string Context, long Id) key, Lazy<Task<MatchDetail?>> request, TimeSpan timeout)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        bool acquired = false;
        try
        {
            using var total = new CancellationTokenSource(MatchDataPolicy.LoadTimeout);
            await _detailGate.WaitAsync(total.Token).ConfigureAwait(false);
            acquired = true;
            long queued = elapsed.ElapsedMilliseconds;
            using var network = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            network.CancelAfter(timeout);
            var result = await _source.GetDetailAsync(key.Id, cancellationToken: network.Token).WaitAsync(network.Token).ConfigureAwait(false);
            Diagnostic?.Invoke($"详情 {(result == null ? "空响应" : "完成")} · 排队 {queued}ms · 请求 {elapsed.ElapsedMilliseconds - queued}ms");
            return result;
        }
        finally
        {
            if (acquired) _detailGate.Release();
            _details.TryRemove(new KeyValuePair<(string, long), Lazy<Task<MatchDetail?>>>(key, request));
        }
    }

    public (int Entries, long Bytes) Measure()
    {
        MatchDetail[] details;
        long bytes; int count;
        lock (_cacheGate)
        {
            details = _completedSelections.Values.ToArray();
            count = _snapshots.Count + details.Length;
            bytes = _snapshotBytes;
        }
        return (count, bytes + details.Sum(value => (long)System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value).Length));
    }

    public void Clear()
    {
        lock (_cacheGate)
        {
            _generation++;
            _snapshots.Clear();
            _snapshotBytes = 0;
            _batches.Clear();
            _details.Clear();
            _completedSelections.Clear();
        }
    }
}
