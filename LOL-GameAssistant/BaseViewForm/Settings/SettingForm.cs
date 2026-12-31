using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using ComboBox = AntdUI.Select;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    /// <summary>设置页：读取、编辑并保存助手各功能的配置。</summary>
    public partial class SettingForm : UserControl, IThemeAware
    {
        private AssistantSettings _config;
        private bool _isLoading = true;
        private bool _autoSaveEventsBound;
        private readonly UiRequestScope _lifetime = new();
        private ToolTip toolTip1 = new ToolTip();

        private readonly ToolTip _featureTip = new()
        {
            // 说明文本较长，默认 5 秒往往读不完。
            AutoPopDelay = 20000,
            InitialDelay = 350,
            ReshowDelay = 100,
            ShowAlways = false
        };

        private readonly Dictionary<(ToolTip Tip, Control Control), string> _originalTips = new();
        private readonly HashSet<Control> _featureTipTargets = [];
        private Control? _activeFeatureTipControl;
        private Control? _activeDesignerTipControl;

        private readonly IGameClientLauncher _gameClientLauncher;
        private readonly LOL_GameAssistant.Application.ClientFeatures.IPenguPluginService _penguPlugin;
        private readonly IApplicationSettingsStore _settingsStore;
        private readonly ISettingsSecretProtector _settingsSecretProtector;
        private readonly Func<Task<GameShoutSendResult>> _calibrateGameChatWidth;
        private readonly AntdUI.Segmented _settingsSegmented = new();
        private readonly AntdUI.Select _compactSections = new()
        {
            Name = "settingsCompactNavigation", AccessibleName = "设置", Dock = DockStyle.Top,
            List = true, DropDownArrow = true, Visible = false
        };
        private readonly AntdUI.Panel _settingsSegmentHost = new();
        private const int PenguSettingsIndex = 6;
        private const int GeneralSettingsIndex = 7;
        private static readonly string[] SettingsSections =
            ["对局自动化", "助手端与数据", "外观与窗口", "喊话", "AI 与推荐", "客户端工具", "客户端视觉插件", "通用管理"];
        private readonly Control[] _settingsSegments = new Control[GeneralSettingsIndex + 1];
        private int _activeSettingsSegment = -1;
        private readonly AntdUI.Input _clientPath = new() { Dock = DockStyle.Fill };
        private readonly AntdUI.Checkbox _autoLaunchClient = new() { Text = "启动助手时直接启动 LOL 客户端", AutoSize = true };
        private readonly AntdUI.Label _clientStatus = new() { AutoSize = true, ForeColor = Color.DimGray };
        private readonly AntdUI.Button _launchClientButton = new() { Text = "立即启动 LOL", AutoSize = true };

        private readonly AntdUI.InputNumber _opacity = new()
        {
            Minimum = 40,
            Maximum = 100,
            Width = 130,
            Height = UiMetrics.ControlHeight,
            AlwaysShowControl = true
        };

        // Select.ReadOnly also blocks opening the menu; List prevents typing while allowing selection.
        private readonly AntdUI.Switch _antdUiAnimations = new() { Name = "antdUiAnimations", AccessibleName = "AntdUI 动画" };
        private const string PerformanceTip = "默认开启高性能模式，提前读取对局战绩并在后台接收休息室消息。关闭后使用节能模式，按需加载对局和聊天。";
        private const string AnimationTip = "开启 AntdUI 控件动画，保存后立即生效；不影响自绘特效和游戏内浮窗。";
        private const string AutoRefreshTip = "开启后按设定间隔刷新对局数据。高性能模式在选人和游戏中可后台刷新，节能模式仅在对局页可见时定时刷新。";
        private readonly AntdUI.Segmented _performanceMode = new()
        {
            Name = "performanceMode", AccessibleName = "性能模式", Full = true,
            Margin = Padding.Empty
        };
        private readonly AntdUI.Label _performanceNote = new() { AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
        private readonly AntdUI.Label _performanceDetails = new() { AutoSize = true, Margin = new Padding(4, 2, 0, 0) };
        private readonly AntdUI.Select _themeMode = new() { List = true, DropDownArrow = true, Width = 160, Height = UiMetrics.ControlHeight };

        private readonly AntdUI.Select _languageMode = new() { List = true, DropDownArrow = true, Width = 160, Height = UiMetrics.ControlHeight };
        private readonly AntdUI.Input _hotkey = new() { ReadOnly = true, Width = 160, TabStop = true };
        private readonly AntdUI.Checkbox _battleOverlayEnabled = new() { Text = "启用局内双方对局信息面板", AutoSize = true };
        private readonly AntdUI.Input _battleOverlayHotkey = new() { ReadOnly = true, Width = 200, TabStop = true };
        private readonly AntdUI.Segmented _battleOverlayLayout = new()
        {
            Name = "battleOverlayLayout", Full = true, Margin = Padding.Empty
        };
        private readonly AntdUI.Checkbox _onlyLeagueFocused = new() { Text = "仅在 LOL 位于前台时响应", AutoSize = true };
        private QuickShoutForm? _quickShoutForm;
        private readonly AntdUI.Checkbox _recommendationEnabled = new() { Text = "启用 AI 时间线建议", AutoSize = true };
        private readonly AntdUI.Checkbox _opggBuildAssistantEnabled = new() { Text = "启用 OP.GG 选人出装与符文推荐", AutoSize = true };
        private readonly AntdUI.Checkbox _autoApplyRuneBuild = new() { Text = "预选或选择英雄时自动替换符文和装备", AutoSize = true };
        private readonly AntdUI.Checkbox _mayhemAutoScan = new() { Text = "展开时自动识别增幅", AutoSize = true };
        private readonly AntdUI.Checkbox _mayhemOverlayEnabled = new() { Text = "海克斯大乱斗显示局内增幅侧边栏", AutoSize = true };
        private readonly AntdUI.Checkbox _champSelectCompanionEnabled = new() { Text = "启用选人助手", AutoSize = true };
        private readonly AntdUI.Checkbox _champSelectRuneButtonEnabled = new() { Text = "在原生符文旁显示推荐符文", AutoSize = true };
        private readonly AntdUI.Checkbox _champSelectTeamHoverEnabled = new() { Text = "悬停我方头像 1 秒显示战绩", AutoSize = true };
        private readonly AntdUI.Checkbox _champSelectBenchEnhanced = new() { Text = "增强原生备战席", AutoSize = true };
        private readonly AntdUI.Checkbox _champSelectBenchPriorityHighlight = new() { Text = "高亮优先英雄", AutoSize = true };
        private readonly AntdUI.Checkbox _champSelectCompanionFallbackEnabled = new() { Text = "Pengu 不可用时显示原伴随窗", AutoSize = true };
        private readonly AntdUI.Select _champSelectBenchDock = new()
        {
            Name = "champSelectBenchDock", List = true, DropDownArrow = true, Width = 175, Height = UiMetrics.ControlHeight
        };
        private readonly AntdUI.Checkbox _enemyJungleRouteEnabled = new() { Name = "enemyJungleRouteEnabled", Text = "启用敌方打野路线快捷键分析", AutoSize = true };
        private readonly AntdUI.Input _enemyJungleRouteHotkey = new() { Name = "enemyJungleRouteHotkey", ReadOnly = true, Width = 200, Text = "F10", TabStop = true };
        private readonly AntdUI.Checkbox _autoSwapAramBench = new() { Text = "按优先级自动交换备战席英雄", AutoSize = true };
        private readonly AntdUI.SelectMultiple _aramBenchPriority = new() { Dock = DockStyle.Fill };
        private readonly AntdUI.Checkbox _champSelectKdaAnnouncementEnabled = new() { Text = "战绩齐全 4 秒后发送 KDA 评估到聊天", AutoSize = true };
        private readonly AntdUI.Checkbox _gameKdaAnnouncementEnabled = new() { Text = "对局中发送双方玩家近期 KDA 评估", AutoSize = true };
        private readonly AntdUI.Checkbox _gameKdaPremadeAnnouncementEnabled = new() { Name = "gameKdaPremadeAnnouncementEnabled", Text = "发送前提示双方开黑", AutoSize = true };
        private readonly AntdUI.Checkbox _gameKdaOnePlayerPerLine = new() { Text = "每名玩家单独发送一条（单人一行）", AutoSize = true, Visible = false };
        private readonly AntdUI.Segmented _ratingMode = new()
        {
            Name = "ratingMode", AccessibleName = "评级方式", Full = true, Margin = Padding.Empty
        };
        private readonly AntdUI.Label _ratingNote = new() { AutoSize = true, Margin = new Padding(4, 3, 0, 0) };
        private readonly AntdUI.InputNumber _ratingMinimumGames = new() { Name = "ratingMinimumGames", Minimum = 1, Maximum = 50, Value = 10, Width = 100 };
        private readonly AntdUI.Input _champSelectKdaAnnouncementTemplate = new() { Dock = DockStyle.Fill, Multiline = true, Height = 86 };
        private readonly AntdUI.Select _provider = new() { List = true, DropDownArrow = true, Width = 210 };

        // 可下拉可手填：模型名写错时服务端只回一个 400，所以按服务商给出可选值。
        private readonly ComboBox _model = new() { List = false, DropDownArrow = true, Width = 290 };

        private readonly AntdUI.Button _testAi = new() { Text = "测试连接", AutoSize = true };
        private readonly AntdUI.Button _fetchModels = new() { Text = "获取可用模型", AutoSize = true };
        private readonly AntdUI.Label _aiTestStatus = new() { AutoSize = true, ForeColor = Color.DimGray };
        private readonly AntdUI.Input _baseUrl = new() { Dock = DockStyle.Fill };
        private readonly AntdUI.Input _apiKey = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, PlaceholderText = "留空则保留已保存的密钥" };
        private readonly AntdUI.Label _apiKeyStatus = new() { AutoSize = true, ForeColor = Color.DimGray };
        private readonly AntdUI.Checkbox _dynamicRefresh = new() { Text = "游戏中自动刷新建议", AutoSize = true };
        private readonly AntdUI.InputNumber _dynamicSeconds = new() { Minimum = 15, Maximum = 600, Width = 100 };
        private readonly AntdUI.InputNumber _aiMinimumSeconds = new() { Minimum = 8, Maximum = 300, Width = 80 };
        private readonly AntdUI.InputNumber _aiBudget = new() { Minimum = 1, Maximum = 200, Width = 80 };
        private readonly AntdUI.Checkbox _showPopup = new() { Text = "建议刷新后弹出提醒", AutoSize = true };
        private readonly AntdUI.Checkbox _overlayEnabled = new() { Text = "游戏内显示建议浮窗", AutoSize = true };
        private readonly AntdUI.Select _overlayPosition = new() { List = true, DropDownArrow = true, Width = 150 };
        private readonly AntdUI.InputNumber _overlayOffsetX = new() { Minimum = -600, Maximum = 600, Width = 80 };
        private readonly AntdUI.InputNumber _overlayOffsetY = new() { Minimum = -600, Maximum = 600, Width = 80 };
        private readonly AntdUI.InputNumber _overlayDuration = new() { Minimum = 3, Maximum = 30, Width = 80 };
        private bool _clearAiKey;

        private readonly Dictionary<FlowLayoutPanel, int> _previewRevisions = new();

        /// <summary>初始化 SettingForm 的实例状态。</summary>
        public SettingForm() : this(
            AppCompositionRoot.GameClientLauncher,
            AppCompositionRoot.ApplicationSettingsStore,
            AppCompositionRoot.SettingsSecretProtector)
        {
        }

        /// <summary>设置页通过应用端口读写本地配置与保护敏感字段。</summary>
        internal SettingForm(
            IGameClientLauncher gameClientLauncher,
            IApplicationSettingsStore settingsStore,
            ISettingsSecretProtector settingsSecretProtector,
            LOL_GameAssistant.Application.ClientFeatures.IClientFeatureService? clientFeatures = null,
            ITclsAccountStore? tclsAccounts = null,
            Func<Task<GameShoutSendResult>>? calibrateGameChatWidth = null,
            LOL_GameAssistant.Application.ClientFeatures.IPenguPluginService? penguPlugin = null)
        {
            _gameClientLauncher = gameClientLauncher;
            _penguPlugin = penguPlugin ?? AppCompositionRoot.PenguPlugin;
            _settingsStore = settingsStore;
            _settingsSecretProtector = settingsSecretProtector;
            _calibrateGameChatWidth = calibrateGameChatWidth ?? (() =>
                Program.GameMain?.TestGameChatWidthAsync() ?? Task.FromResult(new GameShoutSendResult(false, "当前没有可校准的游戏窗口。")));
            _tclsAccountStore = tclsAccounts ?? AppCompositionRoot.TclsAccounts;
            _matchFeatures = clientFeatures ?? AppCompositionRoot.ClientFeatureService;
            InitializeComponent();
            WindowLayout.ConfigureDpi(this);
            _config = new AssistantSettings();
            // Populate choices before settings hydration, even when their page is not built yet.
            _performanceMode.Items.Add(new AntdUI.SegmentedItem { Text = UiLanguage.T("节能模式") });
            _performanceMode.Items.Add(new AntdUI.SegmentedItem { Text = UiLanguage.T("高性能模式") });
            BindModeAutoSave(_performanceMode, s => s.HighPerformanceEnabled,
                (s, high) => s.HighPerformanceEnabled = high, RefreshPerformanceText);
            _ratingMode.Items.Add(new AntdUI.SegmentedItem { Text = UiLanguage.T("综合评分") });
            _ratingMode.Items.Add(new AntdUI.SegmentedItem { Text = UiLanguage.T("传统 KDA") });
            BindModeAutoSave(_ratingMode, s => s.UseTraditionalKdaRating,
                (s, traditional) => s.UseTraditionalKdaRating = traditional, RefreshRatingText);
            _themeMode.Items.AddRange(new object[] { "跟随系统", "浅色", "深色" });
            _languageMode.Items.AddRange(new object[] { "简体中文", "English", "繁體中文" });
            _provider.Items.AddRange(Enum.GetValues<LOL_GameAssistant.Domain.Settings.AiProvider>().Cast<object>().ToArray());
            _overlayPosition.Items.AddRange(new object[] { "左下", "左上", "右下", "右上", "屏幕中央" });
            foreach (var caption in BattleLayoutCaptions)
                _battleOverlayLayout.Items.Add(new AntdUI.SegmentedItem { Text = UiLanguage.T(caption) });
            _battleOverlayLayout.AccessibleName = UiLanguage.T("显示样式：");
            RefreshBenchDockOptions();
            _featureTip.Popup += (_, e) => _activeFeatureTipControl = e.AssociatedControl;
            toolTip1.Popup += (_, e) => _activeDesignerTipControl = e.AssociatedControl;
            VisibleChanged += (_, _) => { if (!Visible) HideSettingTips(); };
            MouseLeave += (_, _) => HideSettingTips();
            AttachCommonSegmentTips();
            InitializeSegmentedSettings();
            BindBooleanAutoSave();
            ConfigureInteractiveControls(this);
            DpiChangedAfterParent += (_, _) => ConfigureInteractiveControls(this);
            Disposed += (_, _) => { _lifetime.Dispose(); toolTip1.Dispose(); _featureTip.Dispose(); };
        }

        /// <summary>加载设置页配置并同步到各设置区域。</summary>
        private async void SettingForm_Load(object sender, EventArgs e)
        {
            if (UiDesignMode.IsActive(this)) return;
            await LoadCachedSettings();
            if (IsDisposed) return;
            await LoadBase();
            if (IsDisposed) return;
            _isLoading = false;
            RefreshFeatureSwitchboard();
            ApplySideEffects(_config);

            // 自动启动由 GameMain 的启动生命周期统一执行，避免依赖用户是否打开“设置”标签。
        }

        #region 本地缓存

        /// <summary>读取当前缓存的设置数据。</summary>
        private async Task LoadCachedSettings()
        {
            _isLoading = true;
            _config = _settingsStore.Load();

            label_cache_status.Text = $"缓存文件: {_settingsStore.GetStoragePath()}";

            swi_open.Checked = _config.AutoMatch;
            swi_gametrue.Checked = _config.AutoAccept;
            LoadMatchToolsSettings();
            swi_jyyx.Checked = _config.AutoBan;
            swi_xyx.Checked = _config.AutoPick;
            _autoSwapAramBench.Checked = _config.AutoSwapAramBench;
            swi_tray.Checked = _config.MinimizeToTray;
            swi_auto_refresh.Checked = _config.AutoRefresh;
            input_auto_refresh.Value = _config.AutoRefreshIntervalSeconds;
            swi_notify_end.Checked = _config.NotifyOnGameEnd;
            swi_startup.Checked = _config.LaunchOnStartup;

            inputCheckInterval.Value = _config.CheckIntervalSeconds;
            LoadExtendedSettings();

            if (select_resolution.Items.Count == 0)
                select_resolution.Items.AddRange(WindowLayout.ResolutionPresets);

            int resIndex = Array.IndexOf(WindowLayout.ResolutionPresets, _config.Resolution);
            if (resIndex >= 0)
                select_resolution.SelectedIndex = resIndex;

            if (_autoSaveEventsBound) return;
            _autoSaveEventsBound = true;
            // 每个实例只注册一次；初次填值由 _isLoading 抑制。
            input_auto_refresh.ValueChanged += (_, _) => PersistValue(settings => settings.AutoRefreshIntervalSeconds = (int)input_auto_refresh.Value);
            inputCheckInterval.ValueChanged += (_, _) => PersistValue(settings => settings.CheckIntervalSeconds = (int)inputCheckInterval.Value);
            setting_select_jyx.SelectedValueChanged += (_, _) =>
            {
                PersistValue(settings => settings.BanChampions = GetSelectedTexts(setting_select_jyx));
                _ = UpdateBanPreviewAsync();
            };
            setting_select_xyx.SelectedValueChanged += (_, _) =>
            {
                PersistValue(settings => settings.PickChampions = GetSelectedTexts(setting_select_xyx));
                _ = UpdatePickPreviewAsync();
            };
            _aramBenchPriority.SelectedValueChanged += (_, _) => PersistValue(settings =>
                settings.AramBenchPriorityChampions = GetSelectedTexts(_aramBenchPriority));
        }

        /// <summary>
        /// 将需要立即生效的设置同步到系统或其它模块。
        /// </summary>
        private static void ApplySideEffects(AssistantSettings config, bool applyStartup = true)
        {
            AntdUI.Config.Animation = config.AntdUiAnimationsEnabled;
            if (applyStartup) ApplyStartupSetting(config.LaunchOnStartup);
            GameMain? main = Program.GameMain;
            if (main is null || main.IsDisposed) return;

            main.ApplyWindowSettings(config);
        }

        /// <summary>读取扩展设置并同步到相应控件。</summary>
        private void LoadExtendedSettings()
        {
            _config.Normalize();
            _clientPath.Text = _gameClientLauncher.NormalizeConfiguredDirectory(_config.GameClientPath);
            _autoLaunchClient.Checked = _config.AutoLaunchGameClient;
            _tclsAutoLogin.Checked = _config.TclsAutoLoginEnabled;
            RefreshTclsAccounts(_config.TclsSelectedAccountId);
            _opacity.Value = _config.WindowOpacityPercent;
            _antdUiAnimations.Checked = _config.AntdUiAnimationsEnabled;
            _performanceMode.SelectIndex = _config.HighPerformanceEnabled ? 1 : 0;
            RefreshPerformanceText();
            _themeMode.SelectedIndex = _config.ThemeMode switch { "Light" => 1, "Dark" => 2, _ => 0 };
            SyncWallpaperControls();
            _languageMode.SelectedIndex = _config.LanguageMode switch { "en-US" => 1, "zh-TW" => 2, _ => 0 };
            Keys holdKey = WindowHoldController.ParseKey(_config.HoldToTopHotkey);
            _hotkey.Tag = holdKey;
            _hotkey.Text = WindowHoldController.DescribeKey(holdKey);
            _battleOverlayEnabled.Checked = _config.BattleOverlayEnabled;
            _battleOverlayLayout.SelectIndex = (int)_config.BattleOverlayLayout;
            Keys overlayKey = WindowHoldController.TryParseGameHotkey(_config.BattleOverlayHotkey, out Keys parsedOverlay) ? parsedOverlay : Keys.Oem3;
            _battleOverlayHotkey.Tag = overlayKey;
            _battleOverlayHotkey.Text = overlayKey == Keys.Oem3 ? "·" : WindowHoldController.FormatGameHotkey(overlayKey);
            _onlyLeagueFocused.Checked = _config.HoldToTopOnlyWhenLeagueFocused;
            _quickShoutForm?.LoadSettings(_config);

            CloudAiSettings ai = _config.Ai;
            _recommendationEnabled.Checked = ai.RecommendationEnabled;
            _opggBuildAssistantEnabled.Checked = _config.OpggBuildAssistantEnabled;
            _autoApplyRuneBuild.Checked = _config.AutoApplyRuneBuild;
            _mayhemOverlayEnabled.Checked = _config.MayhemOverlayEnabled;
            _mayhemAutoScan.Checked = _config.MayhemAutoScanEnabled;
            _champSelectCompanionEnabled.Checked = _config.ChampSelectCompanionEnabled;
            _champSelectRuneButtonEnabled.Checked = _config.ChampSelectRuneButtonEnabled;
            _champSelectTeamHoverEnabled.Checked = _config.ChampSelectTeamHoverEnabled;
            _champSelectBenchEnhanced.Checked = _config.ChampSelectBenchEnhanced;
            _champSelectBenchPriorityHighlight.Checked = _config.ChampSelectBenchPriorityHighlight;
            _champSelectCompanionFallbackEnabled.Checked = _config.ChampSelectCompanionFallbackEnabled;
            SyncBenchDock(_config);
            _enemyJungleRouteEnabled.Checked = _config.EnemyJungleRouteEnabled;
            _enemyJungleRouteHotkey.Text = _config.EnemyJungleRouteHotkey;
            _champSelectKdaAnnouncementEnabled.Checked = _config.ChampSelectKdaAnnouncementEnabled;
            _gameKdaAnnouncementEnabled.Checked = _config.GameKdaAnnouncementEnabled;
            _gameKdaOnePlayerPerLine.Checked = _config.GameKdaOnePlayerPerLine;
            _gameKdaPremadeAnnouncementEnabled.Checked = _config.GameKdaPremadeAnnouncementEnabled;
            _ratingMode.SelectIndex = _config.UseTraditionalKdaRating ? 1 : 0;
            RefreshRatingText();
            _ratingMinimumGames.Value = Math.Clamp(_config.RecentPerformanceMinimumGames, 1, 50);
            _champSelectKdaAnnouncementTemplate.Text = _config.ChampSelectKdaAnnouncementTemplate;
            _provider.SelectedValue = ai.Provider;
            if (_provider.SelectedIndex < 0) _provider.SelectedValue = LOL_GameAssistant.Domain.Settings.AiProvider.OpenAI;
            _model.Text = ai.Model;
            _baseUrl.Text = ai.GetBaseUrl();
            _dynamicRefresh.Checked = ai.DynamicRefreshEnabled;
            _dynamicSeconds.Value = ai.DynamicRefreshSeconds;
            _aiMinimumSeconds.Value = ai.MinimumRequestSeconds;
            _aiBudget.Value = ai.MatchRequestBudget;
            SyncRecommendationReminder(ai);
            _overlayPosition.SelectedIndex = OverlayPositionToIndex(ai.RecommendationOverlayPosition);
            _overlayOffsetX.Value = ai.RecommendationOverlayOffsetX;
            _overlayOffsetY.Value = ai.RecommendationOverlayOffsetY;
            _overlayDuration.Value = ai.RecommendationOverlayDurationSeconds;
            _apiKeyStatus.Text = string.IsNullOrWhiteSpace(ai.EncryptedApiKey) ? "未保存" : "已加密保存在当前 Windows 用户下";
            RefreshFeatureSwitchboard();
        }

        #endregion 本地缓存

        #region 外部调用

        /// <summary>
        /// 是否启用自动禁用英雄
        /// </summary>
        public bool IsAutoBanEnabled => swi_jyyx.Checked;

        /// <summary>
        /// 是否启用自动选用英雄
        /// </summary>
        public bool IsAutoPickEnabled => swi_xyx.Checked;

        /// <summary>
        /// 是否启用最小化到系统托盘
        /// </summary>
        public bool IsMinimizeToTray => swi_tray.Checked;

        /// <summary>
        /// 是否启用对局数据自动刷新。
        /// </summary>
        public bool IsAutoRefreshEnabled => swi_auto_refresh.Checked;

        /// <summary>
        /// 对局数据自动刷新间隔（秒）。
        /// </summary>
        public int AutoRefreshIntervalSeconds => Math.Max(10, (int)input_auto_refresh.Value);

        /// <summary>
        /// 获取设置中选定的禁用英雄ID列表
        /// </summary>
        public List<int> GetBanChampionIds()
        {
            return ResolveChampionIds(_config.BanChampions);
        }

        /// <summary>
        /// 获取设置中选定的选用英雄ID列表
        /// </summary>
        public List<int> GetPickChampionIds()
        {
            return ResolveChampionIds(_config.PickChampions);
        }

        #endregion 外部调用
    }
}
