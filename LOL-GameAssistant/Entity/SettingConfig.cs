using Newtonsoft.Json;
using BattleLayout = LOL_GameAssistant.Domain.Settings.BattleOverlayLayout;
using BenchDock = LOL_GameAssistant.Domain.Settings.BenchDock;
using ClassicHistoryRows = LOL_GameAssistant.Domain.Settings.ClassicHistoryRows;

namespace LOL_GameAssistant.Entity
{
    /// <summary>
    /// 应用设置配置，支持本地 JSON 缓存。
    /// </summary>
    public class SettingConfig
    {
        public bool TrafficMonitoringEnabled { get; set; }
        public bool RuntimeDiagnosticsEnabled { get; set; }

        [JsonProperty("themeMode")]
        public string ThemeMode { get; set; } = "System";
        public bool AntdUiAnimationsEnabled { get; set; } = true;
        public bool HighPerformanceEnabled { get; set; } = true;
        public bool WallpaperEnabled { get; set; }
        public string WallpaperId { get; set; } = "";
        public string WallpaperName { get; set; } = "";
        public int WallpaperStrength { get; set; } = 30;

        public LOL_GameAssistant.Domain.Settings.LiveGameLayout LiveGameLayout { get; set; } = LOL_GameAssistant.Domain.Settings.LiveGameLayout.PanoramicCards;
        public LOL_GameAssistant.Domain.Matches.LiveHistoryFilter LiveHistoryFilter { get; set; }

        [JsonProperty("liveClassicHistoryRows", NullValueHandling = NullValueHandling.Ignore)]
        [JsonConverter(typeof(ClassicRowsConverter))]
        public int LiveClassicHistoryRows { get; set; } = ClassicHistoryRows.Default;

        // 兼容早期手写的数字字符串。单个选项格式异常时只恢复该项，避免整份配置回退到旧备份。
        private sealed class ClassicRowsConverter : JsonConverter<int>
        {
            public override int ReadJson(JsonReader reader, Type objectType, int existingValue,
                bool hasExistingValue, JsonSerializer serializer)
            {
                if (reader.TokenType is JsonToken.Integer or JsonToken.String &&
                    int.TryParse(reader.Value?.ToString(), out int rows))
                    return ClassicHistoryRows.Normalize(rows);

                reader.Skip();
                return ClassicHistoryRows.Default;
            }

            public override void WriteJson(JsonWriter writer, int value, JsonSerializer serializer) =>
                writer.WriteValue(ClassicHistoryRows.Normalize(value));
        }

        /// <summary>是否在启动助手时直接启动已配置的国服 LOL 客户端。</summary>
        [JsonProperty("autoLaunchGameClient")]
        public bool AutoLaunchGameClient { get; set; } = false;

        public bool TclsAutoLoginEnabled { get; set; }
        public string TclsSelectedAccountId { get; set; } = "";
        public bool SkinCoreEnabled { get; set; } = false;
        public bool SkinCommunitySortEnabled { get; set; }
        public bool RankBorderAutoApplyEnabled { get; set; }
        public string PreferredRankBorderId { get; set; } = "";
        public string PreferredRankBorderProfile { get; set; } = "";
        public LOL_GameAssistant.Domain.Skins.SkinCoreMode SkinCoreMode { get; set; }
        public LOL_GameAssistant.Domain.Skins.SkinEngineMode SkinEngineMode { get; set; }
        public string CslolGamePath { get; set; } = "";

