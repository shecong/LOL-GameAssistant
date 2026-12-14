using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.GameData;

namespace LOL_GameAssistant;

public partial class GameMain
{
    private bool _shownForMaintenance, _appChecked;
    private bool _startupUpdatePending, _updateSeen;
    private long _nextCatalogCheck;

    internal void ScheduleStartupMaintenance()
    {
        if (!_shownForMaintenance) Activated += (_, _) => TryShowStartupUpdate();
        _shownForMaintenance = true;
        ScheduleMaintenance();
    }

    internal void MarkUpdateSeen()
    {
        _updateSeen = true;
        _startupUpdatePending = false;
    }

    internal void QueueStartupUpdate()
    {
        if (_updateSeen) return;
        _startupUpdatePending = true;
        TryShowStartupUpdate();
    }

    private bool CanRunMaintenance => _shownForMaintenance && !_connectionLost
        && PerformanceManager.AllowMaintenance(gameFlowPhase);

    private void TryShowStartupUpdate()
    {
        // 检查期间可能已进入对局或最小化到托盘，等阶段变化或窗口恢复后再提示。
        if (!_startupUpdatePending || !CanRunMaintenance || IsDisposed || Disposing
            || !Visible || WindowState == FormWindowState.Minimized || AppUpdateChecker.AvailableRelease == null) return;
        MarkUpdateSeen();
        AppUpdateChecker.ShowPrompt(this);
    }

    private void ScheduleMaintenance()
    {
        if (!CanRunMaintenance) return;
        TryShowStartupUpdate();
        _work.Start(GameWork.Catalog, PhaseToken, async token =>
        {
            await Task.Delay((int)Math.Clamp(_nextCatalogCheck - Environment.TickCount64, 4000, 300000), token);
            _nextCatalogCheck = Environment.TickCount64 + 300000;
            await Task.Run(() => AugmentCatalog.RunUpdatesAsync(
                message => RuntimeDiagnostics.Report("增幅对照表", "自动更新", message), token), token);
        });
        if (_appChecked) return;
        _work.Start(GameWork.Updates, PhaseToken, async token =>
        {
            // Give startup phase synchronisation priority over optional update probes.
            await Task.Delay(3000, token);
            token.ThrowIfCancellationRequested();
            _penguStartupCheck ??= CheckForPenguUpdateAsync(_shell.PenguLocalLoader);
            _appChecked = true;
            await AppUpdateChecker.CheckAsync(this, _shell.UpdateReleaseService, automatic: true);
        });
    }
}
