using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Coaching;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;
using LOL_GameAssistant.Infrastructure.Skins;
using GameFlowPhase = LOL_GameAssistant.Domain.LeagueClient.GameFlowPhase;

namespace LOL_GameAssistant
{
    /// <summary>主窗口：管理页面切换、客户端阶段事件、托盘和自动操作。</summary>
    public partial class GameMain : BorderlessAntdWindow
    {
        internal WallpaperPainter Wallpaper { get; }
        public readonly InfoMsgForm infoMsg = new InfoMsgForm();
        public readonly HomeForm home;
        public readonly LiveGameForm liveGameForm;
        private readonly LivePageServices _live;
        private readonly ShellServices _shell;
        private readonly MatchServices _match;
        private BattleQueryForm? _battleQueryForm;

        public BattleQueryForm battleQueryForm => _battleQueryForm is { IsDisposed: false }
            ? _battleQueryForm : _battleQueryForm = CreateBattleQueryPage();

        public readonly CoachForm coachForm = new CoachForm();
        private readonly SettingsCoordinator _settingsChanges = new();
        private readonly OverlayManager _overlays = new();
        private readonly GameLifecycleManager _lifecycle = new();
        private readonly BackgroundTaskScheduler _work = new(error => RuntimeDiagnostics.WriteException(error));
        private readonly CancellationTokenSource _windowLifetime = new();
        private DiagnosticsForm? _diagnosticsForm;

        public DiagnosticsForm diagnosticsForm => _diagnosticsForm is { IsDisposed: false }
            ? _diagnosticsForm : _diagnosticsForm = new DiagnosticsForm();

        // Startup behavior reads the settings store directly; the editor is built on demand.
        private SettingForm? _settingForm;

        public SettingForm settingForm => _settingForm is { IsDisposed: false }
            ? _settingForm : _settingForm = new SettingForm();

        private readonly ILeagueClientEventStream _eventStream;
        private readonly ILobbyService _lobbyService;
        private readonly IChampionSelectService _championSelectService;
        private readonly IClientFeatureService _clientFeatureService;
        private readonly IApplicationSettingsStore _settingsStore;
        private readonly IGameClientLauncher _gameClientLauncher;
        private readonly IRecommendationCoordinator _recommendationCoordinator;
        private readonly LeagueClientConnectionMonitor _connectionMonitor;
        private NotifyIcon? _trayIcon;
        private Image? _headerIconImage;
        private bool _autoActionStartedForChampSelect;
        private CancellationTokenSource? _autoAcceptCts;
        private DateTimeOffset _lastAramBenchPoll;
        private DateTimeOffset _lastAramBenchSwapAttempt;
        private string _lastAramBenchSwapKey = "";
        private readonly PostGameCoordinator _postGame;
        private bool _readyCheckDeclinedByUser;
        private bool _restoringFromTray;
        private bool _startupCompleted;
        private readonly System.Windows.Forms.Timer _pageRefresh = new() { Interval = 100 };
        private readonly WindowHoldController _windowHoldController;
        private readonly QuickMessageSenderController _quickMessageController;
        private bool _autoClientLaunchAttempted;
        private bool? _lastAntdDarkMode;
        private bool _connectionLost;
        private DateTimeOffset _lastAutoMatchAttempt = DateTimeOffset.MinValue;

        /// <summary>
        /// 游戏状态枚举
        /// </summary>
        public GameFlowPhase gameFlowPhase => _lifecycle.Phase;
        internal CancellationToken PhaseToken => _lifecycle.Token;
        internal bool HighPerformanceEnabled { get; private set; }
        internal string RuntimeSummary => $"{(HighPerformanceEnabled ? "高性能" : "节能")} · {PerformanceManager.Mode(gameFlowPhase, IsLiveGamePageVisible)} · 阶段版本 {GameFlowRevision} · {_work.Summary}";

        /// <summary>
        /// 当前是否停留在“对局”标签页。
        /// </summary>
        private const int LiveGameTabIndex = 1;

        private const int BattleQueryTabIndex = 2;
        private const int CoachTabIndex = 5;
        private readonly AntdUI.TabPage _coachTab;
        private readonly AntdUI.TabPage _skinTab;
        private readonly AntdUI.TabPage _loungeTab;
        private readonly Infrastructure.Lounge.LoungeClient _lounge;
        private readonly Infrastructure.Companion.CompanionClient _companion;
        private CompanionForm? _companionForm;
        private LoungeForm? _loungeView;
        private int _loungeCaptionPending;
        private readonly System.Windows.Forms.Timer _loungeOnlineTimer = new() { Interval = 10000 };
        private readonly SkinToolsForm _skinTools;

        /// <summary>判断用户当前是否停留在对局页面。</summary>
        public bool IsLiveGamePageVisible => Visible && WindowState != FormWindowState.Minimized && IsLiveGameTabActive &&
            (gameFlowPhase != GameFlowPhase.InProgress || !WindowHoldController.TryGetForegroundGameBounds(out _));
        public bool IsLiveGameTabActive => tabs1.SelectedIndex == LiveGameTabIndex;

        /// <summary>按当前输入方式将一条快捷喊话发送到游戏聊天。</summary>
        public Task<GameShoutSendResult> SendQuickShoutToGameAsync(string phrase, bool sendToAll,
            bool useClipboard, bool perCharacter, int minimumIntervalSeconds) =>
            _quickMessageController.SendSelectedToGameAsync(phrase, sendToAll,
                useClipboard, perCharacter, minimumIntervalSeconds,
                _settingsStore.Load().QuickShoutTypingDelayMilliseconds);

        /// <summary>按配置的间隔逐条发送快捷喊话，避免连续输入互相覆盖。</summary>
        public Task<GameShoutSendResult> SendQuickShoutBatchToGameAsync(IReadOnlyList<string> phrases,
            bool sendToAll, bool useClipboard, bool perCharacter, int minimumIntervalSeconds) =>
            _quickMessageController.SendSelectedBatchToGameAsync(phrases, sendToAll,
                useClipboard, perCharacter, minimumIntervalSeconds,
                _settingsStore.Load().QuickShoutTypingDelayMilliseconds);

        /// <summary>测试游戏聊天框是否能被快捷键打开。</summary>
        public Task<GameShoutSendResult> TestGameChatOpenAsync() =>
            _quickMessageController.TestChatOpenAsync();

        private readonly Infrastructure.GameData.GameChatWidthCalibrator _chatWidthCalibrator;

