using LOL_GameAssistant.Domain.Builds;
using LOL_GameAssistant.Domain.MatchAnalysis;

namespace LOL_GameAssistant.Domain.Settings;

/// <summary>
/// 助手运行设置的领域模型。
/// JSON 字段名和本地加密细节不属于此模型，由基础设施负责兼容和映射。
/// </summary>
public sealed class AssistantSettings
{
    /// <summary>界面配色：跟随系统、浅色或深色。</summary>
    public string ThemeMode { get; set; } = "System";
    public bool AntdUiAnimationsEnabled { get; set; } = true;
    public bool HighPerformanceEnabled { get; set; } = true;
    public bool WallpaperEnabled { get; set; }
    public string WallpaperId { get; set; } = "";
    public string WallpaperName { get; set; } = "";
    public int WallpaperStrength { get; set; } = 30;

    public LiveGameLayout LiveGameLayout { get; set; } = LiveGameLayout.PanoramicCards;
    public LOL_GameAssistant.Domain.Matches.LiveHistoryFilter LiveHistoryFilter { get; set; }
    public int LiveClassicHistoryRows { get; set; } = ClassicHistoryRows.Default;
    public string LanguageMode { get; set; } = "zh-CN";
    public bool TrafficMonitoringEnabled { get; set; }
    public bool RuntimeDiagnosticsEnabled { get; set; }

    public bool AutoLaunchGameClient { get; set; }
    public bool TclsAutoLoginEnabled { get; set; }
    public string TclsSelectedAccountId { get; set; } = "";
    public bool SkinCoreEnabled { get; set; }
    public bool SkinCommunitySortEnabled { get; set; }
    public bool RankBorderAutoApplyEnabled { get; set; }
    public string PreferredRankBorderId { get; set; } = "";
    public string PreferredRankBorderProfile { get; set; } = "";
    public LOL_GameAssistant.Domain.Skins.SkinCoreMode SkinCoreMode { get; set; }
    public LOL_GameAssistant.Domain.Skins.SkinEngineMode SkinEngineMode { get; set; }
    public string CslolGamePath { get; set; } = "";

    /// <summary>外服换肤是否启用（独立于内存换肤开关，二者共用同一内核但互斥）。</summary>
    public bool ForeignSkinEnabled { get; set; }
    // 兼容旧版公开接口。选人偏好已停用，旧调用方不能再启用。
    public bool RandomSkinEnabled { get => false; set { } }
    public bool HistoricSkinEnabled { get => false; set { } }
    /// <summary>外服 League of Legends 安装目录或 Game 目录；空表示自动检测。</summary>
    public string ForeignSkinGamePath { get; set; } = "";
    /// <summary>
    /// 落盘换肤的写盘阈值：选人倒计时剩多少毫秒把补丁写进 WAD（Rose 的 injection_threshold，0.35–2.0 秒）。
    /// 默认 750ms。
    /// </summary>
    public int SkinWriteThresholdMs { get; set; } = 750;
    /// <summary>外服注入通道；Classic 为窗口钩子，另外两种需要已签名驱动。</summary>
    public LOL_GameAssistant.Domain.Skins.SkinInjectionChannel ForeignSkinChannel { get; set; }
    /// <summary>旧版布尔开关，仅用于迁移到 <see cref="ForeignSkinChannel"/>。</summary>
    public bool ForeignSkinKernelRelay { get; set; }
    public bool UnlimitedZoomEnabled { get; set; }
    /// <summary>视距数据写入不可用时的代码分支兜底（AOB 单字节 patch）。</summary>
    public bool UnlimitedZoomCodeFallbackEnabled { get; set; }
    /// <summary>防御塔攻击范围显示（AOB 单字节 patch）。</summary>
    public bool TowerRangeEnabled { get; set; }
    /// <summary>英雄攻击范围显示（原生 overlay 事件）。</summary>
    public bool HeroAttackRangeEnabled { get; set; }
    public float? RememberedCameraDistance { get; set; }
    public Dictionary<string, LOL_GameAssistant.Domain.Skins.SkinEntry> RememberedHeroSkins { get; set; } = new();
    public bool SkinHotkeysEnabled { get; set; }
    public string SkinPickerHotkey { get; set; } = "Home";
    public string SkinPreviousHotkey { get; set; } = "Ctrl+Alt+Left";
    public string SkinNextHotkey { get; set; } = "Ctrl+Alt+Right";
    public string GameClientPath { get; set; } = "";
    public int WindowOpacityPercent { get; set; } = 100;
    public string HoldToTopHotkey { get; set; } = "Oem3";
    public bool BattleOverlayEnabled { get; set; } = true;
    public BattleOverlayLayout BattleOverlayLayout { get; set; } = BattleOverlayLayout.Standard;
    public string BattleOverlayHotkey { get; set; } = "Oem3";
    public bool HoldToTopOnlyWhenLeagueFocused { get; set; } = true;
    public int QuickMessageSendIntervalSeconds { get; set; } = 3;
    internal const int MaximumQuickShoutTypingDelayMilliseconds = 100;
    public int QuickShoutTypingDelayMilliseconds { get; set; }
    public string QuickMessageCustomPhrases { get; set; } = "";
    public bool QuickShoutPerCharacter { get; set; }
    public bool QuickShoutSendToAll { get; set; }
    public bool QuickShoutUseClipboard { get; set; }
    public bool QuickShoutHotkeysEnabled { get; set; } = true;
    public string QuickShoutBuiltInHotkey { get; set; } = "F6";
    public string QuickShoutCustomHotkey { get; set; } = "F7";
    public string QuickShoutBatchHotkey { get; set; } = "F8";
    /// <summary>仅用于旧版 settings.json 原值回写。当前多选由选中的短语列表决定。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public bool QuickShoutMultiSelectEnabled { get; set; }
    public List<string> QuickShoutSelectedPhrases { get; set; } = new();