        /// <summary>外服换肤开关与路径，独立于内存换肤。</summary>
        public bool ForeignSkinEnabled { get; set; }
        public string ForeignSkinGamePath { get; set; } = "";
        // 保留旧版公开接口，忽略旧配置中的选项，保存时不再写入。
        [JsonIgnore] public bool RandomSkinEnabled { get => false; set { } }
        [JsonIgnore] public bool HistoricSkinEnabled { get => false; set { } }
        /// <summary>落盘换肤的写盘阈值：倒计时剩多少毫秒写入（Rose 的 injection_threshold）。</summary>
        public int SkinWriteThresholdMs { get; set; } = 750;
        public LOL_GameAssistant.Domain.Skins.SkinInjectionChannel ForeignSkinChannel { get; set; }
        public bool ForeignSkinKernelRelay { get; set; }
        public bool UnlimitedZoomEnabled { get; set; }
        public bool UnlimitedZoomCodeFallbackEnabled { get; set; }
        public bool TowerRangeEnabled { get; set; }
        public bool HeroAttackRangeEnabled { get; set; }
        public float? RememberedCameraDistance { get; set; }

        [JsonProperty("rememberedHeroSkins")]
        public Dictionary<string, LOL_GameAssistant.Domain.Skins.SkinEntry> RememberedHeroSkins { get; set; } = new();

        public bool SkinHotkeysEnabled { get; set; }
        public string SkinPickerHotkey { get; set; } = "Home";
        public string SkinPreviousHotkey { get; set; } = "Ctrl+Alt+Left";
        public string SkinNextHotkey { get; set; } = "Ctrl+Alt+Right";

        /// <summary>LOL 安装文件夹。启动时会自动扫描其子目录中的 LeagueClient.exe。</summary>
        [JsonProperty("gameClientPath")]
        public string GameClientPath { get; set; } = "";

        /// <summary>助手主窗口透明度，范围 40-100。</summary>
        [JsonProperty("windowOpacityPercent")]
        public int WindowOpacityPercent { get; set; } = 100;

        /// <summary>按住时临时置顶显示助手的虚拟按键名称，默认键盘左上角的 · 键。</summary>
        [JsonProperty("holdToTopHotkey")]
        public string HoldToTopHotkey { get; set; } = "Oem3";

        [JsonProperty("battleOverlayEnabled")]
        public bool BattleOverlayEnabled { get; set; } = true;

        [JsonProperty("battleOverlayLayout", NullValueHandling = NullValueHandling.Ignore)]
        [JsonConverter(typeof(BattleLayoutConverter))]
        public BattleLayout BattleOverlayLayout { get; set; } = BattleLayout.Standard;

        // 兼容数字、数字字符串和枚举名。未知值或结构异常只恢复本项，保留旧配置的快捷键和其他设置。
        private sealed class BattleLayoutConverter : JsonConverter<BattleLayout>
        {
            public override BattleLayout ReadJson(JsonReader reader, Type objectType, BattleLayout existingValue,
                bool hasExistingValue, JsonSerializer serializer)
            {
                if (reader.TokenType is JsonToken.Integer or JsonToken.String &&
                    reader.Value?.ToString()?.Trim() is { } raw && !raw.Contains(',') &&
                    Enum.TryParse<BattleLayout>(raw, ignoreCase: true, out var value) && Enum.IsDefined(value))
                    return value;
                reader.Skip();
                return BattleLayout.Standard;
            }

            public override void WriteJson(JsonWriter writer, BattleLayout value, JsonSerializer serializer) =>
                writer.WriteValue((int)(Enum.IsDefined(value) ? value : BattleLayout.Standard));
        }

        [JsonProperty("battleOverlayHotkey")]
        public string BattleOverlayHotkey { get; set; } = "Oem3";

        /// <summary>仅在 LOL 客户端或游戏窗口位于前台时响应置顶快捷键。</summary>
        [JsonProperty("holdToTopOnlyWhenLeagueFocused")]
        public bool HoldToTopOnlyWhenLeagueFocused { get; set; } = true;

        /// <summary>两次主动喊话的最小间隔（秒）。</summary>
        [JsonProperty("quickMessageSendIntervalSeconds")]
        public int QuickMessageSendIntervalSeconds { get; set; } = 3;

        public int QuickShoutTypingDelayMilliseconds { get; set; }

        [JsonProperty("quickMessageCustomPhrases")]
        public string QuickMessageCustomPhrases { get; set; } = "";

