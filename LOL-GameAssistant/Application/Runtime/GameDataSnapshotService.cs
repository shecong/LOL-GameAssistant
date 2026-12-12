namespace LOL_GameAssistant.Application.Runtime;

/// <summary>One request per resource and account. Canceling a waiter never cancels other consumers.</summary>
internal sealed class GameDataSnapshotService<T>(Func<CancellationToken, Task<T?>> read,
    Func<string> account, TimeSpan ttl, TimeProvider? clock = null) where T : class
{
    private readonly object _sync = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private Task<T?>? _request;
    private string? _account;
    private long _generation, _completed;
    private int _requests, _hits;
    public (int Requests, int Shared) Statistics { get { lock (_sync) return (_requests, _hits); } }

    public void Invalidate()
    {
        lock (_sync) { _generation++; _request = null; }
    }

    public async Task<T?> GetAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string key = account();
        Task<T?> request;
        long generation;
        lock (_sync)
        {
            if (_account != key)
            {
                _account = key;
                _generation++;
                _request = null;
            }
            generation = _generation;
            if (_request == null || _request.IsCompleted && (!_request.IsCompletedSuccessfully ||
                _request.Result == null || _clock.GetElapsedTime(_completed) >= ttl))
            {
                _requests++;
                _request = ReadAsync(generation);
            }
            else _hits++;
            request = _request;
        }
        var snapshot = await request.WaitAsync(token).ConfigureAwait(false);
        lock (_sync) return generation == _generation && key == account() ? snapshot : null;
    }

    private async Task<T?> ReadAsync(long generation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await read(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        lock (_sync) if (_generation == generation) _completed = _clock.GetTimestamp();
        return result;
    }
}