    /// <summary>在选人阶段选定英雄后，显示 OP.GG 图文出装/符文选择器。</summary>
    public bool OpggBuildAssistantEnabled { get; set; }

    /// <summary>进入选人三秒后，使用已取得的近期 KDA 通过 LCU 发送到选人聊天。</summary>
    public bool ChampSelectKdaAnnouncementEnabled { get; set; }

    /// <summary>对局中双方近期 KDA 评估齐备后，通过游戏内喊话发送一次。</summary>
    public bool GameKdaAnnouncementEnabled { get; set; }

    public bool GameKdaPremadeAnnouncementEnabled { get; set; } = true;
    /// <summary>默认综合评分，开启后沿用累计 KDA 分档。</summary>
    public bool UseTraditionalKdaRating { get; set; }
    public int RecentPerformanceMinimumGames { get; set; } = 10;

    /// <summary>游戏前台手动发送双方 KDA，独立于自动发送开关。</summary>
    public bool GameKdaHotkeyEnabled { get; set; } = true;

    public string GameKdaHotkey { get; set; } = "F9";

    /// <summary>小键盘 1–5 为蓝方，6–9、0 为红方，单独发送一名玩家的犀利测评。</summary>
    public bool GameKdaPlayerHotkeysEnabled { get; set; } = true;

    /// <summary>各评估档位的自定义文案，每行一条；空值使用内置词库。</summary>
    public Dictionary<string, string> GameKdaCustomRemarks { get; set; } = new();

    /// <summary>OCR 校准的首行与续行宽度，按半角显示单位保存。</summary>
    public int GameChatFirstLineWidth { get; set; } = 30;

    public int GameChatContinuationLineWidth { get; set; } = 70;

    /// <summary>保留旧配置兼容；当前对局 KDA 汇总统一合并发送，每条最多两名同队玩家，每名玩家用【】包围并对齐到独立显示行，玩家之间不插入空白行。</summary>
    public bool GameKdaOnePlayerPerLine { get; set; }

    /// <summary>选人 KDA 汇总模板；{players} 和 {allies} 均按我方楼层逐行展示。</summary>
    public string ChampSelectKdaAnnouncementTemplate { get; set; } = ChampSelectKdaAnnouncementBuilder.DefaultTemplate;

