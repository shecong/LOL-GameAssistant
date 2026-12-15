using LOL_GameAssistant.Application.Matches;

namespace LOL_GameAssistant.Infrastructure.Sgp;

/// <summary>Only shares simultaneous reads of the same token kind in one client lease.</summary>
internal sealed class ConcurrentCredentialReads
{
    private readonly object _sync = new();
    private readonly Dictionary<(string Session, bool League), Lazy<Task<string>>> _pending = new();

    internal async Task<string> GetAsync(ClientSessionLease lease, bool league,
        Func<bool, CancellationToken, Task<string>> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lease.Token.ThrowIfCancellationRequested();
        var key = (lease.Key, league);
        Lazy<Task<string>>? candidate = null;
        Lazy<Task<string>> request;
        lock (_sync)
        {
            if (!_pending.TryGetValue(key, out request!))
                _pending[key] = request = candidate = new(() => ReadAsync());
        }
        var result = await request.Value.WaitAsync(token).ConfigureAwait(false);
        lease.Token.ThrowIfCancellationRequested();
        return result;

        async Task<string> ReadAsync()
        {
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            scope.CancelAfter(MatchDataPolicy.SmallRequestTimeout);
            try { return await read(league, scope.Token).WaitAsync(scope.Token).ConfigureAwait(false); }
            finally
            {
                lock (_sync)
                    if (_pending.GetValueOrDefault(key) == candidate) _pending.Remove(key);
            }
        }
    }
}
