namespace LOL_GameAssistant.Application.Runtime;

/// <summary>UI-owned roster lifetime. No polling while waiting for card results.</summary>
internal sealed class GameKdaCoordinator : IDisposable
{
    private TaskCompletionSource _ready = NewSignal();
    private CancellationTokenSource? _automatic;
    private CancellationTokenSource? _roster;
    public bool Sending { get; set; }
    public bool Sent { get; set; }
    public int Generation { get; private set; }
    public CancellationToken RosterToken => _roster?.Token ?? new(true);
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Begin(CancellationToken phase)
    {
        Reset();
        _roster = CancellationTokenSource.CreateLinkedTokenSource(phase);
    }

    public void MarkReady() => _ready.TrySetResult();

    public async Task WaitAsync(TimeSpan maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { await _ready.Task.WaitAsync(maximum, token); }
        catch (TimeoutException) { /* use the results received so far */ }
    }

    public void StopAutomatic()
    {
        var previous = _automatic;
        _automatic = null;
        previous?.Cancel();
    }

    public async Task ScheduleAsync(Func<CancellationToken, Task> send, Action<Exception> report)
    {
        if (_automatic != null || Sent || RosterToken.IsCancellationRequested) return;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(RosterToken);
        _automatic = scope;
        try
        {
            await WaitAsync(TimeSpan.FromSeconds(135), scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            if (!Sent && !Sending) await send(scope.Token);
        }
        catch (OperationCanceledException) when (scope.IsCancellationRequested) { }
        catch (Exception ex) { report(ex); }
        finally { if (_automatic == scope) _automatic = null; }
    }

    public void Reset()
    {
        Generation++;
        Sending = Sent = false;
        StopAutomatic();
        _roster?.Cancel();
        _roster?.Dispose();
        _roster = null;
        _ready = NewSignal();
    }

    public void Dispose() => Reset();
}
