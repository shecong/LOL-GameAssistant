namespace LOL_GameAssistant.Application.Matches;

internal readonly record struct ClientSessionLease(string Key, string Transport, string? Account, CancellationToken Token);

/// <summary>First account observation binds the connection without retiring it; replacement identities retire it.</summary>
internal sealed class ClientSessionContext
{
    private readonly object _sync = new();
    private string _transport = "initial", _key = "initial";
    private string? _account;
    private CancellationTokenSource _current = new();

    internal string Key { get { lock (_sync) return _key; } }

    internal ClientSessionLease Capture()
    {
        lock (_sync) return new(_key, _transport, _account, _current.Token);
    }

    internal void SetClient(string transport)
    {
        CancellationTokenSource retired;
        lock (_sync)
        {
            if (_transport == transport) return;
            _transport = transport;
            _account = null;
            retired = Rotate();
        }
        _ = RetireAsync(retired);
    }

    internal bool ConfirmAccount(ClientSessionLease observed, string account) =>
        ConfirmAccount(observed, account, out _);

    internal bool ConfirmAccount(ClientSessionLease observed, string account, out ClientSessionLease bound)
    {
        bound = default;
        if (string.IsNullOrWhiteSpace(account)) return false;
        CancellationTokenSource? retired = null;
        lock (_sync)
        {
            if (observed.Key != _key) return false;
            if (_account != null && _account != account) retired = Rotate();
            _account = account;
            bound = new(_key, _transport, _account, _current.Token);
        }
        if (retired != null) _ = RetireAsync(retired);
        return true;
    }

    private CancellationTokenSource Rotate()
    {
        var previous = _current;
        _current = new();
        _key = Guid.NewGuid().ToString("N");
        return previous;
    }

    private static async Task RetireAsync(CancellationTokenSource source)
    {
        try { await source.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* a consumer cannot prevent other leases from retiring */ }
        finally { source.Dispose(); }
    }
}