        public bool QuickShoutPerCharacter { get; set; }
        public bool QuickShoutSendToAll { get; set; }
        public bool QuickShoutUseClipboard { get; set; }
        public bool QuickShoutHotkeysEnabled { get; set; } = true;
        public string QuickShoutBuiltInHotkey { get; set; } = "F6";
        public string QuickShoutCustomHotkey { get; set; } = "F7";
        public string QuickShoutBatchHotkey { get; set; } = "F8";
        public bool QuickShoutMultiSelectEnabled { get; set; }
        public List<string> QuickShoutSelectedPhrases { get; set; } = new();

        /// <summary>是否在选人后显示 OP.GG 图文出装与符文选择器。</summary>
        [JsonProperty("opggBuildAssistantEnabled")]
        public bool OpggBuildAssistantEnabled { get; set; } = false;

        [JsonProperty("champSelectKdaAnnouncementEnabled")]
        public bool ChampSelectKdaAnnouncementEnabled { get; set; } = false;

        [JsonProperty("gameKdaAnnouncementEnabled")]
        public bool GameKdaAnnouncementEnabled { get; set; } = false;

        [JsonProperty("gameKdaPremadeAnnouncementEnabled")]
        public bool GameKdaPremadeAnnouncementEnabled { get; set; } = true;

        [JsonProperty("useTraditionalKdaRating")]
        public bool UseTraditionalKdaRating { get; set; }

        public int RecentPerformanceMinimumGames { get; set; } = 10;

        [JsonProperty("gameKdaHotkeyEnabled")]
        public bool GameKdaHotkeyEnabled { get; set; } = true;

        [JsonProperty("gameKdaHotkey")]
        public string GameKdaHotkey { get; set; } = "F9";

        [JsonProperty("gameKdaPlayerHotkeysEnabled")]
        public bool GameKdaPlayerHotkeysEnabled { get; set; } = true;

        [JsonProperty("gameKdaCustomRemarks")]
        public Dictionary<string, string> GameKdaCustomRemarks { get; set; } = new();

        [JsonProperty("gameChatFirstLineWidth")]
        public int GameChatFirstLineWidth { get; set; } = 30;

        [JsonProperty("gameChatContinuationLineWidth")]
        public int GameChatContinuationLineWidth { get; set; } = 70;

        [JsonProperty("gameKdaOnePlayerPerLine")]
        public bool GameKdaOnePlayerPerLine { get; set; } = false;

        [JsonProperty("champSelectKdaAnnouncementTemplate")]
        public string ChampSelectKdaAnnouncementTemplate { get; set; } = "【选人近期 KDA 评估】\n{allies}";

        /// <summary>云端 AI 与推荐功能的设置。</summary>
        [JsonProperty("ai")]
        public AiSettings Ai { get; set; } = new();

        /// <summary>自动匹配对局</summary>
        [JsonProperty("autoMatch")]
        public bool AutoMatch { get; set; } = false;

        /// <summary>自动接受对局</summary>
        [JsonProperty("autoAccept")]
        public bool AutoAccept { get; set; } = false;

        [JsonProperty("autoAcceptDelayMinMilliseconds")]
        public int AutoAcceptDelayMinMilliseconds { get; set; } = 0;

        [JsonProperty("autoAcceptDelayMaxMilliseconds")]
        public int AutoAcceptDelayMaxMilliseconds { get; set; } = 0;

        /// <summary>自动禁用英雄</summary>
        [JsonProperty("autoBan")]
        public bool AutoBan { get; set; } = false;

        /// <summary>自动选用英雄</summary>
        [JsonProperty("autoPick")]
        public bool AutoPick { get; set; } = false;

        /// <summary>只预选、不锁定；适合不希望助手代替最终确认的场景。</summary>
        [JsonProperty("autoPickPreselectOnly")]
        public bool AutoPickPreselectOnly { get; set; } = false;

        [JsonProperty("autoSwapAramBench")]
        public bool AutoSwapAramBench { get; set; }

        [JsonProperty("aramBenchPriorityChampions")]
        public List<string> AramBenchPriorityChampions { get; set; } = new();

