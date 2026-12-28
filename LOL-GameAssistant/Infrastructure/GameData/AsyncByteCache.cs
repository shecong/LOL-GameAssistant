namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>共享下载并限制内存占用，单个等待者取消不影响其他等待者。</summary>
internal sealed class AsyncByteCache(Func<string, Task<byte[]?>> download, long maxBytes = AsyncByteCache.DefaultMaxBytes)
{
    internal const long DefaultMaxBytes = 64L * 1024 * 1024;
    private readonly object _gate = new();
    private readonly Dictionary<string, Lazy<Task<byte[]?>>> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _entries = new(StringComparer.Ordinal);
    private readonly LruKeyOrder _order = new();
    private long _maxBytes = maxBytes;
    private long _bytes;

    internal void SetByteLimit(long limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        lock (_gate)
        {
            _maxBytes = limit;
            Trim();
        }
    }

    private void Trim()
    {
        while (_bytes > _maxBytes)
        {
            string key = _order.RemoveOldest();
            _bytes -= _entries[key].Length;
            _entries.Remove(key);
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _pending.Clear();
            _entries.Clear();
            _order.Clear();
            _bytes = 0;
        }
    }

    internal (int Entries, long Bytes) MeasureMemory()
    {
        lock (_gate) return (_entries.Count, _bytes);
    }

    internal Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lazy<Task<byte[]?>>? pending;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                _order.Touch(key);
                return Task.FromResult<byte[]?>(entry);
            }
            if (!_pending.TryGetValue(key, out pending))
            {
                pending = new(() => DownloadAsync(key, pending!));
                _pending.Add(key, pending);
            }
        }
        return pending.Value.WaitAsync(cancellationToken);
    }

    private async Task<byte[]?> DownloadAsync(string key, Lazy<Task<byte[]?>> pending)
    {
        byte[]? bytes = null;
        try { return bytes = await download(key).ConfigureAwait(false); }
        finally
        {
            lock (_gate)
            {
                if (_pending.TryGetValue(key, out var active) && active == pending)
                {
                    _pending.Remove(key);
                    if (bytes is { Length: > 0 } && bytes.Length <= _maxBytes)
                    {
                        _entries[key] = bytes;
                        _order.Touch(key);
                        _bytes += bytes.Length;
                        Trim();
                    }
                }
            }
        }
    }
}

/// <summary>由缓存自身的锁保护，命中和淘汰都无需扫描整个缓存。</summary>
internal sealed class LruKeyOrder
{
    private readonly LinkedList<string> _keys = new();
    private readonly Dictionary<string, LinkedListNode<string>> _nodes = new(StringComparer.Ordinal);

    internal void Touch(string key)
    {
        if (_nodes.TryGetValue(key, out var node))
        {
            if (node == _keys.Last) return;
            _keys.Remove(node);
            _keys.AddLast(node);
        }
        else _nodes.Add(key, _keys.AddLast(key));
    }

    internal string RemoveOldest()
    {
        string key = _keys.First!.Value;
        _keys.RemoveFirst();
        _nodes.Remove(key);
        return key;
    }

    internal void Clear()
    {
        _keys.Clear();
        _nodes.Clear();
    }
}
