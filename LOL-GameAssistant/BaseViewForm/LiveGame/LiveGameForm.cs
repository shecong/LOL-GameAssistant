using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.LiveGame;
using LOL_GameAssistant.Infrastructure.Pengu;
using GameFlowPhase = LOL_GameAssistant.Domain.LeagueClient.GameFlowPhase;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    /// <summary>
    /// 对局页：渐变信息栏（呼吸状态点）+ 蓝方/红方渐变队头 + 玩家卡片（展开动效）。
    /// </summary>
    public partial class LiveGameForm : UserControl, IThemeAware
    {
        private System.Windows.Forms.Timer? _autoRefreshTimer;
        private bool _autoRefreshEnabled;
        private readonly LiveRosterCoordinator _roster;
        private bool _layingOutPlayerCards;
        private bool _changingTeams, _overviewPending;
        private readonly System.Windows.Forms.Timer _overviewBatch = new() { Interval = 40 };

        // Results and images arrive independently. Only presentation is batched:
        // KDA delivery, roster identity and history loading keep their own lifetimes.
        private readonly HashSet<LivePlayerForm> _dirtyCards = new();

        private void QueueTeamOverview(LivePlayerForm card)
        {
            if (Disposing || IsDisposed || _changingTeams) return;
            _dirtyCards.Add(card);
            _overviewPending = true;
            if (PageActivity.IsActive(this) && IsHandleCreated && !_overviewBatch.Enabled) _overviewBatch.Start();
        }

        private void FlushTeamOverview()
        {
            _overviewBatch.Stop();
            if (!_overviewPending || IsDisposed || Disposing || !PageActivity.IsActive(this)) return;
            _overviewPending = false;
            UpdateOverviewLabels();
            var dirty = _dirtyCards.Where(card => !card.IsDisposed).ToHashSet();
            _dirtyCards.Clear();
            UpdateRecentEncountersFor(dirty);
        }

        private bool? _lastRosterActivity;
        private bool _lastPageVisible;
        private CancellationTokenSource _rosterInterest = new();
        private CancellationTokenSource _visibleRecoveryLifetime = new();
        private long? _manualKdaRevision;

        internal bool RosterHasConsumer() =>
            Program.GameMain?.WantsLiveRosterData == true || HasExplicitRosterRequest();

        private bool HasExplicitRosterRequest()
        {
            if (Program.GameMain is not { } main) return true;
            if (_forcePlayerData || _manualKdaRevision == main.GameFlowRevision) return true;
            var runtime = _settings.ReadRuntime();
            return PerformanceManager.HasRosterConsumer(main.gameFlowPhase, false,
                runtime.GameKdaAnnouncementEnabled, runtime.ChampSelectKdaAnnouncementEnabled);
        }

        internal void NotifyRosterActivity(bool resumeArtwork = false)
        {
            if (Disposing || IsDisposed) return;
            if (_overviewPending && PageActivity.IsActive(this)) _overviewBatch.Start();
            var main = Program.GameMain;
            bool page = main?.IsLiveGamePageVisible == true;
            pulseDot.SetAnimating(page && main?.HighPerformanceEnabled == true);
            bool wantsData = page || main?.PreloadLiveRoster == true;
            if (_autoRefreshTimer != null) _autoRefreshTimer.Enabled = _autoRefreshEnabled && wantsData;
            if (!wantsData) _visibleRecoveryLifetime.Cancel();
            else if (_visibleRecoveryLifetime.IsCancellationRequested)
            { _visibleRecoveryLifetime.Dispose(); _visibleRecoveryLifetime = new(); }

            bool active = wantsData || HasExplicitRosterRequest();
            if (_pendingRoster != null && (!active || !HasCurrentPendingRoster)) _pendingRoster = null;
            if (_lastRosterActivity != active)
            {
                _lastRosterActivity = active;
                if (!active)
                {
                    _rosterInterest.Cancel();
                    if (!_historyPartyTask.IsCompleted)
                    {
                        ResetHistoryParties();
                        _visibleRosterIncomplete = true;
                    }
                }
                else if (_rosterInterest.IsCancellationRequested)
                { _rosterInterest.Dispose(); _rosterInterest = new(); }
                foreach (var card in RosterCards()) card.RefreshHistoryActivity();
            }
            if (page && resumeArtwork) ShowPendingRoster();
            if (_lastPageVisible == page)
            {
                // Activation can arrive without any observed page-visible false edge.
                if (page && resumeArtwork)
                    foreach (var card in RosterCards()) card.RenderPendingHistory();
                return;
            }
            _lastPageVisible = page;
            if (page)
                foreach (var card in RosterCards()) card.RenderPendingHistory();
        }

        private bool RosterCardsPresent() => panelTeam1.Controls.OfType<LivePlayerForm>().Any() ||
            panelTeam2.Controls.OfType<LivePlayerForm>().Any();

        private LivePlayerForm[] RosterCards() => panelTeam1.Controls.OfType<LivePlayerForm>()
            .Concat(panelTeam2.Controls.OfType<LivePlayerForm>()).ToArray();
        private string _lastSignature = "";
        private long _rosterRenderGeneration;
        private string? _myPuuid, _myRiotId;
        private ActiveGameSnapshot? _recoveredRoster;
        private bool _visibleRosterIncomplete = true;
        private long _renderedRevision = -1;
        private string? _renderedAccount;
        private string? _draftMembers;
        private sealed record PendingRoster(long Revision, string Account, IReadOnlyList<GameTeamMember> Blue,
            IReadOnlyList<GameTeamMember> Red, string? Self, int QueueId, string Mode, bool SidesKnown);
        private bool _sidesKnown = true;
        private PendingRoster? _pendingRoster;
        private bool HasCurrentPendingRoster => _pendingRoster is { } roster &&
            roster.Revision == Program.GameMain.GameFlowRevision && roster.Account == PlayerHistorySession.Key;
        internal bool NeedsVisibleRosterRefresh => _visibleRosterIncomplete || !HasCurrentPendingRoster &&
            (_renderedRevision != Program.GameMain.GameFlowRevision || _renderedAccount != PlayerHistorySession.Key);

        internal bool ObserveDraftRoster(ChampionSelectionSnapshot selection)
        {
            // 忽略计时器和禁选动作等与名单无关的事件，只为英雄、位置或成员变化重新取数。
            static string Team(IReadOnlyList<ChampionSelectionMember> players) => string.Join("|", players
                .Select(p => $"{p.CellId}:{p.Puuid}:{p.ChampionId}:{p.AssignedPosition}"));
            string members = $"{Team(selection.MyTeam)}/{Team(selection.TheirTeam)}";
            if (members == _draftMembers) return false;
            _draftMembers = members;
            _visibleRosterIncomplete = true;
            return true;
        }

        private void ShowPendingRoster()
        {
            if (_pendingRoster is not { } roster || !HasCurrentPendingRoster) return;
            _pendingRoster = null;
            try { RenderTeams(roster.Blue, roster.Red, true, roster.Self, roster.QueueId, roster.Mode, roster.SidesKnown); }
            catch (Exception error)
            {
                _visibleRosterIncomplete = true;
                RuntimeDiagnostics.WriteException(error);
            }
        }

        private readonly ILobbyService _lobbyService;
        private readonly IPlayerProfileService _playerProfileService;
        private readonly IChampionSelectService _championSelectService;
        private readonly IMatchHistoryService _matchHistoryService;
        private readonly CancellationTokenSource _dataLifetime = new();
        private int _dataDisposed;

        // 我方战绩齐备后等待四秒发送一次。
        private readonly Dictionary<string, PlayerRecentPerformanceEventArgs> _champSelectAssessments = new(StringComparer.Ordinal);

        private readonly HashSet<string> _expectedChampSelectAssessmentPuuids = new(StringComparer.Ordinal);
        private readonly List<string> _champSelectAssessmentOrder = new();
        private string _champSelectAssessmentSignature = "";
        private ChampionSelectAnnouncementDelivery _champSelectAnnouncementDelivery = new();
        private bool _champSelectPhaseActive;
        private CancellationTokenSource _champSelectAnnouncementLifetime = new();

        private readonly Dictionary<string, PlayerRecentPerformanceEventArgs> _gameAssessments = new(StringComparer.Ordinal);
        private readonly HashSet<string> _expectedGameAssessmentPuuids = new(StringComparer.Ordinal);
        private readonly List<(string Puuid, string Name, string Team)> _gameAssessmentRoster = new();
        private string _gameAssessmentSignature = "";
        private readonly LOL_GameAssistant.Application.Runtime.GameKdaCoordinator _kda = new();
        private GameFlowPhase? _lastRenderedPhase;

        /// <summary>判断当前是否需要构建本局玩家的测评名单。</summary>
        public bool NeedsGameAssessmentRoster =>
            !IsDisposed && Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress &&
            _gameAssessmentRoster.Count == 0;

        private string _historyPartySignature = "";
        private CancellationTokenSource? _historyPartyCancellation;
        private CurrentPartyDetectionResult? _currentPartyDetection;
        private PremadeDetectionResult _historyParties = new([]);
        private readonly CurrentPartySnapshotCache _partySnapshots = new();
        private readonly CurrentRosterSnapshotCache _rosterSnapshots = new();
        private int _partySnapshotGeneration;
        private bool _partyRecoveryAttempted;

        private string _teamTitleBase1 = "蓝方";
        private string _teamTitleBase2 = "红方";
        private readonly AntdUI.Label _teamQueueTag1;
        private readonly AntdUI.Label _teamQueueTag2;
        private readonly ToolTip _teamQueueTip = new();

        private readonly AntdUI.Label _dataFetchNotice = new()
        {
            Name = "dataFetchNotice",
            AutoSize = false,
            BackColor = Color.Transparent,
            Dock = DockStyle.Right,
            Width = 56,
            Padding = new Padding(10, 0, 10, 0),
            Font = new Font(UiMetrics.FontFamily, 9F),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "提示"
        };

        private const int PlayerCardPreferredWidth = 560;
        private const int PlayerCardSingleColumnMaxWidth = 640;
        private const int PlayerCardMinimumWidth = 300;
        private const int PlayerCardHorizontalMargin = 8;
        private const int PlayerCardVerticalMargin = 8;

        /// <summary>初始化 LiveGameForm 的实例状态。</summary>
        public LiveGameForm() : this(
            AppCompositionRoot.LobbyService,
            AppCompositionRoot.PlayerProfileService,
            AppCompositionRoot.ChampionSelectService)
        {
        }

        /// <summary>实时对局页通过应用服务读取游戏流程与当前玩家资料。</summary>
        private readonly LivePageServices _services;
        private readonly LOL_GameAssistant.Application.Settings.IApplicationSettingsStore _settings;

        internal LiveGameForm(
            ILobbyService lobbyService,
            IPlayerProfileService playerProfileService,
            IChampionSelectService championSelectService, IMatchHistoryService? matchHistoryService = null,
            LOL_GameAssistant.Application.Settings.IApplicationSettingsStore? settings = null, LivePageServices? services = null,
            LiveRosterCoordinator? roster = null)
        {
            _settings = settings ?? AppCompositionRoot.ApplicationSettingsStore;
            _services = services ?? LivePageServices.Default;
            _lobbyService = lobbyService;
            _roster = roster ?? new(lobbyService);
            _playerProfileService = playerProfileService;
            _championSelectService = championSelectService;
            _matchHistoryService = matchHistoryService ?? AppCompositionRoot.MatchHistoryService;
            InitializeComponent();
            _overviewBatch.Tick += (_, _) => FlushTeamOverview();
            VisibleChanged += (_, _) =>
            {
                if (IsDisposed || Disposing) return;
                if (!Visible) _overviewBatch.Stop();
                else
                {
                    if (_overviewPending) _overviewBatch.Start();
                    QueuePlayerCardLayout();
                }
            };
            Disposed += (_, _) => _overviewBatch.Dispose();
            panelTeam1.InstallViewport();
            panelTeam2.InstallViewport();
            rootGrid.Padding = new Padding(6);
            rootGrid.RowStyles[0].Height = 48;
            infoBar.Margin = new Padding(3, 0, 3, 4);
            headerTeam1.Height = headerTeam2.Height = 32;
            infoBar.CornerRadius = headerTeam1.CornerRadius = headerTeam2.CornerRadius = 12;
            infoBar.DrawBorder = headerTeam1.DrawBorder = headerTeam2.DrawBorder = true;
            headerTeam1.StrongTint = headerTeam2.StrongTint = true;
            lblGameInfo.Font = new Font(UiMetrics.FontFamily, 10F, FontStyle.Bold);
            lblTeamTitle1.Font = lblTeamTitle2.Font = new Font(UiMetrics.FontFamily, 10.5F, FontStyle.Bold);
            _backToTop.Click += (_, _) =>
            {
                panelTeam1.AutoScrollPosition = Point.Empty;
                panelTeam2.AutoScrollPosition = Point.Empty;
                foreach (LivePlayerForm card in panelTeam1.Controls.OfType<LivePlayerForm>()
                    .Concat(panelTeam2.Controls.OfType<LivePlayerForm>())) card.ScrollMatchesToTop();
            };
            lblGameInfo.AutoSize = false;
            lblGameInfo.Dock = DockStyle.Fill;
            lblGameInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblGameInfo.Padding = new Padding(30, 0, 0, 0);
            infoBar.Controls.Add(_backToTop);
            _backToTop.BringToFront();
            var fetch = new AntdUI.Button { Name = "fetchAllPlayers", Text = "获取数据", Dock = DockStyle.Right, Width = 90, Type = AntdUI.TTypeMini.Primary };
            fetch.Click += async (_, _) =>
            {
                fetch.Loading = true;
                try { await FetchAllPlayersAsync(); }
                finally { if (!fetch.IsDisposed) fetch.Loading = false; }
            };
            infoBar.Controls.Add(fetch);
            fetch.BringToFront();
            infoBar.Controls.Add(_teamRates);
            infoBar.Controls.Add(_dataFetchNotice);
            _teamQueueTip.SetToolTip(_dataFetchNotice, "近期晚间因官方对 AI 获取数据的管控，晚上 9 点后可能出现对局数据获取失败。可点击获取数据重试。");
            OrderInfoBar();
            lblTeamTitle1.AutoSize = lblTeamTitle2.AutoSize = false;
            panelTeam1.SizeChanged += (_, _) => QueuePlayerCardLayout();
            panelTeam2.SizeChanged += (_, _) => QueuePlayerCardLayout();
            // DPI 自动缩放、重挂卡片及外边距变化会触发布局，但不一定改变面板大小。
            panelTeam1.Layout += (_, _) => QueuePlayerCardLayout();
            panelTeam2.Layout += (_, _) => QueuePlayerCardLayout();
            _teamQueueTag1 = CreateTeamQueueTag();
            _teamQueueTag2 = CreateTeamQueueTag();
            headerTeam1.Controls.Add(_teamQueueTag1);
            headerTeam2.Controls.Add(_teamQueueTag2);
            _teamQueueTag1.BringToFront();
            _teamQueueTag2.BringToFront();
            ConfigureReferenceOverview();
            HandleDestroyed += (_, _) => _cardLayoutPosted = false;
            this.Load += LiveGameForm_Load;
            Resize += (_, _) => QueuePlayerCardLayout();
            DpiChangedAfterParent += (_, _) => QueuePlayerCardLayout();
            this.Disposed += (_, _) =>
            {
                if (Interlocked.Exchange(ref _dataDisposed, 1) != 0) return;
                _kda.Dispose();
                _dataLifetime.Cancel();
                _rosterInterest.Cancel();
                _rosterInterest.Dispose();
                _visibleRecoveryLifetime.Cancel();
                _visibleRecoveryLifetime.Dispose();
                _champSelectAnnouncementLifetime.Cancel();
                _champSelectAnnouncementLifetime.Dispose();
                _dataLifetime.Dispose();
                ResetEncounterHistory();
                ResetHistoryParties();
                _autoRefreshTimer?.Dispose();
                _teamQueueTip.Dispose();
            };
            UiTheme.Apply(this);
        }

        // 只负责排版，直接透出 infoBar 的渐变。主题切换时通用输入框样式会重设填充色。
        private sealed class LayoutToolbar(AntdUI.Select selector, AntdUI.Button settingsButton)
            : System.Windows.Forms.Panel, IThemeAware
        {
            public void ApplyTheme(ThemePalette palette)
            {
                selector.BackColor = Color.Transparent;
                selector.ForeColor = palette.TextPrimary;
                selector.BorderColor = palette.Border;
                selector.BorderHover = palette.Accent;
                settingsButton.Ghost = true;
                settingsButton.BorderWidth = 1f;
                settingsButton.DefaultBorderColor = palette.Border;
                settingsButton.ForeColor = palette.TextPrimary;
            }
        }

        internal void AttachLayoutSelector(AntdUI.Select selector, AntdUI.Button settingsButton)
        {
            var holder = new LayoutToolbar(selector, settingsButton)
            {
                Name = "liveLayoutToolbar",
                Dock = DockStyle.Right,
                Width = 264,
                Padding = new Padding(4, 5, 4, 5),
                BackColor = Color.Transparent
            };
            selector.Dock = DockStyle.Fill;
            holder.Controls.Add(selector);
            holder.Controls.Add(settingsButton);
            void FitToolbar()
            {
                int width = WindowLayout.LogicalWidth(infoBar);
                bool compact = width < 1000;
                bool narrow = width < 710;
                holder.Width = WindowLayout.Px(infoBar, narrow ? 200 : compact ? 224 : 264);
                settingsButton.Width = WindowLayout.Px(infoBar, narrow ? 54 : 76);
                _dataFetchNotice.Width = WindowLayout.Px(infoBar, narrow ? 40 : 56);
                int inset = WindowLayout.Px(infoBar, narrow ? 4 : 10);
                _dataFetchNotice.Padding = new Padding(inset, 0, inset, 0);
                _teamRates.Width = WindowLayout.Px(infoBar, narrow ? 142 : compact ? 192 : 392);
                _teamRates.TextMultiLine = compact;
                UpdateTeamRatesText();
            }
            infoBar.SizeChanged += (_, _) => FitToolbar();
            infoBar.DpiChangedAfterParent += (_, _) => FitToolbar();
            infoBar.Controls.Add(holder);
            holder.BringToFront();
            OrderInfoBar();
            FitToolbar();
        }

        private void OrderInfoBar()
        {
            // 右停靠按逆序分配，最终从左到右：队列、双方统计、提示、布局和设置、获取数据。
            _dataFetchNotice.BringToFront();
            _teamRates.BringToFront();
            lblGameInfo.BringToFront();
        }

        /// <summary>加载对局页面并初始化刷新和展示逻辑。</summary>
        private void LiveGameForm_Load(object? sender, EventArgs e)
        {
            if (_lastRenderedPhase == null) lblGameInfo.Text = "暂无对局信息，进入对局后自动展示";
        }

        /// <summary>创建队伍组队情况的标签控件。</summary>
        private static AntdUI.Label CreateTeamQueueTag()
        {
            return new AntdUI.Label
            {
                AutoSize = false,
                BackColor = Color.FromArgb(238, 238, 238),
                Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(90, 90, 90),
                Text = "检测中",
                TextAlign = ContentAlignment.MiddleCenter,
                Visible = false
            };
        }

        /// <summary>Keep the team headers readable in both palettes; transparent headers previously rendered white text on a light surface.</summary>
        public void ApplyTheme(ThemePalette palette)
        {
            BackColor = palette.Surface;
            rootGrid.BackColor = palette.Surface;
            column1.BackColor = palette.Surface;
            column2.BackColor = palette.Surface;
            panelTeam1.BackColor = palette.SurfaceMuted;
            panelTeam2.BackColor = palette.SurfaceMuted;
            infoBar.StartColor = palette.SurfaceRaised;
            infoBar.EndColor = palette.SurfaceMuted;
            infoBar.BorderColor = palette.Border;
            headerTeam1.StartColor = palette.BlueHeader;
            headerTeam1.EndColor = ControlPaint.Dark(palette.BlueHeader, .12f);
            headerTeam1.BorderColor = Color.FromArgb(120, palette.BlueHeader);
            headerTeam2.StartColor = palette.RedHeader;
            headerTeam2.EndColor = ControlPaint.Dark(palette.RedHeader, .12f);
            headerTeam2.BorderColor = Color.FromArgb(120, palette.RedHeader);
            lblTeamTitle1.ForeColor = Color.White;
            lblTeamTitle2.ForeColor = Color.White;
            _teamRates.ForeColor = lblGameInfo.ForeColor = palette.TextPrimary;
            _dataFetchNotice.ForeColor = palette.IsDark
                ? Color.FromArgb(255, 213, 128)
                : Color.FromArgb(148, 96, 0);
            _layoutWorkspace?.ApplyTheme(palette);
            _teamOverview1.ForeColor = _teamOverview2.ForeColor = Color.FromArgb(190, 215, 232);
            column1.BorderWidth = column2.BorderWidth = 1;
            column1.Radius = column2.Radius = 12;
            column1.BorderColor = palette.Accent;
            column2.BorderColor = Color.FromArgb(212, 77, 99);
            if (palette.IsDark)
            {
                panelTeam1.BackColor = panelTeam2.BackColor = Color.FromArgb(14, 24, 31);
                headerTeam1.StartColor = Color.FromArgb(19, 64, 93);
                headerTeam1.EndColor = Color.FromArgb(16, 34, 45);
                headerTeam2.StartColor = Color.FromArgb(91, 30, 40);
                headerTeam2.EndColor = Color.FromArgb(39, 24, 31);
            }
            if (!_sidesKnown)
            {
                headerTeam1.StartColor = headerTeam2.StartColor = Color.FromArgb(65, 81, 100);
                headerTeam1.EndColor = headerTeam2.EndColor = Color.FromArgb(41, 54, 73);
                headerTeam1.BorderColor = headerTeam2.BorderColor = palette.Border;
                column1.BorderColor = column2.BorderColor = palette.Border;
            }
            foreach (var crest in headerTeam1.Controls.OfType<TeamCrest>().Concat(headerTeam2.Controls.OfType<TeamCrest>()))
                crest.Visible = _sidesKnown;
        }

        /// <summary>按当前队伍区域尺寸设置组队标签的位置。</summary>
        private static void LayoutTeamQueueTag(GradientPanel header, AntdUI.Label title, AntdUI.Label tag, AntdUI.Label overview)
        {
            if (header.ClientSize.Width <= 0) return;

            int Px(int value) => WindowLayout.Px(header, value);
            // 两队使用相同断点，避免组队标签异步返回时两列卡片上下错位。
            bool stacked = header.ClientSize.Width < Px(490);
            int height = Px(stacked ? 54 : 32);
            if (header.Height != height) header.Height = height;
            int width = Math.Clamp(TextRenderer.MeasureText(tag.Text, tag.Font).Width + Px(16), Px(48), Px(132));
            tag.SetBounds(Math.Max(Px(4), header.ClientSize.Width - width - Px(10)), Px(5), width, Px(22));
            title.Padding = Padding.Empty;
            int end = header.ClientSize.Width - Px(10);
            int right = tag.Visible ? tag.Left - Px(6) : end;
            title.SetBounds(Px(38), Px(4), Math.Clamp(right - Px(38), 0, Px(110)), Px(24));
            int left = stacked ? Px(38) : title.Right + Px(2);
            overview.SetBounds(left, Px(stacked ? 28 : 4), Math.Max(0, (stacked ? end : right) - left), Px(24));
        }

        /// <summary>更新队伍组队状态文本和提示内容。</summary>
        private void SetTeamQueueTag(AntdUI.Label tag, string status, string detail)
        {
            ThemePalette palette = UiTheme.Palette;
            tag.Text = status;
            (tag.BackColor, tag.ForeColor) = status switch
            {
                "未见组队" => (palette.IsDark ? palette.SurfaceMuted : Color.FromArgb(238, 238, 238), palette.TextPrimary),
                "检测中" => (palette.IsDark ? Color.FromArgb(25, 64, 94) : Color.FromArgb(227, 242, 253), palette.IsDark ? Color.FromArgb(144, 202, 249) : Color.FromArgb(25, 118, 210)),
                "未知" => (palette.IsDark ? Color.FromArgb(83, 58, 22) : Color.FromArgb(255, 243, 224), palette.IsDark ? Color.FromArgb(255, 204, 128) : Color.FromArgb(191, 104, 0)),
                _ => (palette.IsDark ? Color.FromArgb(84, 65, 17) : Color.FromArgb(255, 236, 179), palette.IsDark ? Color.FromArgb(255, 213, 79) : Color.FromArgb(148, 96, 0))
            };
            tag.Visible = status != "未知";
            _teamQueueTip.SetToolTip(tag, $"{status}：{detail}");
        }

        /// <summary>
        /// 配置对局数据自动刷新（由设置模块调用）。
        /// </summary>
        public void ConfigureAutoRefresh(bool enabled, int seconds)
        {
            if (_autoRefreshTimer == null)
            {
                _autoRefreshTimer = new System.Windows.Forms.Timer();
                _autoRefreshTimer.Tick += (_, _) => AutoRefreshTick();
            }

            _autoRefreshTimer.Interval = Math.Max(10, seconds) * 1000;
            _autoRefreshEnabled = enabled;
            _autoRefreshTimer.Enabled = enabled && Program.GameMain?.WantsLiveRosterData == true;
        }

        /// <summary>定时刷新当前对局信息。</summary>
        private async void AutoRefreshTick()
        {
            // 后台仅在高性能模式的选人或对局阶段遵循用户设置的刷新间隔。
            if (Program.GameMain.WantsLiveRosterData)
            {
                await AddView();
            }
        }

        private bool _forcePlayerData;

        public async Task FetchAllPlayersAsync()
        {
            if (IsDisposed || _forcePlayerData) return;
            var phase = Program.GameMain.PhaseToken;
            await _roster.WhenIdle;
            if (IsDisposed || phase.IsCancellationRequested || _forcePlayerData) return;
            // Keep the existing cards and snapshots visible during refresh. The
            // 100-record refresh does not invalidate the independent query cache.
            var previous = RosterCards().ToHashSet();
            _roster.InvalidateSession();
            _forcePlayerData = true;
            try
            {
                await AddView(force: true);
                if (IsDisposed || phase.IsCancellationRequested) return;
                await Task.WhenAll(RosterCards().Where(previous.Contains).Select(card => card.RefreshHistoryInPlaceAsync()));
            }
            finally
            {
                _forcePlayerData = false;
                NotifyRosterActivity();
            }
        }

        /// <summary>
        /// 清空阵容缓存，下一次刷新强制重建（游戏结束后调用）。
        /// </summary>
        public void ResetRosterCache(bool clearPartySnapshots = true)
        {
            foreach (var card in panelTeam1.Controls.OfType<LivePlayerForm>().Concat(panelTeam2.Controls.OfType<LivePlayerForm>()))
                card.RetireHistoryLoad();
            _visualStatisticsContext = "";
            _visualStatistics.Clear();
            PublishVisualStatistics();
            ResetEncounterHistory();
            _myPuuid = _myRiotId = null;
            _recoveredRoster = null;
            _pendingRoster = null;
            _renderedRevision = -1;
            _renderedAccount = null;
            _draftMembers = null;
            _visibleRosterIncomplete = true;
            _rosterSnapshots.Clear();
            if (clearPartySnapshots) ClearPartySnapshots();
            _lastSignature = "";
            ResetChampSelectAssessments();
            ResetGameAssessments();
            _lastRenderedPhase = null;
            _teamQueueTag1.Visible = false;
            _teamQueueTag2.Visible = false;
        }

        /// <summary>清空上一个对局的队伍关系快照。</summary>
        public void ClearPartySnapshots()
        {
            ResetHistoryParties();
            _partySnapshots.Clear();
            _partyRecoveryAttempted = false;
            unchecked { _partySnapshotGeneration++; }
        }

        /// <summary>读取用于识别当前组队关系的大厅信息。</summary>
        private async Task<LobbySnapshot?> ReadPartyLobbyAsync(CancellationToken token = default)
        {
            int generation = _partySnapshotGeneration;
            var lobby = await _lobbyService.GetLobbyAsync(token);
            token.ThrowIfCancellationRequested();
            if (IsDisposed || generation != _partySnapshotGeneration) return null;
            if (lobby != null) _partySnapshots.ObserveLobby(lobby);
            return lobby;
        }

        /// <summary>保存当前大厅组队信息，供后续阶段恢复使用。</summary>
        public async Task CapturePartyLobbyAsync(CancellationToken token = default)
        {
            try { await ReadPartyLobbyAsync(token); }
            catch { /* 大厅端点进入游戏后可能不可用，保留本轮已确认的成员。 */ }
        }

        internal void RefreshPerformanceRatings()
        {
            if (IsDisposed || Disposing) return;
            // 先移除旧口径的结果，再让现有卡片按新策略重新发布，保留本局的已发送标记。
            _gameAssessments.Clear();
            _champSelectAssessments.Clear();
            foreach (var card in RosterCards())
                if (!card.IsDisposed) card.RefreshPerformanceRating();
        }

        /// <summary>保存 KDA 发送设置后重新读取当前阵容，让选人和对局开关立即生效。</summary>
        public void RefreshKdaAnnouncements()
        {
            if (IsDisposed || Program.GameMain.gameFlowPhase is not (GameFlowPhase.ChampSelect or GameFlowPhase.InProgress)) return;
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect && !_settings.ReadRuntime().ChampSelectKdaAnnouncementEnabled)
            {
                ResetChampSelectAssessments();
                if (!Program.GameMain.IsLiveGamePageVisible) return;
            }
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress && !_settings.ReadRuntime().GameKdaAnnouncementEnabled)
            {
                _kda.StopAutomatic();
                if (!Program.GameMain.IsLiveGamePageVisible) return;
            }
            _ = AddView(force: true);
        }

        /// <summary>将最新对局上下文同步到页面。</summary>
        private void SetGameInfo(string mode, int queueId)
        {
            string phase = Program.GameMain.gameFlowPhase.GetChineseName();
            string modeName = mode == "选人阶段" ? mode :
                string.IsNullOrWhiteSpace(mode) && queueId <= 0 ? "" :
                LolGameModeNames.GetModeText(queueId > 0 ? queueId.ToString() : "", mode);
            string modeText = string.IsNullOrEmpty(modeName) ? "" : $" · 模式: {modeName}";
            string queueText = queueId > 0 ? $" · 队列: {queueId}" : "";
            lblGameInfo.Text = $"{phase}{modeText}{queueText}";
            _modeDescription = mode switch { "CLASSIC" => $"召唤师峡谷  |  {modeName}", "ARAM" => $"嚎哭深渊  |  {modeName}", _ => modeName };
            UpdateOverviewLabels();
        }

        /// <summary>根据当前对局信息构建双方队伍卡片。</summary>
        private void RenderTeams(
            IReadOnlyList<GameTeamMember> team1,
            IReadOnlyList<GameTeamMember> team2,
            bool force,
            string? myPuuid,
            int queueId,
            string? gameMode, bool sidesKnown = true)
        {
            _partySnapshots.ObserveSession(team1.Concat(team2));
            team1 = _partySnapshots.Restore(team1);
            team2 = _partySnapshots.Restore(team2);
            var main = Program.GameMain;
            if (!main.IsLiveGamePageVisible && !HasExplicitRosterRequest())
            {
                // 纯预取不创建玩家控件或加载图片，首次打开或使用 KDA 快捷键时再消费快照。
                if (!main.WantsLiveRosterData) return;
                var previous = HasCurrentPendingRoster ? _pendingRoster : null;
                _pendingRoster = new(main.GameFlowRevision, PlayerHistorySession.Key, team1, team2,
                    myPuuid, queueId, gameMode ?? "", sidesKnown);
                if (previous == null || previous.Self != myPuuid ||
                    !previous.Blue.Select(m => m.Puuid).SequenceEqual(team1.Select(m => m.Puuid)) ||
                    !previous.Red.Select(m => m.Puuid).SequenceEqual(team2.Select(m => m.Puuid)))
                {
                    var players = team1.Concat(team2).Where(m => !m.IsBot).Select(m => m.Puuid)
                        .Append(myPuuid ?? "").Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray();
                    _ = PrefetchRosterHistoryAsync(players, includeProfiles: true);
                }
                return;
            }

            _pendingRoster = null;
            if (_sidesKnown != sidesKnown)
            {
                _sidesKnown = sidesKnown;
                ApplyTheme(UiTheme.Palette);
            }
            SetGameInfo(gameMode ?? "", queueId);
            RenderTeamsCore(
                team1.Select(m => (m.Puuid, m.SummonerName, m.ChampionId, m.Position, m.IsBot)).ToList(),
                team2.Select(m => (m.Puuid, m.SummonerName, m.ChampionId, m.Position, m.IsBot)).ToList(),
                force,
                myPuuid,
                queueId,
                gameMode,
                CurrentPartyDetector.Detect(team1, team2));
            _renderedRevision = main.GameFlowRevision;
            _renderedAccount = PlayerHistorySession.Key;
            StartHistoryPartyFallback(team1, team2);
        }

        /// <summary>执行双方队伍卡片的实际构建和更新。</summary>
        private void RenderTeamsCore(
            List<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team1,
            List<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team2,
            bool force,
            string? myPuuid,
            int queueId,
            string? gameMode,
            CurrentPartyDetectionResult partyDetection)
        {
            string signature = CurrentRosterSnapshotCache.RosterSignature(
                team1.Select(member => member.Puuid), team2.Select(member => member.Puuid));
            bool visualStatisticsChanged = PrepareVisualStatistics(team1, team2, myPuuid, queueId);

            _encounterSelfPuuid = myPuuid;
            bool team1Mine = !string.IsNullOrWhiteSpace(myPuuid) && team1.Any(m => m.Puuid == myPuuid);
            bool team2Mine = !string.IsNullOrWhiteSpace(myPuuid) && team2.Any(m => m.Puuid == myPuuid);
            string Title(bool red, bool mine, int count)
            {
                if (!_sidesKnown) return $"{(red ? "敌方" : "我方")} · 待确认";
                string suffix = mine ? " · 我方" : team1Mine || team2Mine ? " · 敌方" : "";
                return $"{(red ? "红方" : "蓝方")} ({count}){suffix}";
            }
            _teamTitleBase1 = Title(false, team1Mine, team1.Count(m => !string.IsNullOrWhiteSpace(m.Puuid) || m.IsBot));
            _teamTitleBase2 = Title(true, team2Mine, team2.Count(m => !string.IsNullOrWhiteSpace(m.Puuid) || m.IsBot));
            if (IsHandleCreated && (signature != _lastSignature ||
                _encounterHistoryOwner != $"{PlayerHistorySession.Key}:{myPuuid}"))
            {
                var players = team1.Concat(team2).Where(member => !member.IsBot).Select(member => member.Puuid)
                    .Append(myPuuid ?? "").Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToArray();
                _ = PrefetchRosterHistoryAsync(players);
            }

            // 阶段重试和手动刷新也复用原位控件，避免移除再添加引起背景闪白和滚动位置跳动。
            if (signature == _lastSignature && _lastRenderedPhase == Program.GameMain.gameFlowPhase &&
                CanKeepPlayerCards(panelTeam1, team1, myPuuid, queueId, gameMode) &&
                CanKeepPlayerCards(panelTeam2, team2, myPuuid, queueId, gameMode))
            {
                PrepareChampSelectAssessments(signature, team1, team2, myPuuid);
                if (force || visualStatisticsChanged)
                {
                    // 设置变更仍需重新准备公告，并用已加载的战绩补齐评估结果。
                    PrepareGameAssessments(signature, team1, team2);
                    foreach (var card in panelTeam1.Controls.OfType<LivePlayerForm>()
                        .Concat(panelTeam2.Controls.OfType<LivePlayerForm>()))
                        card.ReplayRecentPerformance();
                }
                // 名单相同时英雄仍可能从未知变为已选择，或在选人阶段换选。
                // 原地更新英雄，保留已加载的战绩和一次性公告状态。
                UpdateCurrentChampions(panelTeam1, team1);
                UpdateCurrentChampions(panelTeam2, team2);
                // 房间标识可能比阵容晚到达；同一阵容也要更新开黑标签。
                ApplyPremadeResult(partyDetection);
                LayoutPlayerCards();
                UpdateRecentEncounters();
                TrySendChampSelectKdaAnnouncement();
                return;
            }
            // ResetRosterCache clears the signature at the end of a match: never reuse the previous game's cards.
            var reusableCards = string.IsNullOrEmpty(_lastSignature)
                ? new Dictionary<string, LivePlayerForm>(StringComparer.Ordinal)
                : panelTeam1.Controls.OfType<LivePlayerForm>()
                    .Concat(panelTeam2.Controls.OfType<LivePlayerForm>())
                    .Where(card => !string.IsNullOrWhiteSpace(card.Puuid))
                    .DistinctBy(card => card.Puuid, StringComparer.Ordinal)
                    .ToDictionary(card => card.Puuid!, StringComparer.Ordinal);
            _lastSignature = signature;
            _lastRenderedPhase = Program.GameMain.gameFlowPhase;
            PrepareChampSelectAssessments(signature, team1, team2, myPuuid);
            PrepareGameAssessments(signature, team1, team2);

            _changingTeams = true;
            panelTeam1.SuspendLayout();
            panelTeam2.SuspendLayout();
            try
            {
                // Detach compatible cards before disposing obsolete controls, including when our side changes color.
                DetachReusablePlayerCards(team1, team1Mine, myPuuid != null, queueId, gameMode, reusableCards);
                DetachReusablePlayerCards(team2, team2Mine, myPuuid != null, queueId, gameMode, reusableCards);
                DisposeChildren(panelTeam1);
                DisposeChildren(panelTeam2);

                AddPlayerCards(panelTeam1, team1, myPuuid, team1Mine, queueId, gameMode, reusableCards);
                AddPlayerCards(panelTeam2, team2, myPuuid, team2Mine, queueId, gameMode, reusableCards);
            }
            finally
            {
                _changingTeams = false;
                panelTeam1.ResumeLayout();
                panelTeam2.ResumeLayout();
            }

            LayoutPlayerCards();

            // 卡片保持固定高度；展开动画与滚动条触发布局时的高度修正相互覆盖，会导致闪烁。

            ApplyPremadeResult(partyDetection);
            _overviewPending = false;
            UpdateOverviewLabels();
            UpdateRecentEncounters();
            _ = LoadPlayerCardsConcurrentlyAsync();
        }

        /// <summary>确认当前队伍的每张卡片仍与玩家、队列和敌我关系兼容，才允许原位刷新。</summary>
        internal static bool CanKeepPlayerCards(
            Control panel,
            List<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> members,
            string? myPuuid, int queueId, string? gameMode)
        {
            var cards = panel.Controls.OfType<LivePlayerForm>().ToArray();
            if (members.Count == 0) return cards.Length == 0 && panel.Controls.Count > 0;
            if (cards.Length != members.Count) return false;
            bool isAlly = myPuuid != null && members.Any(member => member.Puuid == myPuuid);
            return members.Zip(cards).All(pair => pair.First.Puuid == pair.Second.Puuid &&
                pair.Second.CanReuseFor(queueId, gameMode, isAlly, myPuuid != null, pair.First.IsBot));
        }

        /// <summary>客户端可能在名单稳定后才给出英雄和分路。临时缺失时继续使用上一次确认的值。</summary>
        internal static void UpdateCurrentChampions(
            Control panel,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> members)
        {
            var roster = members.Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                .DistinctBy(member => member.Puuid, StringComparer.Ordinal)
                .ToDictionary(member => member.Puuid, StringComparer.Ordinal);
            foreach (LivePlayerForm card in panel.Controls.OfType<LivePlayerForm>())
            {
                if (card.Puuid == null || !roster.TryGetValue(card.Puuid, out var member)) continue;
                if (!string.IsNullOrWhiteSpace(member.Position)) card.UpdatePosition(member.Position);
                _ = card.UpdateCurrentChampionAsync(member.ChampionId);
            }
        }

        /// <summary>
        /// 释放面板中的旧卡片：只 Clear 不 Dispose 会让卡片连同 ToolTip、定时器、
        /// 头像图片和窗口句柄一起泄漏，重建次数多了就会耗光窗口句柄。
        /// </summary>
        private static void DisposeChildren(Control parent)
        {
            var children = parent.Controls.Cast<Control>().ToArray();
            parent.Controls.Clear();
            foreach (var child in children)
            {
                child.Dispose();
            }
        }

        /// <summary>从旧容器移出可复用玩家卡片，避免清空时被释放。</summary>
        internal static void DetachReusablePlayerCards(
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> members,
            bool isAlly, bool teamKnown, int queueId, string? gameMode,
            Dictionary<string, LivePlayerForm> cards)
        {
            foreach (var member in members)
                if (!string.IsNullOrWhiteSpace(member.Puuid) && cards.TryGetValue(member.Puuid, out var card) &&
                    card.CanReuseFor(queueId, gameMode, isAlly, teamKnown, member.IsBot))
                    card.Parent?.Controls.Remove(card);
        }

        /// <summary>将玩家卡片加入对应队伍区域。</summary>
        private void AddPlayerCards(
            FlowLayoutPanel panel,
            List<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> members,
            string? myPuuid,
            bool teamIsAlly,
            int currentQueueId,
            string? currentGameMode,
            Dictionary<string, LivePlayerForm> reusableCards)
        {
            if (members.Count == 0)
            {
                panel.Controls.Add(new AntdUI.Label
                {
                    Text = "暂无玩家信息",
                    AutoSize = true,
                    Padding = new Padding(8)
                });
                return;
            }

            foreach (var member in members)
            {
                // 同一队 = 我方；未知我方 puuid 时不显示队友/对手标识
                bool isAlly = teamIsAlly;
                bool teamKnown = myPuuid != null;
                if (!string.IsNullOrWhiteSpace(member.Puuid) && reusableCards.Remove(member.Puuid, out var existing) &&
                    existing.CanReuseFor(currentQueueId, currentGameMode, isAlly, teamKnown, member.IsBot))
                {
                    panel.Controls.Add(existing);
                    existing.UpdatePosition(member.Position);
                    _ = existing.UpdateCurrentChampionAsync(member.ChampionId);
                    existing.ReplayRecentPerformance();
                    continue;
                }
                var card = new LivePlayerForm(
                    member.Puuid,
                    member.Name,
                    member.ChampionId,
                    member.Position,
                    member.IsBot,
                    isAlly,
                    teamKnown,
                    currentQueueId,
                    currentGameMode, _playerProfileService, _services.ProfileIconService,
                    _matchHistoryService, _services.GameAssetService, _services.RankedStatsService)
                {
                    Width = WindowLayout.Px(panel, PlayerCardPreferredWidth),
                    ClassicVisibleRows = _classicVisibleRows,
                    Height = LivePlayerForm.ClassicHeightFor(panel, _classicVisibleRows),
                    Margin = new Padding(0, 0, WindowLayout.Px(panel, PlayerCardHorizontalMargin), WindowLayout.Px(panel, PlayerCardVerticalMargin)),
                    RefreshPlayerData = _forcePlayerData
                };
                card.SetHistoryFilter(_historyFilter);
                UiTheme.Apply(card);
                card.RecentPerformanceReady += OnPlayerRecentPerformanceReady;
                card.HistoryHasConsumer = RosterHasConsumer;
                card.OverviewChanged += (_, _) => QueueTeamOverview(card);
                panel.Controls.Add(card);
            }
        }
    }
}