        /// <summary>被补到非主/副位置时停止自动选人。</summary>
        [JsonProperty("skipAutoPickOnFill")]
        public bool SkipAutoPickOnFill { get; set; } = true;

        /// <summary>禁用英雄列表</summary>
        [JsonProperty("banChampions")]
        public List<string> BanChampions { get; set; } = new();

        /// <summary>选用英雄列表</summary>
        [JsonProperty("pickChampions")]
        public List<string> PickChampions { get; set; } = new();

        /// <summary>自动禁用检查间隔（秒），自动选英雄不使用此间隔</summary>
        [JsonProperty("checkIntervalSeconds")]
        public int CheckIntervalSeconds { get; set; } = 2;

        /// <summary>窗口分辨率（宽x高）</summary>
        [JsonProperty("resolution")]
        public string Resolution { get; set; } = "1920x1080";

        /// <summary>关闭时最小化到系统托盘</summary>
        [JsonProperty("minimizeToTray")]
        public bool MinimizeToTray { get; set; } = false;

        /// <summary>对局数据自动刷新</summary>
        [JsonProperty("autoRefresh")]
        public bool AutoRefresh { get; set; } = false;

        /// <summary>对局数据自动刷新间隔（秒）</summary>
        [JsonProperty("autoRefreshIntervalSeconds")]
        public int AutoRefreshIntervalSeconds { get; set; } = 30;

        /// <summary>对局结束时托盘提醒</summary>
        [JsonProperty("notifyOnGameEnd")]
        public bool NotifyOnGameEnd { get; set; } = true;

        [JsonProperty("autoReturnToLobby")]
        public bool AutoReturnToLobby { get; set; } = false;

        [JsonProperty("autoReturnStartMatchmaking")]
        public bool AutoReturnStartMatchmaking { get; set; } = false;

        [JsonProperty("autoHonor")]
        public bool AutoHonor { get; set; } = false;

        public string HonorStrategy { get; set; } = "random";

        [JsonProperty("quickLobbyQueueId")]
        public int QuickLobbyQueueId { get; set; } = 430;

        /// <summary>用户明确选过的 OP.GG 路线：英雄/模式/分路 → 路线序号。</summary>
        [JsonProperty("opggManualBuildSelections")]
        public Dictionary<string, int> OpggManualBuildSelections { get; set; } = new();

        [JsonProperty("personalRunePresets")]
        public List<LOL_GameAssistant.Domain.Builds.PersonalRunePreset> PersonalRunePresets { get; set; } = new();

        [JsonProperty("autoApplyRuneBuild")]
        public bool AutoApplyRuneBuild { get; set; }

        [JsonProperty("mayhemOverlayEnabled")]
        public bool MayhemAutoScanEnabled { get; set; }
        public bool MayhemOverlayEnabled { get; set; } = true;

        [JsonProperty("champSelectCompanionEnabled")]
        public bool ChampSelectCompanionEnabled { get; set; } = true;

        [JsonProperty("champSelectRuneButtonEnabled")]
        public bool ChampSelectRuneButtonEnabled { get; set; } = true;

        [JsonProperty("champSelectTeamHoverEnabled")]
        public bool ChampSelectTeamHoverEnabled { get; set; } = true;

        [JsonProperty("champSelectBenchEnhanced")]
        public bool ChampSelectBenchEnhanced { get; set; } = true;

        [JsonProperty("champSelectBenchPriorityHighlight")]
        public bool ChampSelectBenchPriorityHighlight { get; set; } = true;

        [JsonProperty("champSelectBenchDock")]
        public string ChampSelectBenchDock { get; set; } = BenchDock.Embedded;

        [JsonProperty("champSelectBenchDockOffset", NullValueHandling = NullValueHandling.Ignore)]
        public int ChampSelectBenchDockOffset { get; set; } = BenchDock.Center;

        [JsonProperty("champSelectCompanionFallbackEnabled")]
        public bool ChampSelectCompanionFallbackEnabled { get; set; } = true;

