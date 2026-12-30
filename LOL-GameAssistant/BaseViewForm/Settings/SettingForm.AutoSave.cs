using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class SettingForm
{
    private void BindModeAutoSave(AntdUI.Segmented control, Func<AssistantSettings, bool> read,
        Action<AssistantSettings, bool> update, Action refreshText)
    {
        control.SelectIndexChanged += (_, _) =>
        {
            if (_isLoading || control.SelectIndex is not (0 or 1)) return;
            bool value = control.SelectIndex == 1;
            if (read(_config) == value) return;
            try { PersistValue(settings => update(settings, value)); }
            finally
            {
                // 批量保存出错会抛出异常，原页和通用管理都应显示实际保存的选项。
                int saved = read(_config) ? 1 : 0;
                if (control.SelectIndex != saved) control.SelectIndex = saved;
                refreshText();
            }
        };
    }

    private void BindBooleanAutoSave()
    {
        void Switch(AntdUI.Switch control, Action<AssistantSettings, bool> update) =>
            control.CheckedChanged += (_, _) => PersistBoolean(control, () => control.Checked, value => control.Checked = value, update);
        void Check(AntdUI.Checkbox control, Action<AssistantSettings, bool> update) =>
            control.CheckedChanged += (_, _) => PersistBoolean(control, () => control.Checked, value => control.Checked = value, update);

        Switch(swi_open, (s, v) => s.AutoMatch = v);
        Switch(swi_gametrue, (s, v) => s.AutoAccept = v);
        Switch(swi_jyyx, (s, v) => s.AutoBan = v);
        Switch(swi_xyx, (s, v) => s.AutoPick = v);
        Switch(swi_tray, (s, v) => s.MinimizeToTray = v);
        Switch(_antdUiAnimations, (s, v) => s.AntdUiAnimationsEnabled = v);
        Switch(swi_auto_refresh, (s, v) => s.AutoRefresh = v);
        Switch(swi_notify_end, (s, v) => s.NotifyOnGameEnd = v);
        Switch(swi_startup, (s, v) => s.LaunchOnStartup = v);
        Switch(_preselectOnly, (s, v) => s.AutoPickPreselectOnly = v);
        Switch(_skipFill, (s, v) => s.SkipAutoPickOnFill = v);
        Switch(_autoHonor, (s, v) => s.AutoHonor = v);
        _honorStrategy.SelectedIndexChanged += (_, _) => PersistValue(s => s.HonorStrategy = _honorStrategy.SelectedIndex switch { 1 => "friends", 2 => "manual", _ => "random" });
        Switch(_autoReturn, (s, v) => s.AutoReturnToLobby = v);
        Switch(_returnAndSearch, (s, v) => s.AutoReturnStartMatchmaking = v);
        Check(_autoSwapAramBench, (s, v) => s.AutoSwapAramBench = v);
        Check(_autoLaunchClient, (s, v) => s.AutoLaunchGameClient = v);
        Check(_tclsAutoLogin, (s, v) => { if (!v) LOL_GameAssistant.Bootstrap.AppCompositionRoot.TclsLoginLauncher.Cancel(); s.TclsAutoLoginEnabled = v; s.TclsSelectedAccountId = (_tclsAccounts.SelectedValue as LOL_GameAssistant.Domain.LeagueClient.TclsAccount)?.Id ?? ""; });
        Check(_onlyLeagueFocused, (s, v) => s.HoldToTopOnlyWhenLeagueFocused = v);
        Check(_battleOverlayEnabled, (s, v) => s.BattleOverlayEnabled = v);
        Check(_recommendationEnabled, (s, v) => s.Ai.RecommendationEnabled = v);
        Check(_opggBuildAssistantEnabled, (s, v) => s.OpggBuildAssistantEnabled = v);
        Check(_autoApplyRuneBuild, (s, v) => s.AutoApplyRuneBuild = v);
        Check(_mayhemAutoScan, (s, v) => s.MayhemAutoScanEnabled = v);
        Check(_mayhemOverlayEnabled, (s, v) => s.MayhemOverlayEnabled = v);
        Check(_champSelectCompanionEnabled, (s, v) => s.ChampSelectCompanionEnabled = v);
        Check(_champSelectRuneButtonEnabled, (s, v) => s.ChampSelectRuneButtonEnabled = v);
        Check(_champSelectTeamHoverEnabled, (s, v) => s.ChampSelectTeamHoverEnabled = v);
        Check(_champSelectBenchEnhanced, (s, v) => s.ChampSelectBenchEnhanced = v);
        Check(_champSelectBenchPriorityHighlight, (s, v) => s.ChampSelectBenchPriorityHighlight = v);
        Check(_champSelectCompanionFallbackEnabled, (s, v) => s.ChampSelectCompanionFallbackEnabled = v);
        Check(_enemyJungleRouteEnabled, (s, v) => s.EnemyJungleRouteEnabled = v);
        Check(_champSelectKdaAnnouncementEnabled, (s, v) => s.ChampSelectKdaAnnouncementEnabled = v);
        Check(_gameKdaAnnouncementEnabled, (s, v) => s.GameKdaAnnouncementEnabled = v);
        Check(_gameKdaOnePlayerPerLine, (s, v) => s.GameKdaOnePlayerPerLine = v);
        Check(_gameKdaPremadeAnnouncementEnabled, (s, v) => s.GameKdaPremadeAnnouncementEnabled = v);
        _ratingMinimumGames.ValueChanged += (_, _) => PersistValue(s => s.RecentPerformanceMinimumGames = (int)_ratingMinimumGames.Value);
        Check(_dynamicRefresh, (s, v) => s.Ai.DynamicRefreshEnabled = v);
        Check(_showPopup, SaveRecommendationReminder);
        Check(_overlayEnabled, SaveRecommendationReminder);
        _clientPath.Leave += (_, _) => PersistValue(s => s.GameClientPath = _gameClientLauncher.NormalizeConfiguredDirectory(_clientPath.Text));
        _champSelectKdaAnnouncementTemplate.Leave += (_, _) => PersistValue(s => s.ChampSelectKdaAnnouncementTemplate = _champSelectKdaAnnouncementTemplate.Text);
        _opacity.ValueChanged += (_, _) => PersistValue(s => s.WindowOpacityPercent = (int)_opacity.Value);
        _themeMode.SelectedIndexChanged += (_, _) => PersistValue(s => s.ThemeMode = _themeMode.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" });
        _languageMode.SelectedIndexChanged += (_, _) => SwitchLanguage();
        _dynamicSeconds.ValueChanged += (_, _) => PersistValue(s => s.Ai.DynamicRefreshSeconds = (int)_dynamicSeconds.Value);
        _aiMinimumSeconds.ValueChanged += (_, _) => PersistValue(s => s.Ai.MinimumRequestSeconds = (int)_aiMinimumSeconds.Value);
        _aiBudget.ValueChanged += (_, _) => PersistValue(s => s.Ai.MatchRequestBudget = (int)_aiBudget.Value);
        _overlayDuration.ValueChanged += (_, _) => PersistValue(s => s.Ai.RecommendationOverlayDurationSeconds = (int)_overlayDuration.Value);
        _overlayOffsetX.ValueChanged += (_, _) => PersistValue(s => s.Ai.RecommendationOverlayOffsetX = (int)_overlayOffsetX.Value);
        _overlayOffsetY.ValueChanged += (_, _) => PersistValue(s => s.Ai.RecommendationOverlayOffsetY = (int)_overlayOffsetY.Value);
        _overlayPosition.SelectedIndexChanged += (_, _) => PersistValue(s => s.Ai.RecommendationOverlayPosition = IndexToOverlayPosition(_overlayPosition.SelectedIndex));
        _champSelectBenchDock.SelectedIndexChanged += (_, _) => SaveBenchDockSelection();
        _battleOverlayLayout.SelectIndexChanged += (_, _) =>
        {
            int index = _battleOverlayLayout.SelectIndex;
            if (_isLoading || index < 0 || index >= BattleLayoutCaptions.Length) return;
            var layout = (BattleOverlayLayout)index;
            if (_config.BattleOverlayLayout == layout) return;
            if (!PersistValue(s => s.BattleOverlayLayout = layout, validateHotkeys: false))
                _battleOverlayLayout.SelectIndex = (int)_config.BattleOverlayLayout;
        };
    }

    private static void SaveRecommendationReminder(AssistantSettings settings, bool enabled) =>
        settings.Ai.ShowRecommendationPopup = settings.Ai.RecommendationOverlayEnabled = enabled;

    private bool PersistValue(Action<AssistantSettings> update) => PersistValue(update, validateHotkeys: true);

    private bool PersistValue(Action<AssistantSettings> update, bool validateHotkeys)
    {
        if (_isLoading || IsDisposed) return false;
        try
        {
            var latest = _settingsStore.Update(settings =>
            {
                update(settings);
                if (validateHotkeys && (WindowHoldController.HasGameHotkeyConflict(settings) ||
                    WindowHoldController.HasBattleOverlayHotkeyConflict(settings)))
                    throw new InvalidOperationException("快捷键冲突，请更换按键。");
            });
            _config = latest;
            RefreshFeatureSwitchboard();
            ApplySideEffects(latest, applyStartup: false);
            Program.GameMain?.ConfigureQuickShoutHotkeys(latest);
            label_cache_status.Text = "设置已自动保存到本机";
            return true;
        }
        catch (Exception ex)
        {
            RuntimeDiagnostics.WriteException(ex);
            label_cache_status.Text = $"保存失败：{ex.Message}";
            if (IsApplyingAllFeatureSwitches) throw;
            if ((FindForm() ?? Program.GameMain) is { } owner) UiMessage.error(owner, label_cache_status.Text);
            return false;
        }
    }

    private void PersistBoolean(Control control, Func<bool> read, Action<bool> restore,
        Action<AssistantSettings, bool> update)
    {
        if (_isLoading || IsDisposed) return;
        bool value = read();
        bool saved = false;
        try
        {
            // 只更新当前开关；未提交的连接配置、词库或其他页面的新设置不能被覆盖。
            var latest = _settingsStore.Update(settings =>
            {
                update(settings, value);
                if (control == _enemyJungleRouteEnabled && WindowHoldController.HasGameHotkeyConflict(settings))
                    throw new InvalidOperationException("路线分析快捷键冲突，请先更换快捷键。");
                if (control == _battleOverlayEnabled && WindowHoldController.HasBattleOverlayHotkeyConflict(settings))
                    throw new InvalidOperationException("对局面板快捷键与喊话或 KDA 快捷键冲突，请先更换快捷键。");
            });
            saved = true;
            _config = latest;
            if (control == _showPopup || control == _overlayEnabled)
                SyncRecommendationReminder(latest.Ai);
            RefreshFeatureSwitchboard();
            ApplySideEffects(latest, applyStartup: control == swi_startup);
            label_cache_status.Text = "开关已自动保存到本机";
        }
        catch (Exception ex)
        {
            RuntimeDiagnostics.WriteException(ex);
            if (!saved)
            {
                _isLoading = true;
                try { restore(!value); }
                finally { _isLoading = false; }
            }
            label_cache_status.Text = saved ? $"设置已保存，应用失败：{ex.Message}" : $"保存失败：{ex.Message}";
            if (IsApplyingAllFeatureSwitches) throw;
            if ((FindForm() ?? Program.GameMain) is { } owner) UiMessage.error(owner, label_cache_status.Text);
        }
    }
}