        public Task<GameShoutSendResult> TestGameChatWidthAsync()
        {
            var settings = _settingsStore.Load();
            return _chatWidthCalibrator.CalibrateAsync((probe, recognize) => _quickMessageController.SendBatchToGameAsync(
                [probe],
                settings.QuickShoutSendToAll, settings.QuickShoutUseClipboard,
                settings.QuickMessageSendIntervalSeconds, description: "聊天宽度标尺", fastBatch: true, afterSend: recognize));
        }

        /// <summary>将逐人 KDA 测评消息交给游戏聊天发送器。</summary>
        public Task<GameShoutSendResult> SendGameKdaAnnouncementAsync(
            IReadOnlyList<string> messages, AssistantSettings settings, bool requireForeground = false,
            CancellationToken cancellationToken = default) =>
            _quickMessageController.SendBatchToGameAsync(messages,
                settings.QuickShoutSendToAll, settings.QuickShoutUseClipboard,
                settings.QuickMessageSendIntervalSeconds, requireForeground, fastBatch: true,
                typingDelayMilliseconds: settings.QuickShoutTypingDelayMilliseconds, cancellationToken: cancellationToken);

        /// <summary>注册快捷喊话热键，并将热键动作分派到对应的发送流程。</summary>
        public void ConfigureQuickShoutHotkeys(AssistantSettings config) =>
            _windowHoldController.ConfigureQuickShoutHotkeys(config,
                action => _ = action switch
                {
                    QuickShoutHotkeyAction.SkinPrevious or QuickShoutHotkeyAction.SkinNext or QuickShoutHotkeyAction.SkinPicker => ApplySkinHotkeyAsync(action),
                    >= QuickShoutHotkeyAction.Player1 and <= QuickShoutHotkeyAction.Player10 => liveGameForm.SendGameKdaManuallyAsync((int)action - 100),
                    QuickShoutHotkeyAction.GameKda => liveGameForm.SendGameKdaManuallyAsync(),
                    QuickShoutHotkeyAction.EnemyJungleRoute => ToggleEnemyJungleRouteAsync(),
                    QuickShoutHotkeyAction.SelectedBatch => settingForm.SendSelectedQuickShoutToGameAsync(),
                    _ => settingForm.SendRandomQuickShoutToGameAsync(action == QuickShoutHotkeyAction.RandomCustom)
                });

        private Task ApplySkinHotkeyAsync(QuickShoutHotkeyAction action) =>
            gameFlowPhase == GameFlowPhase.InProgress ? _skinTools.ApplyHotkeyAsync(action) : Task.CompletedTask;

        /// <summary>录制新热键时暂停已有窗口热键，避免录制按键触发旧动作。</summary>
        public void SetWindowHotkeyCapturePaused(bool paused) =>
            _windowHoldController.SetCapturePaused(paused);

