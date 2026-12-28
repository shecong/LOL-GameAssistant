using System.Diagnostics;
using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Application.Runtime;

internal enum GameWork { Roster, DraftBuild, DraftActions, SessionIdentity, PhaseSync, Catalog, Updates, VisualUpdates }

/// <summary>Supervises UI-owned async loops. No polling thread: the caller supplies the event and lease.</summary>
internal sealed class BackgroundTaskScheduler(Action<Exception> report) : IDisposable
{
    private readonly Dictionary<GameWork, CancellationTokenSource> _running = [];
    private bool _disposed;
    private long _started, _completed, _canceled, _failed;
    private double _lastDuration;

    public string Summary => $"运行 {(_running.Count == 0 ? "无" : string.Join(", ", _running.Keys))} · 启动 {_started} · 完成 {_completed} · 取消 {_canceled} · 异常 {_failed} · 上次耗时 {_lastDuration:F0} ms";
    public int Count => _running.Count;

    public void Start(GameWork key, CancellationToken parent, Func<CancellationToken, Task> run)
    {
        if (_disposed || parent.IsCancellationRequested) return;
        if (_running.TryGetValue(key, out var current) && !current.IsCancellationRequested) return;
        var source = CancellationTokenSource.CreateLinkedTokenSource(parent);
        _running[key] = source;
        _started++;
        _ = ExecuteAsync(key, source, run);
    }

    private async Task ExecuteAsync(GameWork key, CancellationTokenSource source, Func<CancellationToken, Task> run)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            await run(source.Token);
            if (source.IsCancellationRequested) _canceled++; else _completed++;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { _canceled++; }
        catch (Exception error) { _failed++; report(error); }
        finally
        {
            _lastDuration = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (_running.GetValueOrDefault(key) == source) _running.Remove(key);
            source.Dispose();
        }
    }

    public void Stop(GameWork key)
    {
        if (_running.Remove(key, out var current)) current.Cancel();
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var key in _running.Keys.ToArray()) Stop(key);
    }
}

internal enum RuntimeMode { Idle, Lobby, Draft, Loading, Silent, Interactive }

internal static class PerformanceManager
{
    public static RuntimeMode Mode(GameFlowPhase phase, bool interactive) => phase switch
    {
        GameFlowPhase.Closed or GameFlowPhase.None => RuntimeMode.Idle,
        GameFlowPhase.ChampSelect => RuntimeMode.Draft,
        GameFlowPhase.GameStart or GameFlowPhase.Reconnect => RuntimeMode.Loading,
        GameFlowPhase.InProgress => interactive ? RuntimeMode.Interactive : RuntimeMode.Silent,
        _ => RuntimeMode.Lobby
    };

    public static bool NeedsRoster(RuntimeMode mode, bool announce) =>
        mode is RuntimeMode.Draft or RuntimeMode.Interactive || mode == RuntimeMode.Silent && announce;

    public static bool HasRosterConsumer(GameFlowPhase phase, bool visible, bool gameKda, bool draftKda) =>
        visible || phase == GameFlowPhase.InProgress && gameKda || phase == GameFlowPhase.ChampSelect && draftKda;

    public static bool AllowMaintenance(GameFlowPhase phase) => phase is
        GameFlowPhase.Closed or GameFlowPhase.None or GameFlowPhase.Lobby or GameFlowPhase.EndOfGame;
}
