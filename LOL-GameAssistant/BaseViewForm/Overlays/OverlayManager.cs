using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Pengu;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Owns draft and in-game display controllers. Initialisation is deferred until needed.</summary>
internal sealed class OverlayManager : IDisposable
{
    private BattleOverlayController? _battle;
    private MayhemOverlayController? _mayhem;
    private ChampSelectCompanionForm? _draft;
    private CancellationTokenSource? _draftLifetime;
    private PenguDraftConfiguration? _draftOptions;
    private bool _allowFallback;
    private bool _disposed;
    private (bool Battle, bool Mayhem, bool Auto, bool Draft, bool HighPerformance) _active;

    public void Apply(GameFlowPhase phase, AssistantSettings settings)
    {
        if (_disposed) return;
        bool game = phase == GameFlowPhase.InProgress;
        var next = (Battle: game && settings.BattleOverlayEnabled, Mayhem: game && settings.MayhemOverlayEnabled,
            Auto: settings.MayhemAutoScanEnabled, Draft: phase == GameFlowPhase.ChampSelect && settings.ChampSelectCompanionEnabled &&
                (settings.ChampSelectRuneButtonEnabled || settings.ChampSelectTeamHoverEnabled ||
                 settings.ChampSelectBenchEnhanced || settings.ChampSelectCompanionFallbackEnabled ||
                 BenchDock.IsDetached(settings.ChampSelectBenchDock)),
            HighPerformance: settings.HighPerformanceEnabled);
        if (next.Draft) ConfigureDraft(settings);
        // 显示样式独立于开关。在按住快捷键时调整也不重载玩家资料。
        if (next.Battle) (_battle ??= new()).ConfigureLayout(settings.BattleOverlayLayout);
        if (next == _active) return;
        if (!next.Battle && _active.Battle) _battle?.StopTracking();
        if (!next.Mayhem && _active.Mayhem) _mayhem?.StopTracking();
        if (!next.Draft && _active.Draft)
        {
            StopDraftBridge();
            _draft?.StopTracking();
        }
        // 运行时切换只调整当前控制器，保留已取到的阵容、悬浮窗状态和用户选择。
        if (next.Battle)
        {
            _battle!.ConfigurePerformance(next.HighPerformance);
            if (!_active.Battle) _battle.StartTracking();
        }
        if (next.Mayhem)
        {
            (_mayhem ??= new()).HighPerformance = next.HighPerformance;
            _mayhem.StartTracking(next.Auto);
        }
        _active = next;
    }

    private void ConfigureDraft(AssistantSettings settings)
    {
        var window = _draft ??= new();
        window.HighPerformance = settings.HighPerformanceEnabled;
        window.SetBenchDock(settings.ChampSelectBenchDock, settings.ChampSelectBenchDockOffset);
        window.SetTeamHoverEnabled(settings.ChampSelectTeamHoverEnabled);
        int[] priority = settings.ChampSelectBenchEnhanced && settings.ChampSelectBenchPriorityHighlight
            ? settings.AramBenchPriorityChampions.Select(AppCompositionRoot.ChampionCatalog.FindIdByDisplayName)
                .OfType<int>().Where(id => id > 0).Distinct().ToArray() : [];
        if (_draftOptions is { } current && current.RuneButton == settings.ChampSelectRuneButtonEnabled &&
            current.TeamHover == settings.ChampSelectTeamHoverEnabled && current.Bench == settings.ChampSelectBenchEnhanced &&
            current.Priority.SequenceEqual(priority) && _allowFallback == settings.ChampSelectCompanionFallbackEnabled) return;

        StopDraftBridge();
        var config = _draftOptions = new PenguDraftConfiguration(Guid.NewGuid().ToString("N"), 0,
            settings.ChampSelectRuneButtonEnabled, settings.ChampSelectTeamHoverEnabled,
            settings.ChampSelectBenchEnhanced, priority);
        _allowFallback = settings.ChampSelectCompanionFallbackEnabled;
        _draftLifetime = new CancellationTokenSource();
        var token = _draftLifetime.Token;
        // 先预加载资料，等待插件确认实际挂载，避免正常进入选人时常驻窗一闪而过。
        if (!_active.Draft) window.StartTracking(hoverOnly: true);
        else
        {
            window.SetHoverMode(true);
            window.SetHoveredCell(null);
        }
        // 仅开启独立换人条时，选人快照已经足够，无需启动插件桥接。
        if (!config.RuneButton && !config.TeamHover && !config.Bench && !_allowFallback) return;
        long hoverSeq = 0, buildSeq = 0;
        bool fallback = false;
        IProgress<PenguDraftBridge.Status> progress = new Progress<PenguDraftBridge.Status>(state =>
        {
            if (token.IsCancellationRequested || _disposed || window.IsDisposed) return;
            bool useFallback = _allowFallback && state.Fallback;
            if (fallback != useFallback)
            {
                fallback = useFallback;
                window.SetHoverMode(!fallback);
                RuntimeDiagnostics.Report("选人辅助", fallback ? "兼容伴随窗" : "客户端内嵌",
                    fallback ? "Pengu 未确认选人入口，已恢复原窗口" : "Pengu 选人入口已恢复");
            }
            if (state.Fallback && !useFallback && state.HoverSeq == 0) window.SetHoveredCell(null);
            if (!fallback && state.HoverSeq > hoverSeq && state.HoverCellId is null or >= -1 and <= 255)
            {
                hoverSeq = state.HoverSeq;
                window.SetHoveredCell(state.HoverCellId);
            }
            if (state.BuildSeq > buildSeq)
            {
                buildSeq = state.BuildSeq;
                if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - state.BuildAt is >= -500 and <= 2500)
                    _ = window.ChooseBuildAsync();
            }
        });
        var bridge = new PenguDraftBridge(() => AppCompositionRoot.PenguPlugin.PluginsDirectory, config);
        _ = Task.Run(async () =>
        {
            try { await bridge.WatchAsync(progress, token); }
            catch (Exception ex)
            {
                RuntimeDiagnostics.WriteException(ex);
                progress.Report(new(true, null, 0, 0, 0));
            }
        });
    }

    private void StopDraftBridge()
    {
        _draftLifetime?.Cancel();
        _draftLifetime?.Dispose();
        _draftLifetime = null;
        _draftOptions = null;
    }

    public void Observe(ChampionSelectionSnapshot selection) { if (_active.Draft) _draft?.ObserveChampionSelection(selection); }
    internal void RefreshPerformanceRatings()
    {
        if (_active.Battle) _battle?.RefreshPerformanceRatings();
        if (_active.Draft) _draft?.RefreshPerformanceRatings();
    }
    public void ShowBattle(Rectangle bounds, string hotkey)
    {
        if (_disposed || !_active.Battle || _battle == null) return;
        _battle.ShowForGame(bounds, WindowHoldController.TryParseGameHotkey(hotkey, out var key) &&
            key == Keys.Oem3 ? "·" : hotkey);
    }
    public void HideBattle() => _battle?.Hide();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopDraftBridge();
        foreach (IDisposable? component in new IDisposable?[] { _draft, _battle, _mayhem })
            try { component?.Dispose(); } catch (Exception e) { RuntimeDiagnostics.WriteException(e); }
    }
}