        [JsonProperty("enemyJungleRouteEnabled")]
        public bool EnemyJungleRouteEnabled { get; set; }

        [JsonProperty("enemyJungleRouteHotkey")]
        public string EnemyJungleRouteHotkey { get; set; } = "F10";

        [JsonProperty("languageMode")]
        public string LanguageMode { get; set; } = "zh-CN";

        /// <summary>开机自动启动</summary>
        [JsonProperty("launchOnStartup")]
        public bool LaunchOnStartup { get; set; } = false;

        /// <summary>兼容旧版本 settings.json，确保新增设置始终可用。</summary>
        public void Normalize()
        {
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
            if (ForeignSkinKernelRelay && ForeignSkinChannel == LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.Classic)
                ForeignSkinChannel = LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.KernelRelay;
            ForeignSkinKernelRelay = ForeignSkinChannel != LOL_GameAssistant.Domain.Skins.SkinInjectionChannel.Classic;
            // The Regalia profile id is build-bound: keep an existing tier choice
            // across game updates by moving it onto the current profile.
            if (LOL_GameAssistant.Domain.Skins.RankBorderPresets.IsValid(PreferredRankBorderId))
                PreferredRankBorderProfile = LOL_GameAssistant.Domain.Skins.RankBorderPresets.Profile;
            Ai ??= new AiSettings();
            ChampSelectBenchDock = BenchDock.Normalize(ChampSelectBenchDock);
            ChampSelectBenchDockOffset = BenchDock.NormalizeOffset(ChampSelectBenchDockOffset);
            ThemeMode = ThemeMode is "Light" or "Dark" or "System" ? ThemeMode : "System";
            if (!Enum.IsDefined(LiveGameLayout)) LiveGameLayout = LOL_GameAssistant.Domain.Settings.LiveGameLayout.PanoramicCards;
            if (!Enum.IsDefined(LiveHistoryFilter)) LiveHistoryFilter = LOL_GameAssistant.Domain.Matches.LiveHistoryFilter.Latest;
            LiveClassicHistoryRows = ClassicHistoryRows.Normalize(LiveClassicHistoryRows);
            LanguageMode = LanguageMode is "en-US" or "zh-TW" ? LanguageMode : "zh-CN";
            WindowOpacityPercent = Math.Clamp(WindowOpacityPercent, 40, 100);
            HoldToTopHotkey = string.IsNullOrWhiteSpace(HoldToTopHotkey) ? "Oem3" : HoldToTopHotkey;
            if (!Enum.IsDefined(BattleOverlayLayout)) BattleOverlayLayout = BattleLayout.Standard;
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
            AutoAcceptDelayMinMilliseconds = Math.Clamp(AutoAcceptDelayMinMilliseconds, 0, 15000);
            AutoAcceptDelayMaxMilliseconds = Math.Clamp(AutoAcceptDelayMaxMilliseconds, 0, 15000);
            if (AutoAcceptDelayMinMilliseconds > AutoAcceptDelayMaxMilliseconds)
                (AutoAcceptDelayMinMilliseconds, AutoAcceptDelayMaxMilliseconds) = (0, 0);
            ChampSelectKdaAnnouncementTemplate = string.IsNullOrWhiteSpace(ChampSelectKdaAnnouncementTemplate)
                ? "【选人近期 KDA 评估】\n{allies}"
                : ChampSelectKdaAnnouncementTemplate.Trim()[..Math.Min(800, ChampSelectKdaAnnouncementTemplate.Trim().Length)];
            Ai.Normalize();
            QuickLobbyQueueId = Math.Max(1, QuickLobbyQueueId);
            OpggManualBuildSelections ??= new Dictionary<string, int>();
            PersonalRunePresets ??= new List<LOL_GameAssistant.Domain.Builds.PersonalRunePreset>();
            AramBenchPriorityChampions ??= new List<string>();
            RememberedHeroSkins ??= new();
        }
    }
}