    public CloudAiSettings Ai { get; set; } = new();
    public bool AutoMatch { get; set; }
    public bool AutoAccept { get; set; }
    public int AutoAcceptDelayMinMilliseconds { get; set; }
    public int AutoAcceptDelayMaxMilliseconds { get; set; }
    public bool AutoBan { get; set; }
    public bool AutoPick { get; set; }
    public bool AutoPickPreselectOnly { get; set; }
    public bool AutoSwapAramBench { get; set; }
    public List<string> AramBenchPriorityChampions { get; set; } = new();
    public bool SkipAutoPickOnFill { get; set; } = true;
    public List<string> BanChampions { get; set; } = new();
    public List<string> PickChampions { get; set; } = new();
    public int CheckIntervalSeconds { get; set; } = 2;
    public string Resolution { get; set; } = "1920x1080";
    public bool MinimizeToTray { get; set; }
    public bool AutoRefresh { get; set; }
    public int AutoRefreshIntervalSeconds { get; set; } = 30;
    public bool NotifyOnGameEnd { get; set; } = true;
    public bool AutoReturnToLobby { get; set; }
    public bool AutoReturnStartMatchmaking { get; set; }
    public bool AutoHonor { get; set; }
    public string HonorStrategy { get; set; } = "random";
    public int QuickLobbyQueueId { get; set; } = 430;
    public Dictionary<string, int> OpggManualBuildSelections { get; set; } = new();
    public List<PersonalRunePreset> PersonalRunePresets { get; set; } = new();
    public bool AutoApplyRuneBuild { get; set; }
    public bool MayhemAutoScanEnabled { get; set; }
    public bool MayhemOverlayEnabled { get; set; } = true;
    // 保留旧版总开关，关闭时不改动客户端增强和兼容窗口的个人偏好。
    public bool ChampSelectCompanionEnabled { get; set; } = true;
    public bool ChampSelectRuneButtonEnabled { get; set; } = true;
    public bool ChampSelectTeamHoverEnabled { get; set; } = true;
    public bool ChampSelectBenchEnhanced { get; set; } = true;
    public bool ChampSelectBenchPriorityHighlight { get; set; } = true;
    public string ChampSelectBenchDock { get; set; } = BenchDock.Embedded;
    public int ChampSelectBenchDockOffset { get; set; } = BenchDock.Center;
    public bool ChampSelectCompanionFallbackEnabled { get; set; } = true;
    public bool EnemyJungleRouteEnabled { get; set; }
    public string EnemyJungleRouteHotkey { get; set; } = "F10";
    public bool LaunchOnStartup { get; set; }

    internal AssistantSettings Copy()
    {
        var copy = (AssistantSettings)MemberwiseClone();
        copy.Ai = Ai.Copy();
        copy.BanChampions = [.. BanChampions];
        copy.PickChampions = [.. PickChampions];
        copy.AramBenchPriorityChampions = [.. AramBenchPriorityChampions];
        copy.QuickShoutSelectedPhrases = [.. QuickShoutSelectedPhrases];
        copy.GameKdaCustomRemarks = new(GameKdaCustomRemarks, GameKdaCustomRemarks.Comparer);
        copy.OpggManualBuildSelections = new(OpggManualBuildSelections, OpggManualBuildSelections.Comparer);
        copy.RememberedHeroSkins = new(RememberedHeroSkins, RememberedHeroSkins.Comparer);
        copy.PersonalRunePresets = PersonalRunePresets.Select(preset => preset.Copy()).ToList();
        return copy;
    }

