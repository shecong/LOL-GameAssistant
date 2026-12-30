using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Infrastructure.Pengu;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Lounge;
using static LOL_GameAssistant.BaseViewForm.FeatureSwitchboard;

namespace LOL_GameAssistant.BaseViewForm;

public partial class SettingForm
{
    private bool IsApplyingAllFeatureSwitches =>
        _settingsSegments[GeneralSettingsIndex] is FeatureSwitchboard { IsApplyingAll: true };

    private void RefreshFeatureSwitchboard()
    {
        _preselectOnly.Enabled = _skipFill.Enabled = _config.AutoPick;
        _returnAndSearch.Enabled = _config.AutoReturnToLobby;
        _dynamicRefresh.Enabled = _showPopup.Enabled = _overlayEnabled.Enabled = _config.Ai.RecommendationEnabled;
        _gameKdaPremadeAnnouncementEnabled.Enabled = CanAnnounceKda;
        _gameKdaOnePlayerPerLine.Enabled = _config.GameKdaAnnouncementEnabled || _config.GameKdaHotkeyEnabled;
        _champSelectRuneButtonEnabled.Enabled = _champSelectTeamHoverEnabled.Enabled =
            _champSelectBenchEnhanced.Enabled = _champSelectCompanionFallbackEnabled.Enabled =
            _champSelectBenchDock.Enabled = _config.ChampSelectCompanionEnabled;
        _champSelectBenchPriorityHighlight.Enabled = _config.ChampSelectCompanionEnabled && _config.ChampSelectBenchEnhanced;
        if (_activeSettingsSegment == GeneralSettingsIndex &&
            _settingsSegments[GeneralSettingsIndex] is FeatureSwitchboard { IsApplyingAll: false } dashboard)
            dashboard.RefreshState();
    }

    private bool CanAnnounceKda => _config.ChampSelectKdaAnnouncementEnabled || _config.GameKdaAnnouncementEnabled
        || _config.GameKdaHotkeyEnabled || _config.GameKdaPlayerHotkeysEnabled;

    // Both legacy fields drive the same floating reminder; honor either on read for older settings.
    private void SyncRecommendationReminder(CloudAiSettings ai)
    {
        bool wasLoading = _isLoading;
        _isLoading = true;
        try { _showPopup.Checked = _overlayEnabled.Checked = ai.ShowRecommendationPopup || ai.RecommendationOverlayEnabled; }
        finally { _isLoading = wasLoading; }
    }

