namespace LOL_GameAssistant.Application.Matches;

/// <summary>Bounded read slots, with a bounded preference for the roster's first page.</summary>
internal sealed class MatchReadPriorityGate(int limit)
{
    private const int MaxPreferredStreak = 3;
    private readonly object _sync = new();
    private TaskCompletionSource _changed = Signal();
    private int _active, _preferredWaiting, _regularWaiting, _preferredStreak;
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task EnterAsync(bool preferred, CancellationToken token)
    {
        lock (_sync) { if (preferred) _preferredWaiting++; else _regularWaiting++; }
        try
        {
            while (true)
            {
                Task wait;
                lock (_sync)
                {
                    token.ThrowIfCancellationRequested();
                    bool nextPreferred = _preferredWaiting != 0 &&
                        (_regularWaiting == 0 || _preferredStreak < MaxPreferredStreak);
                    if (_active < limit && preferred == nextPreferred)
                    {
                        _active++;
                        _preferredStreak = preferred ? Math.Min(MaxPreferredStreak, _preferredStreak + 1) : 0;
                        return;
                    }
                    wait = _changed.Task;
                }
                await wait.WaitAsync(token).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_sync)
            {
                if (preferred) _preferredWaiting--; else _regularWaiting--;
                if (_active < limit) Pulse();
            }
        }
    }

    public void Exit()
    {
        lock (_sync)
        {
            _active--;
            Pulse();
        }
    }

    private void Pulse()
    {
        var previous = _changed;
        _changed = Signal();
        previous.TrySetResult();
    }
}