        /// <summary>处理当前窗口关注的原生消息，其余消息继续交给基类。</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WindowHoldController.HotkeyMessage &&
                _windowHoldController?.HandleHotkey(m.WParam) == true)
                return;
            base.WndProc(ref m);
        }

        /// <summary>
        /// 切换到“战绩查询”标签页（供其他界面点击玩家头像跳转使用）。
        /// </summary>
        public void ShowBattleQueryPage()
        {
            if (tabs1.SelectedIndex != BattleQueryTabIndex)
            {
                tabs1.SelectedIndex = BattleQueryTabIndex;
            }
        }

        public void ShowCoachPage() => tabs1.SelectedIndex = CoachTabIndex;

        internal Infrastructure.Lounge.LoungeClient LoungePreferences => _lounge;

        internal bool ManagedSkinEnabled => _skinTools.ManagementEnabled;

        internal Task SetManagedSkinEnabledAsync(bool enabled, CancellationToken token) =>
            _skinTools.SetManagementEnabledAsync(enabled, token);

        internal Task SetRangeFeatureAsync(string feature, bool enabled) =>
            _skinTools.SetRangeFeatureAsync(feature, enabled);

        internal Task SetCameraEnabledAsync(bool enabled) =>
            _skinTools.SetCameraEnabledAsync(enabled);

        internal void ShowSkinManagementPage(int section)
        {
            tabs1.SelectedIndex = tabs1.Pages.IndexOf(_skinTab);
            _skinTools.ShowManagementPage(section);
        }

        public void ShowLoungePage() => tabs1.SelectedIndex = tabs1.Pages.IndexOf(_loungeTab);

        internal void ShowCompanion()
        {
            if (_companionForm is not { IsDisposed: false })
            {
                _companionForm = new CompanionForm(_companion);
                _companionForm.Show(this);
            }
            else _companionForm.Activate();
        }

        public void ShowSettingsPage() => tabs1.SelectedIndex = tabs1.Pages.IndexOf(tabPage5);

        /// <summary>初始化 GameMain 的实例状态。</summary>
        public GameMain() : this(
            AppCompositionRoot.LeagueClientEventStream,
            AppCompositionRoot.LobbyService,
            AppCompositionRoot.ChampionSelectService,
            AppCompositionRoot.ClientFeatureService,
            AppCompositionRoot.ApplicationSettingsStore,
            AppCompositionRoot.GameClientLauncher,
            AppCompositionRoot.RecommendationCoordinator)
        {
        }

        /// <summary>主窗体仅接收连接与大厅应用端口，认证细节保留在基础设施层。</summary>
        internal GameMain(
            ILeagueClientEventStream eventStream,
            ILobbyService lobbyService,
            IChampionSelectService championSelectService,
            IClientFeatureService clientFeatureService,
            IApplicationSettingsStore settingsStore,
            IGameClientLauncher gameClientLauncher,
            IRecommendationCoordinator recommendationCoordinator,
            LivePageServices? live = null, ShellServices? shell = null, MatchServices? match = null)
        {
            _live = live ?? LivePageServices.Default;
            _shell = shell ?? ShellServices.Default;
            _match = match ?? MatchServices.Default;
            _lounge = _shell.CreateLoungeClient();
            (long Revision, GameFlowPhase Phase) CurrentFlow() => (GameFlowRevision, gameFlowPhase);
            var mayhem = new Infrastructure.Companion.CompanionMayhemReader(
                lobbyService, championSelectService, _match.PlayerProfileService, _match.ChampionCatalog,
                _match.OpggBuildApplyService, _live.GameAssetService, AppCompositionRoot.AugmentReview,
                () => _lifecycle.Session);
            _companion = new(new(_live.LiveClientGameStateService, CurrentFlow, mayhem),
                AppCompositionRoot.CreateCompanionMatches(lobbyService, clientFeatureService,
                    CurrentFlow, BeforeCompanionMatchAsync),
                ReadCompanionSkinsAsync, ApplyCompanionSkinAsync);
            _chatWidthCalibrator = new(settingsStore);
            _roster = new(lobbyService);
            liveGameForm = new(lobbyService, _match.PlayerProfileService, championSelectService, settings: settingsStore,
                services: _live, roster: _roster);
            home = new HomeForm(infoMsg);
            _eventStream = eventStream;
            _connectionMonitor = new LeagueClientConnectionMonitor(eventStream, RuntimeDiagnostics.WriteException);
            _lobbyService = lobbyService;
            _championSelectService = championSelectService;
            _clientFeatureService = clientFeatureService;
            _settingsStore = settingsStore;
            _postGame = new(_live.Automation, settingsStore, NotifyGameEnded, AddInfoMessage, e => RuntimeDiagnostics.WriteException(e));
            _gameClientLauncher = gameClientLauncher;
            _recommendationCoordinator = recommendationCoordinator;
            InitializeComponent();
            Text = RuntimeIdentity.DisplayName;
            HeadContent.Text = RuntimeIdentity.DisplayName;
            Wallpaper = new WallpaperPainter(new WallpaperFiles(_settingsStore.GetStoragePath()),
                useGlass: !SystemInformation.HighContrast);
            Wallpaper.Attach(this, glass: !UiTheme.Palette.IsDark);
            PoroShopExchangeCoordinator.For(_clientFeatureService).Changed += PoroShopExchangeChanged;
            AntdWindowChrome.Configure(this);
            Icon = AppIcon.Shared;
            // ShowInTaskbar 仅设置窗口样式；无边框窗口还需在显示后可靠登记到 Shell。
            _ = new TaskbarWindowRegistration(this);
            _headerIconImage = AppIcon.Shared.ToBitmap();
            HeadContent.Icon = _headerIconImage;
            gameFlowPhaseName.Text = gameFlowPhase.GetChineseName();
            gameFlowPhaseName.AutoEllipsis = true;
            UpdateBadge.AddToHeader(HeadContent);
            HeadContent.ClientSizeChanged += (_, _) => LayoutHeader();
            HeadContent.DpiChangedAfterParent += (_, _) => LayoutHeader();
            LayoutHeader();
            tabs1.Pages.Remove(tabPageFriends);
            tabs1.Controls.Remove(tabPageFriends);
            tabs1.Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold);
            tabs1.TypExceed = AntdUI.TabTypExceed.LR;
            _coachTab = new AntdUI.TabPage { Text = "智能建议", Dock = DockStyle.Fill };
            _skinTab = new AntdUI.TabPage { Text = "高级功能", Dock = DockStyle.Fill };
            _skinTools = new SkinToolsForm(_shell.SkinCoreService, _settingsStore, engines: _shell.SkinEngines);
            _skinTab.Controls.Add(_skinTools);
            tabs1.Controls.Add(_coachTab);
            tabs1.Pages.Add(_coachTab);
            tabs1.Controls.Add(_skinTab);
            tabs1.Pages.Add(_skinTab);
            ConfigureDownloadCenter();
            _loungeTab = new AntdUI.TabPage { Text = "lol休息室", Name = "tabPageLounge", Dock = DockStyle.Fill };
            _loungeOnlineTimer.Tick += async (_, _) => await _lounge.RefreshOnlineMembersAsync();
            tabs1.Controls.Add(_loungeTab);
            tabs1.Pages.Add(_loungeTab);
            tabs1.Pages.Add(tabPage4);
            tabs1.ClientSizeChanged += (_, _) => LayoutNavigation();
            tabs1.DpiChangedAfterParent += (_, _) => LayoutNavigation();
            LayoutNavigation();
            ConfigureLiveLayoutSelector();
            _windowHoldController = new WindowHoldController(this);
            _windowHoldController.ConfigureBattleOverlay(
                () => gameFlowPhase == GameFlowPhase.InProgress,
                ShowBattleOverlay,
                _overlays.HideBattle);
            _quickMessageController = new QuickMessageSenderController(this);
            _skinTools.HotkeySettingsChanged += () => ConfigureQuickShoutHotkeys(_settingsStore.Load());
            UiTheme.Changed += UiThemeChanged;
            UiLanguage.Changed += UiLanguageChanged;
            _eventStream.EventReceived += LeagueClientEventReceived;
            _eventStream.ErrorOccurred += WebSocketError;
            _eventStream.ConnectionChanged += WebSocketChange;
            _eventStream.Reconnecting += WebSocketReconnecting;
            Disposed += (_, _) =>
            {
                _work.Dispose();
                _lifecycle.Dispose();
                _overlays.Dispose();
                Wallpaper.Dispose();
                PoroShopExchangeCoordinator.For(_clientFeatureService).Changed -= PoroShopExchangeChanged;
                // These may have been created by a shortcut before their tab was opened.
                _battleQueryForm?.Dispose();
                _diagnosticsForm?.Dispose();
                _settingForm?.Dispose();
                _companion.Dispose();
                _lounge.Dispose();
                _pageRefresh.Dispose();
                _loungeOnlineTimer.Dispose();
                _jungleRoute?.Dispose();
                _windowLifetime.Cancel();
            };
        }

        /// <summary>应用设置页中的透明度和“按住置顶”快捷键。</summary>
        public void ApplyWindowSettings(AssistantSettings config)
        {
            SettingsChange changes = _settingsChanges.Observe(config);
            bool performanceChanged = changes.HasFlag(SettingsChange.Performance);
            if (performanceChanged)
            {
                HighPerformanceEnabled = config.HighPerformanceEnabled;
                AppCompositionRoot.ConfigurePerformanceCaches(HighPerformanceEnabled);
                _skinTools.ConfigurePosterPrefetch(HighPerformanceEnabled);
                _battleQueryForm?.NotifyPerformanceChanged(HighPerformanceEnabled);
                foreach (var host in _releasablePages) host.SetIdleRelease(!HighPerformanceEnabled);
                if (_startupCompleted)
                {
                    UpdatePageActivity();
                    ScheduleResourceMaintenance();
                }
            }
            if (changes.HasFlag(SettingsChange.Input))
            {
                ApplyJungleRouteSetting(config.EnemyJungleRouteEnabled);
                _windowHoldController.Apply(config);
                ConfigureQuickShoutHotkeys(config);
            }
            if (performanceChanged || changes.HasFlag(SettingsChange.Overlays)) _overlays.Apply(gameFlowPhase, config);
            if (changes.HasFlag(SettingsChange.Overlays) && _settingForm is { IsDisposed: false })
                _settingForm.SyncBenchDock(config);
            if (changes.HasFlag(SettingsChange.Refresh))
                liveGameForm.ConfigureAutoRefresh(config.AutoRefresh, config.AutoRefreshIntervalSeconds);
            if (_startupCompleted && changes.HasFlag(SettingsChange.Rating))
            {
                liveGameForm.RefreshPerformanceRatings();
                _overlays.RefreshPerformanceRatings();
                foreach (var detail in System.Windows.Forms.Application.OpenForms.OfType<MatchDetailForm>().ToArray())
                    if (!detail.IsDisposed) detail.RefreshPerformanceRating();
                RefreshHistoryRatings(this);
            }
            if (_startupCompleted && (performanceChanged || changes.HasFlag(SettingsChange.Announcements)))
            {
                if (changes.HasFlag(SettingsChange.Announcements)) liveGameForm.RefreshKdaAnnouncements();
                RefreshRosterDemand();
            }
            if (changes.HasFlag(SettingsChange.Recommendations)) ApplyRecommendationSettings(config);
            if (performanceChanged || changes.HasFlag(SettingsChange.Builds)) coachForm.RefreshOpggAvailability();
            if (!changes.HasFlag(SettingsChange.Appearance)) return;
            Wallpaper.Apply(config);
            UiTheme.SetMode(config.ThemeMode);
            UiLanguage.SetMode(config.LanguageMode);
            _settingForm?.ApplyLanguage();
            foreach (AboutForm about in tab4_grid1.Controls.OfType<DeferredPageHost>()
                .SelectMany(host => host.Controls.OfType<AboutForm>())) about.ApplyLanguage();
            ApplyTheme();
        }

        private static void RefreshHistoryRatings(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child.IsDisposed) continue;
                if (child is RecordForm card) card.RefreshPerformanceRating();
                else if (child.HasChildren) RefreshHistoryRatings(child);
            }
        }

        /// <summary>响应主题变化，更新当前界面的颜色和绘制配置。</summary>
        private void UiThemeChanged(object? sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(ApplyTheme);
            else ApplyTheme();
        }

        /// <summary>响应语言切换，刷新界面文本和相关状态提示。</summary>
        private void UiLanguageChanged(object? sender, EventArgs e)
        {
            if (_trayIcon != null) _trayIcon.Text = UiLanguage.T("sc助手 运行中").Replace("sc助手", RuntimeIdentity.DisplayName);
            LayoutNavigation();
        }

        private void LayoutHeader()
        {
            if (HeadContent.ClientSize.Width <= 0 || WindowState == FormWindowState.Minimized) return;
            // 为左侧标题和更新提示、右侧刷新和窗口按钮留出空间。
            int width = Math.Clamp(WindowLayout.LogicalWidth(HeadContent) - 460, 0, 230);
            int pixels = WindowLayout.Px(HeadContent, width);
            if (gameFlowPhaseName.Width != pixels) gameFlowPhaseName.Width = pixels;
        }

        private void LayoutNavigation()
        {
            if (tabs1.ClientSize.Width <= 0 || WindowState == FormWindowState.Minimized) return;
            // 空间不足或英文标题较长时按文字宽度排版，超出部分用页签自带的左右按钮访问。
            const int fullWidth = 112, fullGap = 12;
            bool compact = WindowLayout.LogicalWidth(tabs1) < tabs1.Pages.Count * (fullWidth + 2 * fullGap);
            int? itemSize = compact || UiLanguage.IsEnglish ? null : fullWidth;
            int gap = compact ? 8 : fullGap;
            if (tabs1.ItemSize != itemSize) tabs1.ItemSize = itemSize;
            if (tabs1.Gap != gap) tabs1.Gap = gap;
        }

        /// <summary>Reapply the semantic palette to all pages already attached to the main window.</summary>
        public void ApplyTheme()
        {
            ThemePalette palette = UiTheme.Palette;
            Wallpaper.SetGlass(this, !palette.IsDark);
            // 与参考实现一致：AntdUI 的全局主题和窗口语义色同时更新，避免混用控件出现两套配色。
            if (_lastAntdDarkMode != palette.IsDark)
            {
                AntdUI.Style.Clear();
                if (palette.IsDark)
                {
                    AntdUI.Style.Set(AntdUI.Colour.BgBase, palette.Surface);
                    AntdUI.Style.Set(AntdUI.Colour.BgLayout, palette.Surface);
                    AntdUI.Style.Set(AntdUI.Colour.BgContainer, palette.SurfaceRaised);
                    AntdUI.Style.Set(AntdUI.Colour.BgElevated, palette.SurfaceMuted);
                    AntdUI.Style.Set(AntdUI.Colour.TextBase, palette.TextPrimary);
                    AntdUI.Style.Set(AntdUI.Colour.Text, palette.TextPrimary);
                    AntdUI.Style.Set(AntdUI.Colour.TextSecondary, palette.TextSecondary);
                    AntdUI.Style.Set(AntdUI.Colour.TextTertiary, palette.TextSecondary);
                    AntdUI.Style.Set(AntdUI.Colour.TextQuaternary, palette.TextSecondary);
                    AntdUI.Style.Set(AntdUI.Colour.Fill, palette.SurfaceMuted);
                    AntdUI.Style.Set(AntdUI.Colour.FillSecondary, palette.SurfaceMuted);
                    AntdUI.Style.Set(AntdUI.Colour.FillTertiary, palette.SurfaceMuted);
                    AntdUI.Style.Set(AntdUI.Colour.FillQuaternary, palette.SurfaceMuted);
                    AntdUI.Style.Set(AntdUI.Colour.HoverBg, palette.SurfaceMuted);
                    AntdUI.Style.Set(AntdUI.Colour.BorderColor, palette.Border);
                }
                _lastAntdDarkMode = palette.IsDark;
            }
            AntdUI.Config.IsDark = palette.IsDark;
            btn_theme_toggle.IconSvg = palette.IsDark ? "MoonFilled" : "SunOutlined";
            btn_theme_toggle.AccessibleName = palette.IsDark ? "切换到浅色主题" : "切换到深色主题";
            BackColor = palette.Surface;
            ForeColor = palette.TextPrimary;
            UiTheme.Apply(this);
            if (WallpaperPainter.UsesGlass(this))
            {
                if (tabs1.Style is not AntdUI.Tabs.StyleCard2 navigation)
                {
                    navigation = new AntdUI.Tabs.StyleCard2 { Radius = 16, Gap = 2, Border = 0 };
                    tabs1.Style = navigation;
                    tabs1.Type = AntdUI.TabType.Card2;
                }
                navigation.Fill = Color.Transparent;
                navigation.FillHover = Color.FromArgb(22, palette.Accent);
                navigation.FillActive = Color.FromArgb(222, Color.White);
                tabs1.Fill = palette.TextPrimary;
                tabs1.FillHover = tabs1.FillActive = palette.Accent;
            }
            else if (tabs1.Style is AntdUI.Tabs.StyleCard2)
            {
                tabs1.Fill = tabs1.FillHover = tabs1.FillActive = null;
                tabs1.Style = new AntdUI.Tabs.StyleLine();
                tabs1.Type = AntdUI.TabType.Line;
            }
            Refresh();
        }

        /// <summary>同步建议开关与调度周期；协调器不依赖设置页是否可见。</summary>
        public void ApplyRecommendationSettings(AssistantSettings config) =>
            _recommendationCoordinator.UpdateSettings(config);

        public void OpenAiRecommendationSettings()
        {
            tabs1.SelectedIndex = tabs1.Pages.IndexOf(tabPage5);
            settingForm.ShowAiRecommendationSettings();
        }

        /// <summary>启动主界面并初始化客户端连接、托盘和后台跟踪。</summary>
        public void GameMain_Load(object? sender, EventArgs e)
        {
            if (UiDesignMode.IsActive(this)) return;
            using var startup = new StartupDiagnostics("主窗口 Load");
            // 托盘与窗口事件先挂好：它们不依赖 LCU/网络，
            // 若放在 await 之后，客户端探测卡住时这段时间窗口既没有托盘图标也没有关闭拦截。
            InitializeTray();
            VisibleChanged += (_, _) => { UpdateTrayVisibility(); UpdatePageActivity(); liveGameForm.NotifyRosterActivity(); };
            FormClosing += GameMain_FormClosing;
            Resize += GameMain_Resize;
            Deactivate += (_, _) => liveGameForm.NotifyRosterActivity();
            Activated += (_, _) =>
            {
                liveGameForm.NotifyRosterActivity(resumeArtwork: true);
                if (_startupCompleted && IsLiveGamePageVisible &&
                    (liveGameForm.NeedsVisibleRosterRefresh || gameFlowPhase is GameFlowPhase.GameStart or GameFlowPhase.Reconnect))
                    _ = RefreshVisibleRosterAsync();
            };
            tabs1.SelectedIndexChanged += Tabs1_SelectedIndexChanged;
            _pageRefresh.Tick += RefreshSelectedPage;

            // 设置页并不一定会被用户打开；在主窗体启动时立即恢复已保存的快捷键，
            // 使快捷消息不依赖设置页的 Load 事件才开始注册。
            AssistantSettings startupSettings = _settingsStore.Load();
            MinimumSize = new Size(WindowLayout.Px(this, 620), WindowLayout.Px(this, 360));
            // 极小工作区让内容滚动，标题栏和主导航始终保留在视口内。
            foreach (AntdUI.TabPage page in tabs1.Pages)
            {
                void FitPage() => page.AutoScrollMinSize = new Size(WindowLayout.Px(page, 600), WindowLayout.Px(page, 470));
                page.DpiChangedAfterParent += (_, _) => FitPage();
                FitPage();
            }
            WindowLayout.ApplyMainResolution(this, startupSettings.Resolution, center: true);
            SettingForm.ApplyStartupSetting(startupSettings.LaunchOnStartup);
            using (new StartupDiagnostics("窗口设置与快捷键")) ApplyWindowSettings(startupSettings);
            _recommendationCoordinator.Start(startupSettings);
            _clientVisualInitialization = InitializeClientVisualsAsync(startupSettings);
            // 首页优先；只读页面和设置编辑器首次打开时再创建。
            using (new StartupDiagnostics("挂载页面与后台服务")) LoadAllForm();
            using (new StartupDiagnostics("界面翻译")) UiLanguage.Refresh();
            _ = InitializeLiveGameAsync();
        }

        /// <summary>后台完成首次视觉安装，再按设置启动客户端，使加载入口提前生效。</summary>
        private async Task InitializeClientVisualsAsync(AssistantSettings settings)
        {
            // 安装目录探测不依赖设置页、自动启动开关或视觉组件的下载结果。
            var detection = DetectClientDirectoryAsync(settings.GameClientPath, _windowLifetime.Token);
            try
            {
                bool installed = await Task.Run(() => _shell.PenguFirstRun.EnsureInitializedAsync(_windowLifetime.Token));
                if (installed && !IsDisposed)
                    infoMsg.AddMsg("客户端视觉组件已从 Gitee 安装并启用；已打开的 LOL 客户端需重启后生效。");
            }
            catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                RuntimeDiagnostics.WriteException(error);
                if (!IsDisposed) infoMsg.AddMsg("客户端视觉自动安装失败，下次启动会重试。可在下载中心 → Pengu 视觉组件中从 Gitee 安装：" + error.Message);
            }
            await detection;
            if (!IsDisposed && !_windowLifetime.IsCancellationRequested && settings.AutoLaunchGameClient)
                TryAutoLaunchLeagueClient(_settingsStore.Load());
        }

        private async Task DetectClientDirectoryAsync(string original, CancellationToken token)
        {
            // 明确配置的目录（含旧版 exe）即使暂时不可访问，也不能改为启动或登录别的客户端。
            if (!string.IsNullOrWhiteSpace(original)) return;
            try
            {
                string? detected = await Task.Run(() =>
                {
                    string? directory = _gameClientLauncher.DetectInstallDirectory();
                    if (string.IsNullOrWhiteSpace(directory) || token.IsCancellationRequested) return null;
                    var saved = _settingsStore.Update(current =>
                    {
                        // 探测期间用户可能刚选过目录，仅更新仍与启动时相同的字段。
                        if (current.GameClientPath == original) current.GameClientPath = directory;
                    });
                    return saved.GameClientPath == directory ? directory : null;
                }, token);
                if (detected != null && !token.IsCancellationRequested && !IsDisposed &&
                    _settingForm is { IsDisposed: false } editor)
                    editor.SyncDetectedClientDirectory(original, detected);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                RuntimeDiagnostics.Report("LOL 客户端", "自动检测安装目录失败", error.GetType().Name);
            }
        }

        private void TryAutoLaunchLeagueClient(AssistantSettings settings)
        {
            if (_autoClientLaunchAttempted) return;
            _autoClientLaunchAttempted = true;

            if (!settings.AutoLaunchGameClient) return;

            _ = AutoLaunchLeagueClientAsync(settings.GameClientPath);
        }

        /// <summary>自动匹配不依赖设置编辑器的创建或加载。</summary>
        private async Task TryAutoMatchAsync()
        {
            if (_live.Automation.IsPaused || !_settingsStore.Load().AutoMatch ||
                DateTimeOffset.UtcNow - _lastAutoMatchAttempt < TimeSpan.FromSeconds(10)) return;
            _lastAutoMatchAttempt = DateTimeOffset.UtcNow;
            try { await _lobbyService.StartMatchmakingAsync(); }
            catch (Exception ex)
            {
                RuntimeDiagnostics.WriteException(ex);
                RuntimeDiagnostics.Report("大厅操作", "失败", ex.Message);
            }
        }

        /// <summary>根据配置尝试启动客户端，避免在启动流程中重复发起。</summary>
        private async Task AutoLaunchLeagueClientAsync(string configuredPath)
        {
            try
            {
                GameClientLaunchResult result = await _gameClientLauncher.StartAndVerifyAsync(configuredPath);
                AddInfoMessage($"自动启动 LOL：{result.Message}");
            }
            catch (OperationCanceledException)
            {
                // Application shutdown.
            }
            catch (Exception ex)
            {
                RuntimeDiagnostics.Report("LOL 客户端", "启动失败", ex.Message);
                AddInfoMessage($"自动启动 LOL 失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 切换到“对局”标签页时自动拉取最新对局信息。
        /// </summary>
        private void Tabs1_SelectedIndexChanged(object? sender, EventArgs e)
        {
            UpdatePageActivity();
            liveGameForm.NotifyRosterActivity();
            // 记录切换耗时（覆盖 AntdUI 异步 ShowPage 的重新停靠与布局），用于判断切页成本。
            long switchStarted = Environment.TickCount64;
            int switchIndex = tabs1.SelectedIndex;
            if (RuntimeDiagnostics.Enabled && IsHandleCreated)
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    string page = switchIndex >= 0 && switchIndex < tabs1.Pages.Count
                        ? tabs1.Pages[switchIndex].Text : "?";
                    RuntimeDiagnostics.Report("界面性能 · 切换页面", "完成",
                        $"{page} · 耗时 {(int)(Environment.TickCount64 - switchStarted)} ms");
                }));
            // Let the new page paint first. A quick pass over a tab should not enqueue
            // roster reads, recommendation work or a replay of every player result.
            _pageRefresh.Stop();
            if (switchIndex == LiveGameTabIndex || switchIndex == CoachTabIndex)
                _pageRefresh.Start();
        }

        private void RefreshSelectedPage(object? sender, EventArgs e)
        {
            _pageRefresh.Stop();
            if (IsDisposed || Disposing || !Visible || WindowState == FormWindowState.Minimized) return;
            if (tabs1.SelectedIndex == LiveGameTabIndex)
            {
                if (!IsLiveGamePageVisible) return;
                liveGameForm.NotifyRosterActivity(resumeArtwork: true);
                _ = RefreshVisibleRosterAsync();
            }
            else if (tabs1.SelectedIndex == CoachTabIndex)
            {
                coachForm.RefreshVisibleState();
                _ = coachForm.RefreshRecommendationAsync(manual: false);
            }
        }

        private void UpdatePageActivity()
        {
            if (IsDisposed || Disposing) return;
            // AntdUI 切页时可能只移动控件，不触发 VisibleChanged。
            _skinTools.NotifyPosterActivity();
            coachForm.CancelUnneededBuildPrefetch();
            home.NotifyPageActivity(tabs1.SelectedIndex == 0 && Visible &&
                WindowState != FormWindowState.Minimized, HighPerformanceEnabled);
            UpdateLoungeMessageActivity();
        }

        private void UpdateLoungeMessageActivity()
        {
            if (IsDisposed || Disposing) return;
            bool selected = tabs1.SelectedIndex >= 0 && tabs1.SelectedIndex < tabs1.Pages.Count &&
                tabs1.Pages[tabs1.SelectedIndex] == _loungeTab;
            bool viewing = selected && Visible && WindowState != FormWindowState.Minimized;
            bool subscribe = HighPerformanceEnabled || viewing;

            // 身份心跳与播报由客户端独立维持。后台接收消息时保留未读，页面仍按需创建。
            if (!viewing) _lounge.SetReading(false);
            _lounge.SetMessagesActive(subscribe);
            _loungeView?.SetPageActive(viewing);
            if (_loungeOnlineTimer.Enabled == subscribe) return;
            // 首次订阅的回包已包含在线成员，定时器只做后续校准。
            _loungeOnlineTimer.Enabled = subscribe;
            UpdateLoungeTabCaption();
        }

        private void LoungeChanged()
        {
            // 同步当天消息会批量触发变更，只向 UI 队列投递一次徽标更新。
            if (!_lounge.MessagesActive || IsDisposed || !IsHandleCreated ||
                Interlocked.Exchange(ref _loungeCaptionPending, 1) != 0) return;
            if (!RunOnUiThread(UpdateLoungeTabCaption)) UpdateLoungeTabCaption();
        }

        private void UpdateLoungeTabCaption()
        {
            Interlocked.Exchange(ref _loungeCaptionPending, 0);
            if (IsDisposed || Disposing) return;
            int? count = _lounge.OnlineMemberCount;
            // 人数使用页签旁的绿色徽标，避免加长标题或改变整条导航的布局。
            _loungeTab.Badge = _loungeOnlineTimer.Enabled ? count?.ToString() ?? "…" : null;
            _loungeTab.BadgeBack = count.HasValue ? Color.SeaGreen : Color.SlateGray;
            _loungeTab.AccessibleDescription = _loungeOnlineTimer.Enabled
                ? count.HasValue ? $"休息室当前在线 {count} 人" : "休息室连接中"
                : "休息室";
            int unreadCount = _lounge.UnreadCount;
            string unread = unreadCount > 0 ? $" · 未读 {unreadCount}" : "";
            string caption = "lol休息室" + unread;
            if (_loungeTab.Text != caption) _loungeTab.Text = caption;
        }

        /// <summary>
        /// 用 LCU 返回的阶段字符串更新全局阶段与表头显示。
        /// 不能只依赖 WebSocket 事件：LCU 只在阶段"变化"时推送，订阅当下不会补发当前阶段，
        /// 因此启动或重连时可能一直停在旧值，导致"刷新"按钮点了没反应。
        /// </summary>
        internal long GameFlowRevision => _lifecycle.Revision;
        private readonly LiveRosterCoordinator _roster;

        private void PresentPhase()
        {
            _roster.InvalidateSession();
            _live.LiveClientGameStateService.Invalidate();
            liveGameForm.NotifyRosterActivity();
            _shell.SkinIntentAutoApply.SetPhase(gameFlowPhase);
            ScheduleMaintenance();
            bool draft = gameFlowPhase == GameFlowPhase.ChampSelect;
            liveGameForm.OnChampionSelectPhaseChanged(draft);
            _skinTools.OnGamePhaseChanged(gameFlowPhase == GameFlowPhase.InProgress, draft);
            gameFlowPhaseName.Text = gameFlowPhase.GetChineseName();
            RefreshMayhemOverlaySetting();
        }

        internal Task ApplyGameFlowPhaseAsync(string? phase, long revision) =>
            TransitionAsync(phase, expected: revision);

        private Task InitializeLiveGameAsync() => SynchronizeCurrentGameFlowAsync();

        /// <summary>
        /// 挂载首页及后台功能页面，其余页面首次可见时再创建。
        /// </summary>
        /// <returns></returns>
        /// <exception cref="NotImplementedException"></exception>
        private void LoadAllForm()
        {
            //使用websokect连接
            ConnectWebSocket();
            //加载首页
            tab0_grid1.Controls.Clear();
            home.Dock = DockStyle.Fill;
            tab0_grid1.Controls.Add(home);

            //加载对局
            tab1_grid1.Controls.Clear();
            liveGameForm.Dock = DockStyle.Fill;
            tab1_grid1.Controls.Add(liveGameForm);
            // 首次显示占位内容后再创建复杂编辑器，避免首次启动争抢 UI 线程。
            tabPage3.Controls.Add(ReleasablePage(() => battleQueryForm, ReleaseBattleQueryPage));
            //加载智能建议
            _coachTab.Controls.Clear();
            coachForm.Dock = DockStyle.Fill;
            _coachTab.Controls.Add(coachForm);
            //关于
            _loungeTab.Controls.Add(ReleasablePage(() => _loungeView = new LoungeForm(_lounge), page =>
            {
                if (page is not LoungeForm { CanReleaseWhenIdle: true }) return false;
                _loungeView = null;
                return true;
            }));
            _lounge.Changed += LoungeChanged;
            Deactivate += (_, _) => _lounge.SetReading(false);
            _lounge.Notification += (title, text) => RunOnUiThread(() =>
            {
                if (IsDisposed) return;
                infoMsg.AddMsg(title + "：" + text);
                if (_trayIcon == null) return;
                _trayIcon.Visible = true;
                _trayIcon.ShowBalloonTip(5000, title, text.Length > 240 ? text[..240] : text, ToolTipIcon.Info);
                _ = Task.Delay(6000).ContinueWith(_ => RunOnUiThread(UpdateTrayVisibility));
            });
            _lounge.Start();
            UpdatePageActivity();
            _companion.Start();
            tab4_grid1.Controls.Add(ReleasablePage(() => new AboutForm(), page => page is AboutForm { CanReleaseWhenIdle: true }));
            //加载设置
            tabPage5.Controls.Add(new DeferredPageHost(() => settingForm));
            //加载日志窗口
            tab5_grid1.Controls.Clear();
            tab5_grid1.Controls.Add(new LogToolsForm(infoMsg, ReleasablePage(() => diagnosticsForm, _ =>
            {
                _diagnosticsForm = null;
                return true;
            })));
        }

        /// <summary>
        /// 刷新对局
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void dj_refresh_Click(object sender, EventArgs e)
        {
            dj_refresh.Loading = true;
            try
            {
                if (tabs1.SelectedIndex == 0) await home.RefreshAsync();
                else if (tabs1.SelectedIndex == BattleQueryTabIndex) await battleQueryForm.PerformSearchAsync();
                else if (tabs1.Pages[tabs1.SelectedIndex] == _loungeTab || tabs1.Pages[tabs1.SelectedIndex] == _downloadsTab) return;
                else await liveGameForm.FetchAllPlayersAsync();
            }
            finally { if (!IsDisposed) dj_refresh.Loading = false; }
        }

        /// <summary>标题栏快捷切换明确写入浅色/深色，不改变用户在设置中选择的“跟随系统”之外的其它配置。</summary>
        private void btn_theme_toggle_Click(object sender, EventArgs e)
        {
            var settings = _settingsStore.Update(value => value.ThemeMode = UiTheme.Palette.IsDark ? "Light" : "Dark");
            UiTheme.SetMode(settings.ThemeMode);
            ApplyTheme();
            LOL_GameAssistant.Helper.UiMessage.success(this, settings.ThemeMode == "Dark" ? "已切换为深色主题" : "已切换为浅色主题");
        }

        /// <summary>
        /// 对局结束提醒（托盘气泡 + 日志）。
        /// </summary>
        private void NotifyGameEnded()
        {
            infoMsg.AddMsg("对局已结束，可查看战绩详情");
            if (_trayIcon != null)
            {
                // 气泡提示要求托盘图标可见；提示显示期间先保持图标，
                // 6 秒后再交回"窗口隐藏才显示图标"的规则，避免把最后的入口关掉。
                _trayIcon.Visible = true;
                _trayIcon.ShowBalloonTip(5000, RuntimeIdentity.DisplayName, UiLanguage.T("对局已结束，可查看战绩详情。"), ToolTipIcon.Info);
                _ = Task.Delay(6000).ContinueWith(_ => RunOnUiThread(UpdateTrayVisibility));
            }
        }

        /// <summary>创建托盘图标和菜单，绑定恢复窗口与退出操作。</summary>
        private void InitializeTray()
        {
            _trayIcon = new NotifyIcon
            {
                Text = UiLanguage.T("sc助手 运行中").Replace("sc助手", RuntimeIdentity.DisplayName),
                Icon = AppIcon.Shared,
                Visible = false
            };

            // 单击也要能唤回窗口：只挂双击时，习惯单击托盘图标的人会以为程序打不开了。
            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowWindow();
                else if (e.Button == MouseButtons.Right)
                    UiContextMenu.Open(this, Cursor.Position, ("显示窗口", ShowWindow, true), ("退出", ExitApp, true));
            };
            _trayIcon.DoubleClick += (_, _) => ShowWindow();
        }

        /// <summary>
        /// 托盘图标可见性 = 主窗口是否隐藏。
        /// 不要把它和"关闭时最小化到托盘"配置绑在一起：一旦窗口被藏起来而图标又没显示，
        /// 这个进程就再没有任何入口能被唤回（只能去任务管理器结束）。
        /// </summary>
        private void UpdateTrayVisibility()
        {
            if (_trayIcon != null) _trayIcon.Visible = !Visible;
        }

        /// <summary>首次显示时恢复正常窗口，避免启动过程被最小化到托盘。</summary>
        protected override void SetVisibleCore(bool value)
        {
            if (!value || _startupCompleted || _restoringFromTray)
            {
                base.SetVisibleCore(value);
                return;
            }

            // Windows/快捷方式可能以最小化状态启动。首次显示前不应隐藏到托盘。
            _restoringFromTray = true;
            try
            {
                ShowInTaskbar = true;
                WindowState = FormWindowState.Normal;
                base.SetVisibleCore(value);
                _startupCompleted = Visible;
            }
            finally
            {
                _restoringFromTray = false;
                if (!IsDisposed) UpdateTrayVisibility();
            }
        }

        /// <summary>
        /// 从托盘恢复窗口。
        /// Show() 前后都恢复 Normal，并在恢复过程中屏蔽自动隐藏逻辑。
        /// </summary>
        private void ShowWindow()
        {
            if (IsDisposed) return;

            _restoringFromTray = true;
            try
            {
                ShowInTaskbar = true;
                if (WindowState != FormWindowState.Normal)
                    WindowState = FormWindowState.Normal;

                Show();

                if (WindowState == FormWindowState.Minimized)
                    WindowState = FormWindowState.Normal;

                Activate();
                BringToFront();
            }
            finally
            {
                _restoringFromTray = false;
            }

            // 窗口确实显示出来了才收起托盘图标；恢复失败时保留图标，不丢掉最后的入口。
            UpdateTrayVisibility();
        }

        /// <summary>
        /// 关闭请求可能因正在交接更新而取消。托盘由实际关闭分支统一释放。
        /// </summary>
        private void ExitApp()
        {
            System.Windows.Forms.Application.Exit();
        }

        /// <summary>
        /// 关闭窗口时最小化到托盘或退出
        /// </summary>
        private void GameMain_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (UpdateInstaller.IsHandingOff && e.CloseReason is CloseReason.UserClosing or CloseReason.ApplicationExitCall)
            {
                e.Cancel = true;
                if (!Visible) ShowWindow();
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing && _settingsStore.Load().MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                UpdateTrayVisibility();
                if (_trayIcon != null)
                {
                _trayIcon.ShowBalloonTip(2000, RuntimeIdentity.DisplayName, "已最小化到系统托盘，单击或双击图标恢复窗口", ToolTipIcon.Info);
                }
            }
            else
            {
                // 退出时仍要释放其余资源，不能让单个清理异常中断整个关闭流程。
                static void Cleanup(Action action)
                {
                    try { action(); }
                    catch (Exception ex) { RuntimeDiagnostics.WriteException(ex); }
                }

                Cleanup(_work.Dispose);
                Cleanup(_companion.Dispose);
                Cleanup(_lifecycle.Dispose);
                Cleanup(CancelAutoAccept);
                Cleanup(StopOpggChampSelectMonitor);
                Cleanup(_overlays.Dispose);
                Cleanup(() => _connectionMonitor.Dispose());
                Cleanup(() => _lounge.Dispose());
                NotifyIcon? trayIcon = _trayIcon;
                _trayIcon = null;
                Cleanup(() => trayIcon?.Dispose());
                Cleanup(() => _headerIconImage?.Dispose());
                Cleanup(() => UiTheme.Changed -= UiThemeChanged);
                Cleanup(() => UiLanguage.Changed -= UiLanguageChanged);
                Cleanup(() =>
                {
                    _eventStream.EventReceived -= LeagueClientEventReceived;
                    _eventStream.ErrorOccurred -= WebSocketError;
                    _eventStream.ConnectionChanged -= WebSocketChange;
                    _eventStream.Reconnecting -= WebSocketReconnecting;
                });
                Cleanup(() => _eventStream.Dispose());
                Cleanup(() => _windowHoldController.Dispose());
                Cleanup(() => _quickMessageController.Dispose());
                Cleanup(() => _recommendationCoordinator.Dispose());
                Cleanup(() => _shell.SkinCoreService.SetEnabled(false));
            }
        }

        /// <summary>将当前设置同步到海克斯增幅浮窗的显示与跟踪状态。</summary>
        public void RefreshMayhemOverlaySetting()
        {
            if (gameFlowPhase != GameFlowPhase.InProgress) _jungleRoute?.HideForGame();
            if (!IsDisposed) _overlays.Apply(gameFlowPhase, _settingsStore.Load());
        }

        private void ShowBattleOverlay(Rectangle bounds) =>
            _overlays.ShowBattle(bounds, _settingsStore.ReadRuntime().BattleOverlayHotkey);

        /// <summary>最小化时隐藏到托盘。</summary>
        private FormWindowState? _rosterWindowState;

        private void GameMain_Resize(object? sender, EventArgs e)
        {
            if (_rosterWindowState != WindowState)
            {
                _rosterWindowState = WindowState;
                UpdatePageActivity();
                liveGameForm.NotifyRosterActivity();
            }
            // 从托盘恢复时会先改 WindowState 再 Show()，这一瞬间不能把窗口又藏回去
            if (!_startupCompleted || _restoringFromTray) return;

            if (WindowState == FormWindowState.Minimized && _settingsStore.Load().MinimizeToTray)
            {
                Hide();
                UpdateTrayVisibility();
                if (_trayIcon != null)
                {
                _trayIcon.ShowBalloonTip(2000, RuntimeIdentity.DisplayName, "已最小化到系统托盘", ToolTipIcon.Info);
                }
            }
        }
    }
}