    /// <summary>统一修正旧配置缺失或异常时的安全默认值。</summary>
    public void Normalize()
    {
        Ai ??= new CloudAiSettings();
        ChampSelectBenchDock = BenchDock.Normalize(ChampSelectBenchDock);
        ChampSelectBenchDockOffset = BenchDock.NormalizeOffset(ChampSelectBenchDockOffset);
        ThemeMode = ThemeMode is "Light" or "Dark" or "System" ? ThemeMode : "System";
        WallpaperId ??= "";
        WallpaperName ??= "";
        WallpaperStrength = Math.Clamp(WallpaperStrength, 10, 100);
        if (!Enum.IsDefined(LiveGameLayout)) LiveGameLayout = LiveGameLayout.PanoramicCards;
        if (!Enum.IsDefined(LiveHistoryFilter)) LiveHistoryFilter = LOL_GameAssistant.Domain.Matches.LiveHistoryFilter.Latest;
        LiveClassicHistoryRows = ClassicHistoryRows.Normalize(LiveClassicHistoryRows);
        HonorStrategy = HonorStrategy is "friends" or "manual" ? HonorStrategy : "random";
        LanguageMode = LanguageMode is "en-US" or "zh-TW" ? LanguageMode : "zh-CN";
        GameClientPath ??= "";
        RememberedHeroSkins ??= new();
        if (!Enum.IsDefined(SkinCoreMode)) SkinCoreMode = LOL_GameAssistant.Domain.Skins.SkinCoreMode.Classic;
        // Value 2 was the resource-package engine. Upgrades leave skin switching off.
        if ((int)SkinEngineMode == 2) SkinEngineMode = LOL_GameAssistant.Domain.Skins.SkinEngineMode.None;
        else if (!Enum.IsDefined(SkinEngineMode)) SkinEngineMode = LOL_GameAssistant.Domain.Skins.SkinEngineMode.Memory;
        CslolGamePath ??= "";
        ForeignSkinGamePath ??= "";
        SkinWriteThresholdMs = Math.Clamp(SkinWriteThresholdMs <= 0 ? 750 : SkinWriteThresholdMs, 350, 2000);
        if (SkinEngineMode != LOL_GameAssistant.Domain.Skins.SkinEngineMode.Memory) { SkinCoreEnabled = false; UnlimitedZoomEnabled = false; RankBorderAutoApplyEnabled = false; }
        if (SkinEngineMode != LOL_GameAssistant.Domain.Skins.SkinEngineMode.Foreign) ForeignSkinEnabled = false;
        if (!Enum.IsDefined(ForeignSkinChannel)) ForeignSkinChannel = LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.Classic;
        // 旧配置只有布尔开关：true 曾表示内核中继。
        if (ForeignSkinKernelRelay && ForeignSkinChannel == LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.Classic)
            ForeignSkinChannel = LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.KernelRelay;
        ForeignSkinKernelRelay = ForeignSkinChannel != LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.Classic;
        if (RememberedCameraDistance is float distance && (!float.IsFinite(distance) || distance is < 600 or > 1700)) RememberedCameraDistance = null;
        SkinPickerHotkey = string.IsNullOrWhiteSpace(SkinPickerHotkey) ? "Home" : SkinPickerHotkey;
        WindowOpacityPercent = Math.Clamp(WindowOpacityPercent, 40, 100);
        HoldToTopHotkey = string.IsNullOrWhiteSpace(HoldToTopHotkey) ? "Oem3" : HoldToTopHotkey;
        if (!Enum.IsDefined(BattleOverlayLayout)) BattleOverlayLayout = BattleOverlayLayout.Standard;
        BattleOverlayHotkey = string.IsNullOrWhiteSpace(BattleOverlayHotkey) ? "Oem3" : BattleOverlayHotkey;
        QuickMessageCustomPhrases ??= "";
        QuickShoutBuiltInHotkey = string.IsNullOrWhiteSpace(QuickShoutBuiltInHotkey) ? "F6" : QuickShoutBuiltInHotkey;
        QuickShoutCustomHotkey = string.IsNullOrWhiteSpace(QuickShoutCustomHotkey) ? "F7" : QuickShoutCustomHotkey;
        QuickShoutBatchHotkey = string.IsNullOrWhiteSpace(QuickShoutBatchHotkey) ? "F8" : QuickShoutBatchHotkey;
        GameKdaHotkey = string.IsNullOrWhiteSpace(GameKdaHotkey) ? "F9" : GameKdaHotkey;
        EnemyJungleRouteHotkey = string.IsNullOrWhiteSpace(EnemyJungleRouteHotkey) ? "F10" : EnemyJungleRouteHotkey;
        GameKdaCustomRemarks ??= new Dictionary<string, string>();
        RecentPerformanceMinimumGames = Math.Clamp(RecentPerformanceMinimumGames, 1, 50);
        QuickShoutSelectedPhrases ??= new List<string>();
        QuickMessageSendIntervalSeconds = Math.Clamp(QuickMessageSendIntervalSeconds, 2, 30);
        QuickShoutTypingDelayMilliseconds = Math.Clamp(QuickShoutTypingDelayMilliseconds, 0, MaximumQuickShoutTypingDelayMilliseconds);
        AutoAcceptDelayMinMilliseconds = Math.Clamp(AutoAcceptDelayMinMilliseconds, 0, 15000);
        AutoAcceptDelayMaxMilliseconds = Math.Clamp(AutoAcceptDelayMaxMilliseconds, 0, 15000);
        if (AutoAcceptDelayMinMilliseconds > AutoAcceptDelayMaxMilliseconds)
            (AutoAcceptDelayMinMilliseconds, AutoAcceptDelayMaxMilliseconds) = (0, 0);
        ChampSelectKdaAnnouncementTemplate = ChampSelectKdaAnnouncementBuilder.NormalizeTemplate(ChampSelectKdaAnnouncementTemplate);
        ChampSelectKdaAnnouncementTemplate = ChampSelectKdaAnnouncementTemplate[..Math.Min(800, ChampSelectKdaAnnouncementTemplate.Length)];
        CheckIntervalSeconds = Math.Max(1, CheckIntervalSeconds);
        AutoRefreshIntervalSeconds = Math.Max(10, AutoRefreshIntervalSeconds);
        BanChampions ??= new List<string>();
        PickChampions ??= new List<string>();
        AramBenchPriorityChampions ??= new List<string>();
        Resolution = string.IsNullOrWhiteSpace(Resolution) ? "1920x1080" : Resolution;
        QuickLobbyQueueId = Math.Max(1, QuickLobbyQueueId);
        OpggManualBuildSelections ??= new Dictionary<string, int>();
        PersonalRunePresets ??= new List<PersonalRunePreset>();
        PersonalRunePresets = PersonalRunePresets.Where(preset => preset != null && preset.IsValid).ToList();
        Ai.Normalize();
    }
}
