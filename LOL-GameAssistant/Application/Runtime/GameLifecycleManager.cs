using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Application.Runtime;

/// <summary>All writes are serialized by the UI dispatcher. A phase lease expires even on a short disconnect.</summary>
internal sealed class GameLifecycleManager : IDisposable
{
    private CancellationTokenSource _lease = new();
    private bool _disposed, _observed;
    private long _revision;
    public long Revision => Interlocked.Read(ref _revision);
    public GameFlowPhase Phase { get; private set; } = GameFlowPhase.Closed;
    public GameSessionContext? Session { get; private set; }
    public bool Suspended { get; private set; }
    public CancellationToken Token => _disposed ? new(true) : _lease.Token;
    public static bool IsEnd(GameFlowPhase phase) => phase is GameFlowPhase.WaitingForStats or
        GameFlowPhase.EndOfGame or GameFlowPhase.TerminatedInError;

    public bool Move(string? value, long? expected = null, long gameId = 0)
    {
        if (_disposed || expected.HasValue && expected != Revision ||
            !Enum.TryParse<GameFlowPhase>(value, true, out var next) || !Enum.IsDefined(next) ||
            !string.Equals(value, next.ToString(), StringComparison.OrdinalIgnoreCase)) return false;
        bool active = next is GameFlowPhase.InProgress or GameFlowPhase.Reconnect or GameFlowPhase.GameStart;
        bool different = active && gameId > 0 && Session is { GameId: > 0 } old && old.GameId != gameId;
        if (active && !different && Session is { GameId: 0 } current && gameId > 0)
            current.GameId = gameId;
        if (_observed && !Suspended && !different && next == Phase) return false;
        _observed = true;
        Suspended = false;
        Phase = next;
        if (!active || different || next == GameFlowPhase.GameStart && Session?.GameId > 0 && gameId == 0)
        {
            Session?.Dispose();
            Session = null;
        }
        if (active) Session ??= new GameSessionContext(gameId);
        Rotate();
        return true;
    }

    public void Suspend()
    {
        if (_disposed || Suspended) return;
        Suspended = true;
        Phase = GameFlowPhase.Closed;
        Rotate();
    }

    private void Rotate()
    {
        Interlocked.Increment(ref _revision);
        var previous = _lease;
        _lease = Session == null || Suspended ? new() : CancellationTokenSource.CreateLinkedTokenSource(Session.Lifetime);
        previous.Cancel();
        previous.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _revision);
        _lease.Cancel();
        _lease.Dispose();
        Session?.Dispose();
        Session = null;
    }
}

internal sealed class GameSessionContext(long gameId) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    public long GameId { get; internal set; } = gameId;
    public CancellationToken Lifetime => _lifetime.Token;
    public void Dispose() { _lifetime.Cancel(); _lifetime.Dispose(); }
}
