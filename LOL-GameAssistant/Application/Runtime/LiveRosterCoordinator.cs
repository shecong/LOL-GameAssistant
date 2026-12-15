using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Application.Runtime;

/// <summary>UI dispatcher owns refresh intent; the lobby port owns sharing of in-flight reads.</summary>
internal sealed class LiveRosterCoordinator(ILobbyService? lobby = null)
{
    private TaskCompletionSource? _idle;
    private bool _queued, _queuedForce;
    private long _runningRevision, _queuedRevision;
    internal Task WhenIdle => _idle?.Task ?? Task.CompletedTask;

    internal void InvalidateSession() => lobby?.InvalidateSession();

    internal async Task<ActiveGameSnapshot?> ReadSessionAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long started = HistoryTiming.Start();
        try
        {
            var snapshot = await lobby!.GetCurrentSessionAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return snapshot;
        }
        finally { HistoryTiming.End(started, "roster", "session"); }
    }

    private static readonly int[] InGameDelays = [1000, 2500, 6000, 12000, 24000, 45000, 60000];
    private static readonly int[] DraftDelays = [0, 1500, 4500, 10000, 18000];

    internal async Task RefreshUntilReadyAsync(bool playing, Func<bool> needsRefresh, Func<bool, Task> refresh,
        CancellationToken token)
    {
        foreach (int delay in playing ? InGameDelays : DraftDelays)
        {
            if (!needsRefresh()) return;
            if (delay > 0) await Task.Delay(delay, token);
            token.ThrowIfCancellationRequested();
            if (!needsRefresh()) return;
            await refresh(!playing);
        }
    }

    internal async Task RefreshAsync(bool force, Func<bool, Task> refresh, Func<bool> active,
        Action<Exception> report, long revision = 0)
    {
        if (!active()) return;
        if (_idle != null)
        {
            if (force || revision > _runningRevision)
            {
                _queued = true;
                _queuedForce |= force;
                _queuedRevision = Math.Max(revision, _queuedRevision);
            }
            await _idle.Task;
            return;
        }
        var idle = _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _runningRevision = revision;
        try
        {
            do
            {
                _queued = false;
                _queuedForce = false;
                _queuedRevision = _runningRevision;
                try { await refresh(force); }
                catch (OperationCanceledException) { /* phase retired */ }
                catch (Exception error) { report(error); }
                force = _queuedForce;
                _runningRevision = _queuedRevision;
            } while (_queued && active());
        }
        finally
        {
            _idle = null;
            idle.TrySetResult();
        }
    }
}
