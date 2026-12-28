using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>版本隔离的本地只读数据缓存；合并重复请求，失败不落盘。</summary>
internal sealed class LocalDataCache<T> : ILocalCacheStore where T : class
{
    internal const int DefaultMaxEntries = 512;

    /// <summary>缓存数据及其保存时间，供有效期检查使用。</summary>
    private sealed record Entry(DateTimeOffset SavedAt, T Value);
    private readonly string _directory;
    private readonly TimeSpan _ttl;
    private readonly Func<T, bool> _valid;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, Entry> _memory = new();
    private readonly LruKeyOrder? _accessOrder;
    private int _maxEntries = DefaultMaxEntries;
    private readonly ConcurrentDictionary<(int Generation, string Key, string? Context), Lazy<Task<T?>>> _pending = new();
    private readonly object _sync = new();
    private readonly object _diskSync = new();
    private long _nextCleanup;
    private readonly ConcurrentDictionary<(int Generation, string Key, string Context), Lazy<Task<(T? Value, bool Cached, DateTimeOffset? AcquiredAt)>>> _latest = new();
    private int _generation;

    private sealed class RequestOrder
    { public long Latest; public int Active; }

    private readonly Dictionary<(int Generation, string Key), RequestOrder> _orders = new();
    private long _requestSequence;
    public string DirectoryPath => _directory;

    /// <summary>返回当前用户用于存储游戏数据缓存的根目录。</summary>
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOL-GameAssistant", "cache", "v1");

    /// <summary>初始化 LocalDataCache 的实例状态，并保存传入的依赖或数据。</summary>
    public LocalDataCache(string directory, TimeSpan ttl, Func<T, bool> valid, TimeProvider? clock = null,
        bool useLru = false)
    {
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _ttl = ttl;
        _valid = valid;
        _clock = clock ?? TimeProvider.System;
        if (useLru) _accessOrder = new();
        LocalCacheRegistry.Register(this);
    }

    internal void SetMemoryLimit(int maxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        lock (_sync)
        {
            if (_maxEntries == maxEntries) return;
            _maxEntries = maxEntries;
            TrimMemory(maxEntries);
        }
    }

    /// <summary>优先返回有效内存缓存；合并同键加载请求，调用方取消只结束自己的等待。</summary>
    public Task<T?> GetAsync(string key, Func<Task<T?>> load, CancellationToken cancellationToken = default,
        string? requestContext = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lazy<Task<T?>> pending;
        lock (_sync)
        {
            if (TryGetFresh(key, out var entry)) return Task.FromResult<T?>(entry.Value);
            int generation = _generation;
            pending = _pending.GetOrAdd((generation, key, requestContext), _ =>
                new Lazy<Task<T?>>(() => ReadOrLoadAsync(key, load, generation, pendingContext: requestContext)));
        }
        return pending.Value.WaitAsync(cancellationToken);
    }

    /// <summary>动态玩家数据优先请求接口；空响应使用最近有效缓存，不覆盖原缓存。</summary>
    public Task<T?> GetLatestOrCachedAsync(string key, Func<Task<T?>> load, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int generation;
        lock (_sync) generation = _generation;
        return ReadOrLoadAsync(key, load, generation, networkFirst: true, cancellationToken);
    }

    internal Task<(T? Value, bool Cached, DateTimeOffset? AcquiredAt)> GetLatestWithMetadataAsync(
        string key, Func<Task<T?>> load, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        int generation;
        lock (_sync) generation = _generation;
        return ReadLatestWithMetadataAsync(key, load, generation, token);
    }

    private async Task<(T? Value, bool Cached, DateTimeOffset? AcquiredAt)> ReadLatestWithMetadataAsync(
        string key, Func<Task<T?>> load, int generation, CancellationToken token)
    {
        bool fresh = false;
        var value = await ReadOrLoadAsync(key, async () =>
        {
            var result = await load().ConfigureAwait(false);
            fresh = result != null && _valid(result);
            return result;
        }, generation, networkFirst: true, cancellationToken: token).ConfigureAwait(false);
        DateTimeOffset? at; lock (_sync) at = _memory.TryGetValue(key, out var entry) ? entry.SavedAt : null;
        return (value, value != null && !fresh, at);
    }