    private FeatureSwitchboard CreateFeatureSwitchboard()
    {
        Entry Toggle(string id, string title, string detail, AntdUI.Switch source, Func<bool>? prerequisite = null, string? hint = null) =>
            new(id, title, detail, () => source.Checked, value => source.Checked = value,
                () => !_isLoading && (prerequisite != null || source.Enabled), Prerequisite: prerequisite, DependencyHint: hint);
        Entry Check(string id, string title, string detail, AntdUI.Checkbox source, Func<bool>? prerequisite = null, string? hint = null) =>
            new(id, title, detail, () => source.Checked, value => source.Checked = value,
                () => !_isLoading && (prerequisite != null || source.Enabled), Prerequisite: prerequisite, DependencyHint: hint);
        Entry Shout(string id, string title, string detail, Func<AssistantSettings, bool> read, Action<AssistantSettings, bool> update) =>
            new(id, title, detail, () => read(_settingsStore.Load()), value =>
            {
                if (PersistValue(settings => update(settings, value))) _quickShoutForm?.SyncSwitches(_config);
            }, () => !_isLoading);
        Entry Link(string id, string title, string detail, Action open, Func<bool>? available = null) =>
            new(id, title, detail, null, null, available, open);

        GameMain? Main() => FindForm() as GameMain ?? Program.GameMain;
        LoungeClient? Lounge() => Main()?.LoungePreferences;
        Entry LoungeToggle(string id, string title, string detail, Func<LoungeSettings, bool> read,
            Func<LoungeSettings, bool, LoungeSettings> set) =>
            new(id, title, detail, () => Lounge() is { } client && read(client.Settings), value =>
                Lounge()?.UpdatePreferences(settings => set(settings, value)), () => Lounge() != null);
        void OpenSegment(int index)
        {
            _settingsSegmented.SelectIndex = index;
            ShowSettingsSegment(index);
        }
        void OpenPengu() => OpenSegment(PenguSettingsIndex);
        bool AiEnabled() => _config.Ai.RecommendationEnabled;
        bool DraftEnabled() => _config.ChampSelectCompanionEnabled;
        const string draftHint = "需开启选人助手。";

        var plugin = _penguPlugin;
        var penguVisuals = new PenguVisualSettingsService(() => plugin.PluginsDirectory);
        bool TryReadPengu(out PenguVisualSettings? settings)
        {
            settings = null;
            try
            {
                if (plugin.Inspect() is not { Installed: true, Enabled: true }) return false;
                settings = penguVisuals.Read();
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {
                return false;
            }
        }

        return new FeatureSwitchboard(
        [
            new("对局自动化",
            [
                Toggle("AutoMatch", "自动匹配", "在可匹配的队列大厅自动开始搜索对局。", swi_open),
                Toggle("AutoAccept", "自动接受", "出现匹配确认时，按已设延迟自动接受。", swi_gametrue),
                Toggle("AutoBan", "自动禁用英雄", "轮到禁用时，按禁用优先级选择英雄。", swi_jyyx),
                Toggle("AutoPick", "自动选择英雄", "根据选用优先级在选人阶段处理英雄选择。", swi_xyx),
                Toggle("AutoPickPreselectOnly", "仅预选，不锁定", "自动选人开启时只预选，最终锁定由你操作。", _preselectOnly,
                    () => _config.AutoPick, "需开启自动选择英雄；关闭主开关会保留此偏好。"),
                Toggle("SkipAutoPickOnFill", "补位时跳过", "分配到补位时，不执行自动选人。", _skipFill,
                    () => _config.AutoPick, "需开启自动选择英雄；关闭主开关会保留此偏好。"),
                Check("AutoSwapAramBench", "自动交换备战席英雄", "大乱斗选人阶段按已设优先级交换备战席英雄。", _autoSwapAramBench),
                Toggle("AutoRefresh", "自动刷新对局", AutoRefreshTip, swi_auto_refresh),
                Toggle("NotifyOnGameEnd", "对局结束提醒", "检测到本局结束时发送提醒。", swi_notify_end),
                Toggle("AutoHonor", "自动点赞", "赛后按已设策略为队友点赞。", _autoHonor),
                Toggle("AutoReturnToLobby", "自动返回大厅", "赛后自动离开结算页并返回队列大厅。", _autoReturn),
                Toggle("AutoReturnStartMatchmaking", "返回后继续匹配", "自动返回大厅后尝试再次开始匹配。", _returnAndSearch,
                    () => _config.AutoReturnToLobby, "需开启自动返回大厅；关闭主开关会保留此偏好。")
            ]),
            new("助手端与数据",
            [
                Link("CompanionConnection", "手机伴侣", "绑定手机查看匿名记分板，分别授权对局与换肤操作。",
                    () => Main()?.ShowCompanion(), () => Main() != null),
                Check("AutoLaunchGameClient", "随助手启动 LOL", "启动助手时，尝试启动配置的 LOL 客户端。", _autoLaunchClient),
                Check("TclsAutoLoginEnabled", "TCLS 自动登录", "使用所选账号自动登录并选择大区。不配置账号也能启动 LOL，可在启动器里手动登录。", _tclsAutoLogin),
                Toggle("LaunchOnStartup", "开机自启", "登录 Windows 时自动启动助手。", swi_startup),
                new("RuntimeDiagnosticsEnabled", "运行诊断", "开启时才记录运行状态和诊断日志。", () => _settingsStore.Load().RuntimeDiagnosticsEnabled, value =>
                {
                    _settingsStore.Update(s => s.RuntimeDiagnosticsEnabled = value);
                    RuntimeDiagnostics.SetEnabled(value);
                    if (value) RuntimeDiagnostics.ReportStartup();
                }, () => !_isLoading),
                new("TrafficMonitoringEnabled", "流量监控", "统计各模块的流量；关闭统计不会改变联网权限。", () => _settingsStore.Load().TrafficMonitoringEnabled, value =>
                {
                    _settingsStore.Update(s => s.TrafficMonitoringEnabled = value);
                    NetworkTrafficService.Shared.SetMonitoringEnabled(value);
                }, () => !_isLoading)
            ]),
            new("外观与窗口",
            [
                new("HighPerformanceEnabled", "高性能模式", PerformanceTip,
                    () => _config.HighPerformanceEnabled, high => _performanceMode.SelectIndex = high ? 1 : 0, () => !_isLoading),
                Toggle("AntdUiAnimationsEnabled", "界面动画", AnimationTip, _antdUiAnimations),
                Toggle("MinimizeToTray", "最小化到托盘", "最小化或关闭助手窗口时隐藏到系统托盘，而不是退出程序。", swi_tray),
                Check("HoldToTopOnlyWhenLeagueFocused", "仅在 LOL 前台时响应", "限制临时置顶快捷键，只在 LOL 位于前台时响应。", _onlyLeagueFocused),
                Check("BattleOverlayEnabled", "局内对局信息面板", "允许用快捷键查看双方对局信息。", _battleOverlayEnabled),
                new("WallpaperEnabled", "助手背景图", "显示已选的助手背景；可在外观与窗口中选图或调整强度。",
                    () => _wallpaperEnabled.Checked, value => SaveWallpaperSettings(s => s.WallpaperEnabled = value),
                    () => !_isLoading && _wallpaperEnabled.Enabled)
            ]),
            new("喊话",
            [
                Check("ChampSelectKdaAnnouncementEnabled", "选人 KDA 播报", "选人阶段，在近期战绩齐全后向选人聊天发送 KDA 评估。", _champSelectKdaAnnouncementEnabled),
                Check("GameKdaAnnouncementEnabled", "局内自动 KDA 播报", "对局中双方近期战绩齐全后自动发送一次 KDA 评估。", _gameKdaAnnouncementEnabled),
                Shout("QuickShoutHotkeysEnabled", "词库快捷键", "启用内置词库、自定义词库和批量喊话的快捷键。", s => s.QuickShoutHotkeysEnabled, (s, v) => s.QuickShoutHotkeysEnabled = v),
                Shout("GameKdaHotkeyEnabled", "手动发送对局 KDA", "在游戏前台用已设快捷键发送双方 KDA；独立于自动播报。", s => s.GameKdaHotkeyEnabled, (s, v) => s.GameKdaHotkeyEnabled = v),
                Shout("GameKdaPlayerHotkeysEnabled", "小键盘逐人 KDA 测评", "用小键盘 1–9 和 0 选择一名玩家并发送测评。", s => s.GameKdaPlayerHotkeysEnabled, (s, v) => s.GameKdaPlayerHotkeysEnabled = v),
                Check("GameKdaPremadeAnnouncementEnabled", "发送前提示双方开黑", "发送 KDA 前，先播报检测到的开黑信息。", _gameKdaPremadeAnnouncementEnabled,
                    () => CanAnnounceKda, "需开启任一 KDA 播报或发送快捷键。"),
                Shout("QuickShoutPerCharacter", "逐字发送", "以逐字方式输入局内喊话。", s => s.QuickShoutPerCharacter, (s, v) => s.QuickShoutPerCharacter = v),
                Shout("QuickShoutSendToAll", "游戏内发给所有人", "给局内喊话加上 /all 前缀；仍受游戏聊天规则限制。", s => s.QuickShoutSendToAll, (s, v) => s.QuickShoutSendToAll = v),
                Shout("QuickShoutUseClipboard", "游戏内使用粘贴输入", "通过剪贴板输入局内喊话，而不是逐键输入。", s => s.QuickShoutUseClipboard, (s, v) => s.QuickShoutUseClipboard = v)
            ]),
            new("AI 与推荐",
            [
                new("CompositeRatingEnabled", "综合评分", "开启后综合评估近期对局表现，关闭后使用传统 KDA 评分。",
                    () => !_config.UseTraditionalKdaRating, composite => _ratingMode.SelectIndex = composite ? 0 : 1, () => !_isLoading),
                Check("RecommendationEnabled", "AI 时间线建议", "允许本机状态提醒与已配置的云端战术分析。", _recommendationEnabled),
                Check("DynamicRefreshEnabled", "游戏中自动刷新建议", "在对局中按设定的间隔和预算刷新建议。", _dynamicRefresh,
                    AiEnabled, "需开启 AI 时间线建议；关闭主开关会保留此偏好。"),
                Check("ShowRecommendationPopup", "建议刷新后弹出提醒", "与“游戏内建议浮窗”控制同一个提醒。", _showPopup,
                    AiEnabled, "需开启 AI 时间线建议；关闭主开关会保留此偏好。"),
                Check("RecommendationOverlayEnabled", "游戏内建议浮窗", "将符合条件的重要建议显示在游戏画面上。", _overlayEnabled,
                    AiEnabled, "需开启 AI 时间线建议；关闭主开关会保留此偏好。"),
                Check("OpggBuildAssistantEnabled", "OP.GG 出装与符文推荐", "选择英雄后提供 OP.GG 出装与符文方案。", _opggBuildAssistantEnabled),
                Check("AutoApplyRuneBuild", "自动替换符文和装备", "预选或选定英雄后自动应用方案，可独立于 OP.GG 手动推荐开启。", _autoApplyRuneBuild),
                Check("MayhemOverlayEnabled", "海克斯大乱斗增幅侧边栏", "在海克斯大乱斗中显示局内增幅信息。", _mayhemOverlayEnabled),
                Check("MayhemAutoScanEnabled", "自动识别增幅", "仅在游戏前台且海克斯侧边栏展开时扫描。", _mayhemAutoScan),
                Check("EnemyJungleRouteEnabled", "敌方打野路线分析", "启用已设快捷键，按需分析敌方打野路线。", _enemyJungleRouteEnabled),
                Link("RunePresetAutoApply", "符文方案自动使用", "此开关按个人符文方案保存，请先选择要自动使用的方案。", () =>
                {
                    using var manager = new RunePresetManagerForm(_settingsStore, AppCompositionRoot.OpggBuildApplyService,
                        AppCompositionRoot.AiCoachingService);
                    manager.ShowDialog(FindForm());
                })
            ]),
            new("选人助手",
            [
                Check("ChampSelectCompanionEnabled", "启用选人助手", DraftAssistantTip, _champSelectCompanionEnabled),
                Check("ChampSelectRuneButtonEnabled", "推荐符文按钮", DraftRunesTip, _champSelectRuneButtonEnabled, DraftEnabled, draftHint),
                Check("ChampSelectTeamHoverEnabled", "悬停我方头像 1 秒显示战绩", DraftTeamTip, _champSelectTeamHoverEnabled, DraftEnabled, draftHint),
                Check("ChampSelectBenchEnhanced", "大乱斗备战席增强", DraftBenchTip, _champSelectBenchEnhanced, DraftEnabled, draftHint),
                Check("ChampSelectBenchPriorityHighlight", "高亮优先英雄", DraftPriorityTip, _champSelectBenchPriorityHighlight,
                    () => DraftEnabled() && _config.ChampSelectBenchEnhanced, "需开启选人助手和大乱斗备战席增强。"),
                Check("ChampSelectCompanionFallbackEnabled", "兼容伴随窗", DraftFallbackTip, _champSelectCompanionFallbackEnabled, DraftEnabled, draftHint)
            ]),
            new("lol休息室",
            [
                LoungeToggle("DoNotDisturb", "免打扰", "静音休息室的通知，不停止接收消息。", s => s.DoNotDisturb, (s, v) => s with { DoNotDisturb = v }),
                LoungeToggle("QuietInGame", "游戏中静音", "对局期间不弹出休息室提醒。", s => s.QuietInGame, (s, v) => s with { QuietInGame = v }),
                LoungeToggle("AnnouncePentakills", "播报五杀", "允许向已连接的休息室播报五杀事件。", s => s.AnnouncePentakills, (s, v) => s with { AnnouncePentakills = v }),
                LoungeToggle("AnnounceLegendary", "播报超神", "允许向已连接的休息室播报超神事件。", s => s.AnnounceLegendary, (s, v) => s with { AnnounceLegendary = v }),
                LoungeToggle("AnnouncePromotions", "播报晋级", "允许向已连接的休息室播报晋级事件。", s => s.AnnouncePromotions, (s, v) => s with { AnnouncePromotions = v }),
                Link("LoungeConnection", "公开游戏状态与战绩 / 显示战绩播报", "分享和播报显示选项随休息室连接配置一起保存。", () => Main()?.ShowLoungePage(), () => Main() != null)
            ]),
            new("客户端工具",
            [
                new("PenguVisualsEnabled", "Pengu 视觉功能", "开关已启用插件的视觉效果；安装或激活加载器仍需在原页完成。",
                    () => TryReadPengu(out var current) && current!.Enabled,
                    enabled =>
                    {
                        if (!TryReadPengu(out var current))
                            throw new InvalidOperationException(UiLanguage.T("Pengu 插件不可用，请先在客户端视觉插件页配置。"));
                        penguVisuals.Save(current! with { Enabled = enabled });
                    }, () => !_isLoading && TryReadPengu(out _)),
                Link("Pengu", "客户端视觉插件（Pengu）", "管理英雄评级、玩家数据、英雄克制、导航与壁纸。可在下载中心从 Gitee 安装或更新。", OpenPengu),
                Link("PenguClientOptions", "客户端启动选项", "优化、低配、静默及客户端 API 等选项由插件页保存，重启客户端后生效。", OpenPengu)
            ]),
            new("高级功能",
            [
                new("SkinEnabled", "换肤总开关", "关闭当前换肤模式；开启时恢复本次使用的模式，未选择时默认游戏内换肤。不会同时开启两个模式。",
                    () => Main()?.ManagedSkinEnabled == true, null,
                    () => !_isLoading && Main() != null,
                    WriteAsync: enabled => Main()?.SetManagedSkinEnabledAsync(enabled, _lifetime.Token) ?? Task.CompletedTask),
                Link("SkinCore", "游戏换肤与皮肤切换快捷键", "在原页面管理换肤内核、快捷键冲突与皮肤热度排序。", () => Main()?.ShowSkinManagementPage(0), () => Main() != null),
                Link("ForeignSkin", "外服换肤", "面向 Riot 直营（外服）客户端，使用内核中继注入；在原页选择安装目录并启停。", () => Main()?.ShowSkinManagementPage(5), () => Main() != null),
                Link("FileSkin", "游戏外换肤", "需要已安装的文件资源和对应引擎；在原页管理启停。", () => Main()?.ShowSkinManagementPage(4), () => Main() != null),
                Link("RankBorder", "段位边框自动应用", "先选择有效段位边框，再在原页启用自动应用。", () => Main()?.ShowSkinManagementPage(3), () => Main() != null),
                Link("UnlimitedZoomPage", "无限视距设置", "在原页切换和查看当前游戏的视距状态。", () => Main()?.ShowSkinManagementPage(2), () => Main() != null),
                new("UnlimitedZoomEnabled", "无限视距", "写入相机缩放上限和实际镜头距离；进入对局后生效。",
                    () => _settingsStore.Load().UnlimitedZoomEnabled,
                    null,
                    () => !_isLoading && Main() != null,
                    null,
                    enabled => Main()?.SetCameraEnabledAsync(enabled) ?? Task.CompletedTask),
                new("UnlimitedZoomCodeFallbackEnabled", "视距代码兜底", "相机数据写入不可用时，用 AOB 签名翻转视距分支；关闭即恢复原字节。",
                    () => _settingsStore.Load().UnlimitedZoomCodeFallbackEnabled,
                    null,
                    () => !_isLoading && Main() != null,
                    null,
                    enabled => Main()?.SetRangeFeatureAsync("vision-fallback", enabled) ?? Task.CompletedTask),
                new("TowerRangeEnabled", "防御塔攻击范围", "显示防御塔攻击范围；关闭即恢复原字节。",
                    () => _settingsStore.Load().TowerRangeEnabled,
                    null,
                    () => !_isLoading && Main() != null,
                    null,
                    enabled => Main()?.SetRangeFeatureAsync("tower-range", enabled) ?? Task.CompletedTask),
                new("HeroAttackRangeEnabled", "英雄攻击范围", "调用游戏原生攻击范围显示；关闭后恢复原字节。",
                    () => _settingsStore.Load().HeroAttackRangeEnabled,
                    null,
                    () => !_isLoading && Main() != null,
                    null,
                    enabled => Main()?.SetRangeFeatureAsync("attack-range", enabled) ?? Task.CompletedTask)
            ]),
            new("模块联网权限", NetworkTrafficService.Modules.Select(module =>
                new Entry("Network_" + module.Module, module.Name, module.Description,
                    () => NetworkTrafficService.Shared.IsEnabled(module.Module),
                    module.AlwaysEnabled ? null : enabled => NetworkTrafficService.Shared.SetEnabled(module.Module, enabled),
                    () => !_isLoading)).ToArray())
        ], () => !_isLoading);
    }
}
