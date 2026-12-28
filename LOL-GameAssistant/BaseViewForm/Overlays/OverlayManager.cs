using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Owns draft and in-game display controllers. Initialisation is deferred until needed.</summary>
internal sealed class OverlayManager : IDisposable
{
    private BattleOverlayController? _battle;
    private MayhemOverlayController? _mayhem;
    private ChampSelectCompanionForm? _draft;
    private bool _disposed;
    private (bool Battle, bool Mayhem, bool Auto, bool Draft, bool HighPerformance) _active;

    public void Apply(GameFlowPhase phase, AssistantSettings settings)
    {
        if (_disposed) return;
        bool game = phase == GameFlowPhase.InProgress;
        var next = (Battle: game && settings.BattleOverlayEnabled, Mayhem: game && settings.MayhemOverlayEnabled,
            Auto: settings.MayhemAutoScanEnabled, Draft: phase == GameFlowPhase.ChampSelect && settings.ChampSelectCompanionEnabled,
            HighPerformance: settings.HighPerformanceEnabled);
        if (next == _active) return;
        if (!next.Battle && _active.Battle) _battle?.StopTracking();
        if (!next.Mayhem && _active.Mayhem) _mayhem?.StopTracking();
        if (!next.Draft && _active.Draft) _draft?.StopTracking();
        // 运行时切换只调整当前控制器，保留已取到的阵容、悬浮窗状态和用户选择。
        if (next.Draft)
        {
            (_draft ??= new()).HighPerformance = next.HighPerformance;
            if (!_active.Draft) _draft.StartTracking();
        }
        if (next.Battle)
        {
            (_battle ??= new()).ConfigurePerformance(next.HighPerformance);
            if (!_active.Battle) _battle.StartTracking();
        }
        if (next.Mayhem)
        {
            (_mayhem ??= new()).HighPerformance = next.HighPerformance;
            _mayhem.StartTracking(next.Auto);
        }
        _active = next;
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
        foreach (IDisposable? component in new IDisposable?[] { _draft, _battle, _mayhem })
            try { component?.Dispose(); } catch (Exception e) { RuntimeDiagnostics.WriteException(e); }
    }
}