    internal Task<(T? Value, bool Cached, DateTimeOffset? AcquiredAt)> GetSharedLatestWithMetadataAsync(
        string key, string context, Func<CancellationToken, Task<T?>> load, CancellationToken token,
        TimeSpan? freshness = null)
    {
        token.ThrowIfCancellationRequested();
        Lazy<Task<(T? Value, bool Cached, DateTimeOffset? AcquiredAt)>> pending;
        lock (_sync)
        {
            if (freshness is { } maxAge && TryGetFresh(key, out var entry, maxAge))
                return Task.FromResult<(T?, bool, DateTimeOffset?)>((entry.Value, true, entry.SavedAt));

            int generation = _generation;
            var identity = (generation, key, context);
            Lazy<Task<(T? Value, bool Cached, DateTimeOffset? AcquiredAt)>>? candidate = null;
            candidate = new(async () =>
            {
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    return await ReadLatestWithMetadataAsync(key,
                        () => load(deadline.Token).WaitAsync(deadline.Token), generation, deadline.Token).ConfigureAwait(false);
                }
                finally { _latest.TryRemove(new(identity, candidate!)); }
            });
            pending = _latest.GetOrAdd(identity, candidate);
        }
        return pending.Value.WaitAsync(token);
    }

    private bool TryGetFresh(string key, out Entry entry, TimeSpan? maxAge = null)
    {
        if (!_memory.TryGetValue(key, out entry!) || !Fresh(entry) ||
            (maxAge is { } age && _clock.GetUtcNow() - entry.SavedAt >= age)) return false;
        _accessOrder?.Touch(key);
        return true;
    }

    /// <summary>检查缓存时间和数据有效性，排除过期或时间异常的条目。</summary>
    private bool Fresh(Entry entry) => entry.SavedAt <= _clock.GetUtcNow() &&
        _clock.GetUtcNow() - entry.SavedAt < _ttl && entry.Value != null && _valid(entry.Value);

    /// <summary>优先读取有效磁盘缓存，缺失时加载数据并以临时文件方式保存。</summary>
    private async Task<T?> ReadOrLoadAsync(string key, Func<Task<T?>> load, int generation,
        bool networkFirst = false, CancellationToken cancellationToken = default, string? pendingContext = null)
    {
        // 缓存键可能包含 URL 或版本分隔符；使用摘要作为文件名，避免非法字符及路径嵌套。
        string file = Path.Combine(_directory, CacheFileName(key));
        RequestOrder order;
        long sequence;
        lock (_sync)
        {
            if (!_orders.TryGetValue((generation, key), out order!)) _orders[(generation, key)] = order = new();
            order.Active++;
            order.Latest = sequence = ++_requestSequence;
        }
        ScheduleDiskCleanup();
        bool CanRemember() => generation == _generation && order.Latest == sequence;
        try
        {
            T? fallback = null;
            if (networkFirst)
            {
                lock (_sync)
                    if (TryGetFresh(key, out var memory)) fallback = memory.Value;
            }
            try
            {
                // A fresh in-memory fallback already covers offline recovery. Avoid rereading
                // the same JSON on every player refresh. Cold disk work never runs on the UI.
                if (fallback == null)
                {
                    var entry = await Task.Run(() =>
                    {
                        lock (_diskSync)
                        {
                            if (!File.Exists(file)) return null;
                            using var stream = File.OpenRead(file);
                            return stream.Length <= 8 * 1024 * 1024 ? JsonSerializer.Deserialize<Entry>(stream) : null;
                        }
                    }).ConfigureAwait(false);
                    if (entry != null && Fresh(entry))
                    {
                        lock (_sync)
                        {
                            if (_memory.TryGetValue(key, out var current) && Fresh(current) && current.SavedAt > entry.SavedAt)
                                entry = current;
                            if (CanRemember()) Remember(key, entry);
                        }
                        if (!networkFirst) return entry.Value;
                        fallback ??= entry.Value;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }

            T? value;
            try { value = await load().ConfigureAwait(false); }
            catch (Exception ex) when (networkFirst && fallback != null && ex is HttpRequestException or IOException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return fallback;
            }
            cancellationToken.ThrowIfCancellationRequested();
            // 不缓存空响应或不完整结果，防止一次网络失败影响后续窗口查询。
            if (value == null || !_valid(value)) return fallback ?? value;
            var saved = new Entry(_clock.GetUtcNow(), value);
            lock (_sync) { if (CanRemember()) Remember(key, saved); }
            await Task.Run(async () =>
            {
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(_directory);
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(saved)).ConfigureAwait(false);
                    // 内容完整写入临时文件后再替换正式缓存，减少进程中断留下半份 JSON 的风险。
                    lock (_diskSync)
                        lock (_sync)
                        {
                            // 清理前开始的下载可返回给原调用者，但不能把旧数据重新写回缓存。
                            if (CanRemember())
                            {
                                File.Move(temporary, file, overwrite: true);
                                // 写盘完成不代表又访问了图标，也不应把已淘汰的图标重新放回内存。
                                if (_accessOrder == null) Remember(key, saved);
                            }
                        }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                finally
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }).ConfigureAwait(false);
            return value;
        }
        // 无论读取成功、失败还是抛出异常，都允许同一键后续重新发起加载。
        finally
        {
            lock (_sync)
            {
                if (--order.Active == 0 && _orders.TryGetValue((generation, key), out var current) && ReferenceEquals(current, order))
                    _orders.Remove((generation, key));
            }
            if (!networkFirst) _pending.TryRemove((generation, key, pendingContext), out _);
        }
    }

    public (int Entries, long Bytes) MeasureMemory()
    {
        Entry[] snapshot;
        lock (_sync) snapshot = _memory.Values.ToArray();
        return (snapshot.Length, snapshot.Sum(entry => (long)JsonSerializer.SerializeToUtf8Bytes(entry.Value).Length));
    }

    public void Clear()
    {
        lock (_diskSync)
        {
            LOL_GameAssistant.Infrastructure.Files.CacheFiles.ValidateRoot(_directory);
            lock (_sync)
            {
                _generation++;
                _memory.Clear();
                _accessOrder?.Clear();
                _pending.Clear();
                _latest.Clear();
                _orders.Clear();
            }
            var result = LOL_GameAssistant.Infrastructure.Files.CacheFiles.Clear(_directory, CancellationToken.None);
            if (result.Errors > 0) throw new IOException($"{result.Errors} 个缓存文件无法清理。");
        }
    }

    private static string CacheFileName(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json";

    private void ScheduleDiskCleanup()
    {
        long now = Environment.TickCount64;
        long next = Volatile.Read(ref _nextCleanup);
        if (now < next || Interlocked.CompareExchange(ref _nextCleanup, now + (long)TimeSpan.FromDays(1).TotalMilliseconds, next) != next) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(_directory)) return;
                LOL_GameAssistant.Infrastructure.Files.CacheFiles.ValidateRoot(_directory);
                var cutoff = _clock.GetUtcNow() - _ttl;
                foreach (string file in Directory.EnumerateFiles(_directory, "*.json"))
                {
                    string name = Path.GetFileName(file);
                    if (name.Length != 69 || !name.Take(64).All(Uri.IsHexDigit)) continue;
                    lock (_diskSync)
                        lock (_sync)
                        {
                            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0 &&
                                File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime &&
                                !_orders.Keys.Any(active => CacheFileName(active.Key) == name))
                                File.Delete(file);
                        }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        });
    }

    /// <summary>图标按最近使用顺序淘汰，其他缓存仍按保存时间淘汰。</summary>
    private void TrimMemory(int limit)
    {
        for (int excess = _memory.Count - limit; excess > 0; excess--)
        {
            string oldest = _accessOrder?.RemoveOldest() ?? _memory.MinBy(item => item.Value.SavedAt).Key;
            _memory.TryRemove(oldest, out _);
        }
    }

    private void Remember(string key, Entry entry)
    {
        if (!_memory.ContainsKey(key)) TrimMemory(_maxEntries - 1);
        _memory[key] = entry;
        _accessOrder?.Touch(key);
    }
}
