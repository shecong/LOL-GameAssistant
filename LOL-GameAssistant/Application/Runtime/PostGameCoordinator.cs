using LOL_GameAssistant.Application.Automation;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Application.Runtime;

/// <summary>One settlement across WaitingForStats → EndOfGame, including a brief reconnect.</summary>
internal sealed class PostGameCoordinator(PostGameAutomation automation, IApplicationSettingsStore settings,
    Action notify, Action<string> log, Action<Exception> report)
{
    private bool _notified, _started;
    private int _revision;
    private GameFlowPhase _phase;

    public void Observe(GameFlowPhase phase)
    {
        _phase = phase;
        automation.NotifyPhase(phase.ToString());
        if (phase is GameFlowPhase.ChampSelect or GameFlowPhase.GameStart or GameFlowPhase.InProgress)
        {
            _notified = _started = false;
            _revision++;
        }
    }

    public void ConnectionChanged()
    {
        _revision++;
        _phase = GameFlowPhase.Closed;
        automation.Reset();
    }

    public async Task FinishAsync(CancellationToken lifetime, bool resume = false)
    {
        if (!GameLifecycleManager.IsEnd(_phase) || lifetime.IsCancellationRequested) return;
        int revision = _revision;
        try
        {
            var config = settings.Load();
            if (!_notified && config.NotifyOnGameEnd)
            {
                _notified = true;
                try { notify(); } catch (Exception e) { report(e); }
            }
            if (revision != _revision || _phase == GameFlowPhase.TerminatedInError ||
                _started && !resume || automation.IsPaused || lifetime.IsCancellationRequested) return;
            _started = true;
            if (!config.AutoHonor && !config.AutoReturnToLobby) return;
            await automation.RunAsync(config.AutoHonor, config.AutoReturnToLobby,
                config.AutoReturnStartMatchmaking, lifetime, strategy: config.HonorStrategy);
            if (revision != _revision || lifetime.IsCancellationRequested) return;
            foreach (var step in automation.Snapshot()) log($"{step.Name} · {step.State} · {step.Detail}");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception e) { report(e); }
    }
}
