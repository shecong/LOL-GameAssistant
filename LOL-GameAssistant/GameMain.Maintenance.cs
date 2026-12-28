using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.GameData;

namespace LOL_GameAssistant;

public partial class GameMain
{
    private bool _shownForMaintenance, _appChecked, _penguCheckCompleted;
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
        ScheduleResourceMaintenance();
        if (!CanRunMaintenance) return;
        TryShowStartupUpdate();
        if (_appChecked) return;
        _work.Start(GameWork.Updates, PhaseToken, async token =>
        {
            // 助手版本提醒独立于可选资源，不因切换性能模式被取消或重复触发。
            await Task.Delay(3000, token);
            token.ThrowIfCancellationRequested();
            _appChecked = await AppUpdateChecker.CheckAsync(this, _shell.UpdateReleaseService,
                automatic: true, cancellationToken: token);
        });
    }

    private void ScheduleResourceMaintenance()
    {
        if (!HighPerformanceEnabled || !CanRunMaintenance)
        {
            _work.Stop(GameWork.Catalog);
            _work.Stop(GameWork.VisualUpdates);
            return;
        }
        _work.Start(GameWork.Catalog, PhaseToken, async token =>
        {
            await Task.Delay((int)Math.Clamp(_nextCatalogCheck - Environment.TickCount64, 4000, 300000), token);
            _nextCatalogCheck = Environment.TickCount64 + 300000;
            await Task.Run(() => AugmentCatalog.RunUpdatesAsync(
                message => RuntimeDiagnostics.Report("增幅对照表", "自动更新", message), token), token);
        });
        if (_penguCheckCompleted) return;
        _work.Start(GameWork.VisualUpdates, PhaseToken, async token =>
        {
            await Task.Delay(3000, token);
            token.ThrowIfCancellationRequested();
            var check = _penguStartupCheck = CheckForPenguUpdateAsync(_shell.PenguLocalLoader, token);
            var result = await check;
            if (!ReferenceEquals(_penguStartupCheck, check)) return;
            if (!token.IsCancellationRequested) _penguCheckCompleted = true;
            if (result == null || token.IsCancellationRequested) _penguStartupCheck = null;
        });
    }
}
