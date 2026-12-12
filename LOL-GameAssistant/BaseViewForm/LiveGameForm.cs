using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LiveGame;
using LOL_GameAssistant.Infrastructure.Pengu;
using GameFlowPhase = LOL_GameAssistant.Domain.LeagueClient.GameFlowPhase;
using Panel = AntdUI.Panel;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    /// <summary>
    /// 对局页：渐变信息栏（呼吸状态点）+ 蓝方/红方渐变队头 + 玩家卡片（展开动效）。
    /// </summary>
    public partial class LiveGameForm : UserControl, IThemeAware
    {
        private System.Windows.Forms.Timer? _autoRefreshTimer;
        private bool _refreshing;
        private bool _layingOutPlayerCards;
        private string _lastSignature = "";
        private string? _myPuuid;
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
        private bool _gameAssessmentSent;
        private bool _gameAssessmentSending;
        private int _gameAssessmentGeneration;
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

        private const int PlayerCardHeight = 440;
        private const int PlayerCardPreferredWidth = 560;
        private const int PlayerCardSingleColumnMaxWidth = 640;
        private const int PlayerCardMinimumWidth = 300;
        private const int PlayerCardHorizontalMargin = 10;
        private const int PlayerCardVerticalMargin = 10;

        /// <summary>初始化 LiveGameForm 的实例状态。</summary>
        public LiveGameForm() : this(
            AppCompositionRoot.LobbyService,
            AppCompositionRoot.PlayerProfileService,
            AppCompositionRoot.ChampionSelectService)
        {
        }

        /// <summary>实时对局页通过应用服务读取游戏流程与当前玩家资料。</summary>
        internal LiveGameForm(
            ILobbyService lobbyService,
            IPlayerProfileService playerProfileService,
            IChampionSelectService championSelectService, IMatchHistoryService? matchHistoryService = null)
        {
            _lobbyService = lobbyService;
            _playerProfileService = playerProfileService;
            _championSelectService = championSelectService;
            _matchHistoryService = matchHistoryService ?? AppCompositionRoot.MatchHistoryService;
            InitializeComponent();
            rootGrid.Padding = new Padding(6);
            rootGrid.RowStyles[0].Height = 48;
            infoBar.Margin = new Padding(3, 0, 3, 4);
            headerTeam1.Height = headerTeam2.Height = 38;
            infoBar.CornerRadius = headerTeam1.CornerRadius = headerTeam2.CornerRadius = 12;
            infoBar.DrawBorder = headerTeam1.DrawBorder = headerTeam2.DrawBorder = true;
            lblGameInfo.Font = new Font(UiMetrics.FontFamily, 10F, FontStyle.Bold);
            lblTeamTitle1.Font = lblTeamTitle2.Font = new Font(UiMetrics.FontFamily, 10.5F, FontStyle.Bold);
            var backToTop = new AntdUI.Button { Text = "回到顶部", Dock = DockStyle.Right, Width = 80 };
            backToTop.Click += (_, _) =>
            {
                panelTeam1.AutoScrollPosition = Point.Empty;
                panelTeam2.AutoScrollPosition = Point.Empty;
                _layoutWorkspace?.ScrollToTop();
                foreach (LivePlayerForm card in panelTeam1.Controls.OfType<LivePlayerForm>()
                    .Concat(panelTeam2.Controls.OfType<LivePlayerForm>())) card.ScrollMatchesToTop();
            };
            lblGameInfo.AutoSize = false;
            lblGameInfo.Dock = DockStyle.Fill;
            lblGameInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblGameInfo.Padding = new Padding(30, 0, 0, 0);
            infoBar.Controls.Add(backToTop);
            backToTop.BringToFront();
            var fetch = new AntdUI.Button { Name = "fetchAllPlayers", Text = "获取数据", Dock = DockStyle.Right, Width = 90, Type = AntdUI.TTypeMini.Primary };
            fetch.Click += async (_, _) =>
            {
                fetch.Loading = true;
                try { await FetchAllPlayersAsync(); }
                finally { if (!fetch.IsDisposed) fetch.Loading = false; }
            };
            infoBar.Controls.Add(fetch);
            fetch.BringToFront();
            infoBar.Controls.Add(_dataFetchNotice);
            _teamQueueTip.SetToolTip(_dataFetchNotice, "近期晚间因官方对 AI 获取数据的管控，晚上 9 点后可能出现对局数据获取失败。可点击获取数据重试。");
            _dataFetchNotice.BringToFront();
            // Fill 控件最后分配剩余空间，给右侧说明和操作按钮留出宽度。
            lblGameInfo.BringToFront();
            lblTeamTitle1.AutoSize = lblTeamTitle2.AutoSize = false;
            panelTeam1.SizeChanged += (_, _) => LayoutPlayerCards();
            panelTeam2.SizeChanged += (_, _) => LayoutPlayerCards();
            // DPI 自动缩放、重挂卡片及外边距变化会触发布局，但不一定改变面板大小。
            panelTeam1.Layout += (_, _) => LayoutPlayerCards();
            panelTeam2.Layout += (_, _) => LayoutPlayerCards();
            _teamQueueTag1 = CreateTeamQueueTag();
            _teamQueueTag2 = CreateTeamQueueTag();
            headerTeam1.Controls.Add(_teamQueueTag1);
            headerTeam2.Controls.Add(_teamQueueTag2);
            _teamQueueTag1.BringToFront();
            _teamQueueTag2.BringToFront();
            ConfigureReferenceOverview();
            headerTeam1.Resize += (_, _) => LayoutTeamQueueTags();
            headerTeam2.Resize += (_, _) => LayoutTeamQueueTags();
            this.Load += LiveGameForm_Load;
            Resize += (_, _) => LayoutPlayerCards();
            this.Disposed += (_, _) =>
            {
                if (Interlocked.Exchange(ref _dataDisposed, 1) != 0) return;
                _dataLifetime.Cancel();
                _champSelectAnnouncementLifetime.Cancel();
                _champSelectAnnouncementLifetime.Dispose();
                _dataLifetime.Dispose();
                ResetEncounterHistory();
                ResetHistoryParties();
                _autoRefreshTimer?.Dispose();
                _teamQueueTip.Dispose();
            };
            LayoutTeamQueueTags();
            UiTheme.Apply(this);
        }

        internal void AttachLayoutSelector(Control selector, Control settingsButton)
        {
            var holder = new Panel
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
            infoBar.Layout += (_, _) =>
                _gameSubtitle.Width = Math.Max(0, lblGameInfo.Right - _gameSubtitle.Left);
            _gameSubtitle.AutoEllipsis = true;
            infoBar.Controls.Add(holder);
            holder.BringToFront();
            _dataFetchNotice.BringToFront();
            lblGameInfo.BringToFront();
        }

        /// <summary>加载对局页面并初始化刷新和展示逻辑。</summary>
        private void LiveGameForm_Load(object? sender, EventArgs e)
        {
            lblGameInfo.Text = "暂无对局信息，进入对局后自动展示";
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
            lblGameInfo.ForeColor = palette.TextPrimary;
            _dataFetchNotice.ForeColor = palette.IsDark
                ? Color.FromArgb(255, 213, 128)
                : Color.FromArgb(148, 96, 0);
            _layoutWorkspace?.ApplyTheme(palette);
            _teamOverview1.ForeColor = _teamOverview2.ForeColor = Color.FromArgb(190, 215, 232);
            _gameSubtitle.ForeColor = palette.TextSecondary;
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
        }

        /// <summary>重新安排双方队伍组队标签的位置。</summary>
        private void LayoutTeamQueueTags()
        {
            LayoutTeamQueueTag(headerTeam1, lblTeamTitle1, _teamQueueTag1);
            LayoutTeamQueueTag(headerTeam2, lblTeamTitle2, _teamQueueTag2);
        }

        /// <summary>按当前队伍区域尺寸设置组队标签的位置。</summary>
        private static void LayoutTeamQueueTag(GradientPanel header, AntdUI.Label title, AntdUI.Label tag)
        {
            if (header.ClientSize.Width <= 0) return;

            int width = Math.Clamp(TextRenderer.MeasureText(tag.Text, tag.Font).Width + 16, 48, 132);
            tag.Size = new Size(width, 22);
            tag.Location = new Point(Math.Max(4, header.ClientSize.Width - width - 10), 8);
            title.Padding = Padding.Empty;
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
            tag.Visible = true;
            _teamQueueTip.SetToolTip(tag, $"{status}：{detail}");
            LayoutTeamQueueTags();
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
            _autoRefreshTimer.Enabled = enabled;
        }

        /// <summary>定时刷新当前对局信息。</summary>
        private async void AutoRefreshTick()
        {
            // 仅在对局标签页可见时刷新，避免后台频繁请求
            if (Program.GameMain.IsLiveGamePageVisible)
            {
                await AddView();
            }
        }

        private bool _forcePlayerData;

        public async Task FetchAllPlayersAsync()
        {
            if (_refreshing || IsDisposed) return;
            // 名单一致时普通刷新会保留卡片；手动获取必须重新读取每位玩家。
            _lastSignature = "";
            ResetEncounterHistory();
            if (_lobbyService is LOL_GameAssistant.Infrastructure.LeagueClient.LegacyLobbyService lobby)
                lobby.InvalidateSession();
            var histories = PlayerHistoryRepository.For(_matchHistoryService);
            foreach (var card in panelTeam1.Controls.OfType<LivePlayerForm>().Concat(panelTeam2.Controls.OfType<LivePlayerForm>()))
                if (!string.IsNullOrWhiteSpace(card.Puuid)) histories.InvalidatePlayer(card.Puuid);
            _forcePlayerData = true;
            try { await AddView(force: true); }
            finally { _forcePlayerData = false; }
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
        private async Task<LobbySnapshot?> ReadPartyLobbyAsync()
        {
            int generation = _partySnapshotGeneration;
            var lobby = await _lobbyService.GetLobbyAsync();
            if (IsDisposed || generation != _partySnapshotGeneration) return null;
            if (lobby != null) _partySnapshots.ObserveLobby(lobby);
            return lobby;
        }

        /// <summary>保存当前大厅组队信息，供后续阶段恢复使用。</summary>
        public async Task CapturePartyLobbyAsync()
        {
            try { await ReadPartyLobbyAsync(); }
            catch { /* 大厅端点进入游戏后可能不可用，保留本轮已确认的成员。 */ }
        }

        /// <summary>保存 KDA 发送设置后重新读取当前阵容，让选人和对局开关立即生效。</summary>
        public void RefreshKdaAnnouncements()
        {
            if (IsDisposed || Program.GameMain.gameFlowPhase is not (GameFlowPhase.ChampSelect or GameFlowPhase.InProgress)) return;
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress &&
                !Program.GameMain.IsLiveGamePageVisible &&
                !AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaAnnouncementEnabled) return;
            _ = AddView(force: true);
        }

        /// <summary>
        /// 刷新对局信息；<paramref name="force"/> 为 true 时重新评估公告状态，兼容的卡片仍原地更新。
        /// </summary>
        public async Task AddView(bool force = false)
        {
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                // 缓存的 gameFlowPhase 只由 WebSocket 事件驱动，而 LCU 订阅时不会补发当前阶段，
                // 所以启动/重连时若已经在大厅或对局中，这个值会停在默认值，
                // 表现就是"点刷新没反应"。用户主动刷新、或当前阶段不可渲染时，主动问一次 LCU。
                var phase = Program.GameMain.gameFlowPhase;
                if (force || !IsRenderablePhase(phase))
                {
                    long revision = Program.GameMain.GameFlowRevision;
                    string? livePhase = await _lobbyService.GetGameFlowPhaseAsync();
                    if (revision != Program.GameMain.GameFlowRevision) return;
                    Program.GameMain.ApplyGameFlowPhase(livePhase, revision);
                    phase = Program.GameMain.gameFlowPhase;
                }

                _rosterSnapshots.ObservePhase(phase);
                if (phase == GameFlowPhase.ChampSelect)
                {
                    LobbySnapshot? gameInfo = _rosterSnapshots.ResolveLobby(await ReadPartyLobbyAsync());
                    ChampionSelectionSnapshot? selection = _rosterSnapshots.ResolveSelection(await _championSelectService.GetSessionAsync());
                    if (selection != null)
                    {
                        string? selectionMyPuuid = selection.MyTeam
                            .FirstOrDefault(member => member.CellId == selection.LocalPlayerCellId)?.Puuid;
                        selectionMyPuuid ??= gameInfo?.LocalPlayerPuuid;
                        selectionMyPuuid ??= await GetMyPuuidAsync();
                        ActiveGameSnapshot? flow = null;
                        // 选人阶段也尝试取得双方的组队标识；失败仍可显示选人阵容。
                        try { flow = await _lobbyService.GetCurrentSessionAsync(); }
                        catch { /* 会话切换时仍可使用大厅信息。 */ }
                        string mode = !string.IsNullOrWhiteSpace(gameInfo?.GameMode)
                            ? gameInfo.GameMode : flow?.GameMode ?? "选人阶段";
                        int queueId = gameInfo?.QueueId is > 0 ? gameInfo.QueueId : flow?.QueueId ?? 0;
                        SetGameInfo(mode, queueId);
                        RenderTeams(
                            MapSelectionMembers(selection.MyTeam, flow, gameInfo),
                            MapSelectionMembers(selection.TheirTeam, flow, gameInfo),
                            force,
                            selectionMyPuuid,
                            queueId,
                            mode);
                        return;
                    }

                    // 极短暂的选人会话切换期可能拿不到 session，继续用大厅数据兜底展示。
                    if (gameInfo == null)
                    {
                        lblGameInfo.Text = "未获取到选人阵容";
                        return;
                    }

                    SetGameInfo(gameInfo.GameMode, gameInfo.QueueId);
                    // 大厅/选人阶段优先取本地成员 puuid，判断我方队伍
                    string? myPuuid = string.IsNullOrEmpty(gameInfo.LocalPlayerPuuid)
                        ? await GetMyPuuidAsync()
                        : gameInfo.LocalPlayerPuuid;
                    RenderTeams(
                        gameInfo.Team100,
                        gameInfo.Team200,
                        force,
                        myPuuid,
                        gameInfo.QueueId,
                        gameInfo.GameMode);
                }
                else if (phase == GameFlowPhase.Lobby)
                {
                    LobbySnapshot? gameInfo = _rosterSnapshots.ResolveLobby(await ReadPartyLobbyAsync());
                    if (gameInfo == null)
                    {
                        lblGameInfo.Text = "未获取到大厅信息";
                        return;
                    }

                    SetGameInfo(gameInfo.GameMode, gameInfo.QueueId);
                    string? myPuuid = string.IsNullOrEmpty(gameInfo.LocalPlayerPuuid)
                        ? await GetMyPuuidAsync()
                        : gameInfo.LocalPlayerPuuid;
                    RenderTeams(
                        gameInfo.Team100,
                        gameInfo.Team200,
                        force,
                        myPuuid,
                        gameInfo.QueueId,
                        gameInfo.GameMode);
                }
                else if (phase == GameFlowPhase.InProgress)
                {
                    ActiveGameSnapshot? session = _rosterSnapshots.ResolveSession(await _lobbyService.GetCurrentSessionAsync());
                    if (session == null)
                    {
                        lblGameInfo.Text = "未获取到对局信息";
                        return;
                    }

                    if (!_partyRecoveryAttempted)
                    {
                        _partyRecoveryAttempted = true;
                        await CapturePartyLobbyAsync();
                    }
                    string liveGameMode = await AppCompositionRoot.LiveClientGameStateService.GetGameModeAsync() ?? "";
                    string currentMode = string.IsNullOrWhiteSpace(liveGameMode) ? session.GameMode : liveGameMode;
                    SetGameInfo(currentMode, session.QueueId);
                    // 对局中通过当前召唤师接口获取 puuid
                    string? myPuuid = await GetMyPuuidAsync();
                    RenderTeams(
                        session.TeamOne,
                        session.TeamTwo,
                        force,
                        myPuuid,
                        session.QueueId,
                        currentMode);
                }
                else
                {
                    // 当前阶段拿不到阵容（匹配中、结算中、空闲等）。
                    // 至少要给出阶段提示，否则点了刷新界面毫无变化，看起来就像按钮坏了。
                    if (panelTeam1.Controls.Count == 0 && panelTeam2.Controls.Count == 0)
                    {
                        lblGameInfo.Text = $"{phase.GetChineseName()} · 当前阶段暂无对局数据";
                    }
                }
            }
            finally
            {
                _refreshing = false;
            }
        }

        /// <summary>
        /// 该阶段能否拿到阵容数据（其余阶段如匹配中/结算中/空闲都取不到）。
        /// </summary>
        private static bool IsRenderablePhase(GameFlowPhase phase) =>
            phase is GameFlowPhase.Lobby or GameFlowPhase.ChampSelect or GameFlowPhase.InProgress;

        /// <summary>将选人阶段成员转换为队伍展示所需的身份信息。</summary>
        private static IReadOnlyList<GameTeamMember> MapSelectionMembers(
            IReadOnlyList<ChampionSelectionMember> members,
            ActiveGameSnapshot? flow,
            LobbySnapshot? lobby)
        {
            var flowByPuuid = (flow?.TeamOne ?? Array.Empty<GameTeamMember>())
                .Concat(flow?.TeamTwo ?? Array.Empty<GameTeamMember>())
                .Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                .DistinctBy(member => member.Puuid, StringComparer.Ordinal)
                .ToDictionary(member => member.Puuid, StringComparer.Ordinal);
            var lobbyByPuuid = (lobby?.PartyMembers ?? Array.Empty<GameTeamMember>())
                .Concat(lobby?.Team100 ?? Array.Empty<GameTeamMember>())
                .Concat(lobby?.Team200 ?? Array.Empty<GameTeamMember>())
                .Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                .DistinctBy(member => member.Puuid, StringComparer.Ordinal)
                .ToDictionary(member => member.Puuid, StringComparer.Ordinal);

            return members.OrderBy(member => member.CellId).Select(member =>
            {
                string puuid = member.Puuid ?? "";
                flowByPuuid.TryGetValue(puuid, out GameTeamMember? flowMember);
                lobbyByPuuid.TryGetValue(puuid, out GameTeamMember? lobbyMember);
                return new GameTeamMember
                {
                    Puuid = puuid,
                    SummonerName = !string.IsNullOrWhiteSpace(flowMember?.SummonerName)
                        ? flowMember.SummonerName
                        : string.IsNullOrWhiteSpace(puuid) ? $"玩家 {member.CellId}" : "加载玩家信息…",
                    ChampionId = member.ChampionId,
                    Position = member.AssignedPosition,
                    PartyId = !string.IsNullOrWhiteSpace(flowMember?.PartyId)
                        ? flowMember.PartyId : lobbyMember?.PartyId ?? "",
                    TeamParticipantId = flowMember?.TeamParticipantId ?? 0
                };
            }).ToArray();
        }

        /// <summary>
        /// 获取当前登录召唤师的 puuid（带缓存，用于判断队友/对手）。
        /// </summary>
        private async Task<string?> GetMyPuuidAsync()
        {
            if (!string.IsNullOrEmpty(_myPuuid)) return _myPuuid;
            try
            {
                _myPuuid = (await _playerProfileService.GetCurrentAsync())?.Puuid;
            }
            catch
            {
                // 获取失败时按未知队伍处理，不阻塞对局展示
            }
            return _myPuuid;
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
            UpdateTeamOverview();
        }

        /// <summary>根据当前对局信息构建双方队伍卡片。</summary>
        private void RenderTeams(
            IReadOnlyList<GameTeamMember> team1,
            IReadOnlyList<GameTeamMember> team2,
            bool force,
            string? myPuuid,
            int queueId,
            string? gameMode)
        {
            _partySnapshots.ObserveSession(team1.Concat(team2));
            team1 = _partySnapshots.Restore(team1);
            team2 = _partySnapshots.Restore(team2);
            RenderTeamsCore(
                team1.Select(m => (m.Puuid, m.SummonerName, m.ChampionId, m.Position, m.IsBot)).ToList(),
                team2.Select(m => (m.Puuid, m.SummonerName, m.ChampionId, m.Position, m.IsBot)).ToList(),
                force,
                myPuuid,
                queueId,
                gameMode,
                CurrentPartyDetector.Detect(team1, team2));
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

            int count1 = team1.Count(m => !string.IsNullOrWhiteSpace(m.Puuid) || m.IsBot);
            int count2 = team2.Count(m => !string.IsNullOrWhiteSpace(m.Puuid) || m.IsBot);

            // 判断哪一队是我方，用于表头“我方/敌方”标识
            bool team1Mine = myPuuid != null && team1.Any(m => m.Puuid == myPuuid);
            bool team2Mine = myPuuid != null && team2.Any(m => m.Puuid == myPuuid);
            bool anyMine = team1Mine || team2Mine;
            string suffix1 = team1Mine ? " · 我方" : (anyMine ? " · 敌方" : "");
            string suffix2 = team2Mine ? " · 我方" : (anyMine ? " · 敌方" : "");
            lblTeamTitle1.Text = $"蓝方 ({count1}){suffix1}";
            lblTeamTitle2.Text = $"红方 ({count2}){suffix2}";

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
                panelTeam1.ResumeLayout();
                panelTeam2.ResumeLayout();
            }

            LayoutPlayerCards();

            // 卡片保持固定高度；展开动画与滚动条触发布局时的高度修正相互覆盖，会导致闪烁。

            _teamTitleBase1 = lblTeamTitle1.Text;
            _teamTitleBase2 = lblTeamTitle2.Text;
            ApplyPremadeResult(partyDetection);
            UpdateRecentEncounters();
            SyncDisplayLayout();
            _ = LoadPlayerCardsConcurrentlyAsync();
        }

        private Task PrefetchRosterHistoryAsync(string[] players)
        {
            var token = _dataLifetime.Token;
            return Task.Run(async () =>
            {
                try
                {
                    await Task.WhenAll(players.Select(puuid => PlayerHistoryRepository.For(_matchHistoryService)
                        .GetBatchAsync(puuid, token)));
                }
                catch (OperationCanceledException) { }
            });
        }

        internal Task LoadPlayerCardsConcurrentlyAsync() => Task.WhenAll(panelTeam1.Controls.OfType<LivePlayerForm>()
            .Concat(panelTeam2.Controls.OfType<LivePlayerForm>()).Select(card => card.EnsureDataLoadedAsync()));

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

        /// <summary>同步玩家当前所选英雄，避免沿用旧阶段头像。</summary>
        internal static void UpdateCurrentChampions(
            Control panel,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> members)
        {
            var champions = members.Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                .DistinctBy(member => member.Puuid, StringComparer.Ordinal)
                .ToDictionary(member => member.Puuid, member => member.ChampionId, StringComparer.Ordinal);
            foreach (LivePlayerForm card in panel.Controls.OfType<LivePlayerForm>())
            {
                if (card.Puuid != null && champions.TryGetValue(card.Puuid, out int championId))
                    _ = card.UpdateCurrentChampionAsync(championId);
            }
        }

        /// <summary>
        /// 按当前选人阵容建立一次性公告的等待清单，只登记我方玩家：
        /// 敌方战绩照常显示在卡片上，但不参与公告汇总，公告也不再等他们。
        /// 阵容未变时保留已完成结果，强制刷新不会重复发送；阵容变更时才丢弃上一套结果。
        /// </summary>
        private void PrepareChampSelectAssessments(
            string signature,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team1,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team2,
            string? myPuuid)
        {
            bool enabled = Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect &&
                AppCompositionRoot.ApplicationSettingsStore.Load().ChampSelectKdaAnnouncementEnabled;
            if (!enabled)
            {
                ResetChampSelectAssessments();
                return;
            }

            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> allyTeam =
                myPuuid != null && team1.Any(member => member.Puuid == myPuuid)
                    ? team1
                    : myPuuid != null && team2.Any(member => member.Puuid == myPuuid)
                        ? team2
                        : Enumerable.Empty<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)>();

            var allies = allyTeam.ToArray();
            if (string.Equals(signature, _champSelectAssessmentSignature, StringComparison.Ordinal))
            {
                // 换楼只更新楼层，不清空已完成评估，也不重复发送。
                _champSelectAssessmentOrder.Clear();
                _champSelectAssessmentOrder.AddRange(allies.Select(member => member.Puuid));
                return;
            }
            ResetChampSelectAssessments();
            _champSelectAssessmentOrder.AddRange(allies.Select(member => member.Puuid));
            _champSelectAssessmentSignature = signature;
            foreach (string puuid in allies
                         .Where(member => !member.IsBot)
                         .Select(member => member.Puuid)
                         .Where(puuid => !string.IsNullOrWhiteSpace(puuid)))
            {
                _expectedChampSelectAssessmentPuuids.Add(puuid);
            }
        }

        /// <summary>切换选人阶段时取消待发送任务并重置本局发送状态。</summary>
        internal void OnChampionSelectPhaseChanged(bool active)
        {
            if (_champSelectPhaseActive == active) return;
            _champSelectPhaseActive = active;
            _champSelectAnnouncementDelivery = new();
            ResetChampSelectAssessments();
            if (active) TrySendChampSelectKdaAnnouncement();
        }

        /// <summary>清理阵容结果并取消旧阵容的等待，保留本次选人已发送标记。</summary>
        private void ResetChampSelectAssessments()
        {
            _champSelectAnnouncementLifetime.Cancel();
            _champSelectAnnouncementLifetime.Dispose();
            _champSelectAnnouncementLifetime = new();
            if (!_champSelectAnnouncementDelivery.IsSent)
                _champSelectAnnouncementDelivery = new();
            _champSelectAssessments.Clear();
            _champSelectAssessmentOrder.Clear();
            _expectedChampSelectAssessmentPuuids.Clear();
            _champSelectAssessmentSignature = "";
        }

        /// <summary>准备本局玩家表现评估的数据和发送状态。</summary>
        private void PrepareGameAssessments(
            string signature,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team1,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team2)
        {
            bool enabled = Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress;
            if (!enabled)
            {
                ResetGameAssessments();
                return;
            }
            if (string.Equals(signature, _gameAssessmentSignature, StringComparison.Ordinal))
            {
                // 强制重建卡片时同步位置，保留评估与公告状态，小键盘仍对应当前卡片顺序。
                _gameAssessmentRoster.Clear();
                _expectedGameAssessmentPuuids.Clear();
                foreach (var member in team1) AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "蓝方");
                foreach (var member in team2) AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "红方");
                return;
            }

            ResetGameAssessments();
            _gameAssessmentSignature = signature;
            foreach (var member in team1)
                AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "蓝方");
            foreach (var member in team2)
                AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "红方");
            if (_gameAssessmentRoster.Count > 0 &&
                AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaAnnouncementEnabled)
                _ = SendGameAssessmentsAfterTimeoutAsync(signature);
        }

        /// <summary>将一名玩家加入本局评估集合。</summary>
        private void AddGameAssessmentPlayer(string puuid, string name, bool isBot, string team)
        {
            puuid ??= "";
            _gameAssessmentRoster.Add((puuid, name ?? "未知玩家", team));
            if (!isBot && !string.IsNullOrWhiteSpace(puuid))
                _expectedGameAssessmentPuuids.Add(puuid);
        }

        /// <summary>清空本局评估缓存及相关发送标记。</summary>
        private void ResetGameAssessments()
        {
            unchecked { _gameAssessmentGeneration++; }
            _gameAssessments.Clear();
            _expectedGameAssessmentPuuids.Clear();
            _gameAssessmentRoster.Clear();
            _gameAssessmentSignature = "";
            _gameAssessmentSent = false;
            _gameAssessmentSending = false;
        }

        /// <summary>等待评估结果或超时后发送已有的本局测评内容。</summary>
        private async Task SendGameAssessmentsAfterTimeoutAsync(string signature)
        {
            await Task.Delay(TimeSpan.FromSeconds(45));
            if (IsDisposed || signature != _gameAssessmentSignature || _gameAssessmentSent ||
                Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
            // 单局详情补取可能仍在进行；不能把尚未返回的玩家提前喊成“无数据”。
            for (int attempt = 0; attempt < 3 &&
                 !_expectedGameAssessmentPuuids.All(puuid => _gameAssessments.ContainsKey(puuid)); attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                if (IsDisposed || signature != _gameAssessmentSignature || _gameAssessmentSent ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
            }
            SendGameKdaAnnouncement();
        }

        /// <summary>接收玩家近期表现结果并更新本局评估状态。</summary>
        private void OnPlayerRecentPerformanceReady(object? sender, PlayerRecentPerformanceEventArgs result)
        {
            if (IsDisposed) return;
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect && _visualStatisticsPlayers.Contains(result.Puuid))
            {
                _visualStatistics[result.Puuid] = PenguPlayerStatistic.FromAssessment(result.Assessment);
                PublishVisualStatistics();
            }
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress)
            {
                if (!_expectedGameAssessmentPuuids.Contains(result.Puuid)) return;
                _gameAssessments[result.Puuid] = result;
                if (_expectedGameAssessmentPuuids.All(puuid => _gameAssessments.ContainsKey(puuid)))
                    SendGameKdaAnnouncement();
                return;
            }
            if (_champSelectAnnouncementDelivery.IsSent || Program.GameMain.gameFlowPhase != GameFlowPhase.ChampSelect ||
                !_expectedChampSelectAssessmentPuuids.Contains(result.Puuid)) return;

            _champSelectAssessments[result.Puuid] = result;
            TrySendChampSelectKdaAnnouncement();
        }

        internal bool AreChampSelectAssessmentsReady =>
            _expectedChampSelectAssessmentPuuids.Count > 0 &&
            _expectedChampSelectAssessmentPuuids.All(puuid =>
                _champSelectAssessments.GetValueOrDefault(puuid)?.Assessment != null);

        private void TrySendChampSelectKdaAnnouncement()
        {
            if (IsDisposed || !_champSelectPhaseActive || _champSelectAnnouncementDelivery.IsSent ||
                !AreChampSelectAssessmentsReady || Program.GameMain?.gameFlowPhase != GameFlowPhase.ChampSelect) return;
            var token = _champSelectAnnouncementLifetime.Token;
            _ = _champSelectAnnouncementDelivery.SendAsync(
                SendChampSelectKdaAnnouncementAsync,
                () => !IsDisposed && _champSelectPhaseActive && AreChampSelectAssessmentsReady &&
                    Program.GameMain?.gameFlowPhase == GameFlowPhase.ChampSelect &&
                    AppCompositionRoot.ApplicationSettingsStore.Load().ChampSelectKdaAnnouncementEnabled,
                token);
        }

        /// <summary>启动游戏内逐人 KDA 测评发送。</summary>
        private void SendGameKdaAnnouncement()
        {
            if (_gameAssessmentSent || _gameAssessmentSending || _gameAssessmentRoster.Count == 0 ||
                Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
            var settings = AppCompositionRoot.ApplicationSettingsStore.Load();
            if (!settings.GameKdaAnnouncementEnabled) return;

            IReadOnlyList<string> messages = BuildCurrentGameKdaMessages(settings.GameKdaOnePlayerPerLine);
            if (messages.Count == 0) return;

            _gameAssessmentSending = true;
            _ = SendGameKdaAnnouncementAsync(_gameAssessmentSignature,
                _gameAssessmentGeneration, messages, settings);
        }

        /// <summary>快捷键主动发送当前双方评估；不受自动公告开关或已发送标记限制。</summary>
        public async Task SendGameKdaManuallyAsync(int? playerSlot = null)
        {
            if (IsDisposed || Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
            if (_gameAssessmentSending)
            {
                Program.GameMain.infoMsg.AddMsg("对局 KDA 正在发送，请稍后再试。");
                return;
            }
            if (_gameAssessmentRoster.Count == 0)
            {
                await AddView();
                if (IsDisposed || Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress || _gameAssessmentSending) return;
                if (_gameAssessmentRoster.Count == 0)
                {
                    Program.GameMain.infoMsg.AddMsg("阵容尚未就绪，请稍后再按 KDA 快捷键。");
                    return;
                }
            }
            _gameAssessmentSending = true;
            int generation = _gameAssessmentGeneration;
            try
            {
                int? gameTime = await LocalLiveClientDataReader.GetGameTimeSecondsAsync();
                if (IsDisposed || generation != _gameAssessmentGeneration ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
                if (gameTime is null or < 5)
                {
                    Program.GameMain.infoMsg.AddMsg("游戏尚未就绪，请进入对局后再按 KDA 快捷键。");
                    return;
                }
                var settings = AppCompositionRoot.ApplicationSettingsStore.Load();
                // A first hotkey press can now be the first roster load. Allow the cards to
                // complete, but never send a delayed message after leaving this match.
                for (int i = 0; i < 40 && !IsDisposed && generation == _gameAssessmentGeneration &&
                    Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress &&
                    !_expectedGameAssessmentPuuids.All(p => _gameAssessments.ContainsKey(p)); i++)
                    await Task.Delay(100);
                if (IsDisposed || generation != _gameAssessmentGeneration ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
                await WaitForPremadeAnnouncementAsync();
                if (IsDisposed || generation != _gameAssessmentGeneration ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
                IReadOnlyList<string> messages;
                if (playerSlot is int slot)
                {
                    string? message = BuildPlayerKdaMessage(slot);
                    if (message == null)
                    {
                        Program.GameMain.infoMsg.AddMsg("此小键盘位置没有对应玩家，未发送。");
                        return;
                    }
                    messages = BuildPremadeAnnouncementMessages(settings.GameKdaPremadeAnnouncementEnabled, slot).Append(message).ToArray();
                }
                else messages = BuildCurrentGameKdaMessages(settings.GameKdaOnePlayerPerLine);
                var result = await Program.GameMain.SendGameKdaAnnouncementAsync(messages, settings, requireForeground: true);
                if (IsDisposed || generation != _gameAssessmentGeneration) return;
                if (playerSlot == null && result.SentCount == messages.Count && messages.Count > 0) _gameAssessmentSent = true;
                Program.GameMain.infoMsg.AddMsg($"手动对局 KDA：{result.Message}（{result.SentCount}/{messages.Count} 条）");
                RuntimeDiagnostics.Report("对局 KDA 快捷键", "手动发送", result.Message);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Program.GameMain.infoMsg.AddMsg($"手动对局 KDA 未发送：{ex.Message}");
            }
            finally
            {
                if (!IsDisposed && generation == _gameAssessmentGeneration) _gameAssessmentSending = false;
            }
        }

        /// <summary>组织一名玩家的 KDA 测评消息。</summary>
        internal string? BuildPlayerKdaMessage(int slot)
        {
            if (slot is < 0 or > 9) return null;
            string team = slot < 5 ? "蓝方" : "红方";
            var members = _gameAssessmentRoster.Where(member => member.Team == team).ToArray();
            int position = slot % 5;
            if (position >= members.Length) return null;
            var member = members[position];
            _gameAssessments.TryGetValue(member.Puuid, out var result);
            var player = new GameKdaPlayerSummary(team, result?.DisplayName ?? member.Name, result?.Assessment);
            var custom = AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaCustomRemarks;
            if (result?.Assessment is { } assessment && custom.TryGetValue(assessment.Label.ToString(), out string? remark)
                && !string.IsNullOrWhiteSpace(remark))
                return GameKdaAnnouncementBuilder.BuildSharpPlayer(player, position + 1, custom);
            return GameKdaAnnouncementBuilder.Build([player], lineWidths: LoadChatLineWidths()).Single();
        }

        /// <summary>读取后端保存的聊天行宽校准。</summary>
        private static GameChatLineWidths LoadChatLineWidths()
        {
            var settings = AppCompositionRoot.ApplicationSettingsStore.Load();
            return new(settings.GameChatFirstLineWidth, settings.GameChatContinuationLineWidth);
        }

        /// <summary>根据本局玩家集合组织游戏聊天测评消息。</summary>
        private IReadOnlyList<string> BuildCurrentGameKdaMessages(bool onePlayerPerLine)
        {
            var players = _gameAssessmentRoster.Select(member =>
            {
                PlayerRecentPerformanceEventArgs? result = null;
                if (!string.IsNullOrWhiteSpace(member.Puuid))
                    _gameAssessments.TryGetValue(member.Puuid, out result);
                return new GameKdaPlayerSummary(member.Team,
                    result?.DisplayName ?? member.Name, result?.Assessment);
            }).ToArray();
            var messages = BuildPremadeAnnouncementMessages(AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaPremadeAnnouncementEnabled)
                .Concat(GameKdaAnnouncementBuilder.Build(players, onePlayerPerLine, LoadChatLineWidths())).ToArray();
            RuntimeDiagnostics.Report("双方 KDA 文案", "已生成",
                $"蓝方 {players.Count(player => player.Team == "蓝方")} 人，红方 {players.Count(player => player.Team == "红方")} 人，共 {messages.Length} 条；各条字符数 {string.Join(",", messages.Select(message => message.Length))}");
            return messages;
        }

        /// <summary>将逐人 KDA 测评消息交给游戏聊天发送器。</summary>
        private async Task SendGameKdaAnnouncementAsync(string signature, int generation,
            IReadOnlyList<string> messages, LOL_GameAssistant.Domain.Settings.AssistantSettings settings)
        {
            int sentCount = 0;
            try
            {
                while (!IsDisposed && generation == _gameAssessmentGeneration &&
                       signature == _gameAssessmentSignature &&
                       Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress &&
                       AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaAnnouncementEnabled)
                {
                    // InProgress 在加载画面就会出现；实时客户端接口可用后才允许注入聊天按键。
                    int? gameTime = await LocalLiveClientDataReader.GetGameTimeSecondsAsync();
                    if (gameTime is null or < 5)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5));
                        continue;
                    }

                    // 等待游戏就绪或前台期间，卡片可能已经补齐战绩；首条发送前重新生成文案。
                    // 部分发送后保持原批次，避免拆分条数变化导致重复或遗漏。
                    if (sentCount == 0)
                    {
                        await WaitForPremadeAnnouncementAsync();
                        if (IsDisposed || generation != _gameAssessmentGeneration || signature != _gameAssessmentSignature ||
                            Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress ||
                            !AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaAnnouncementEnabled) return;
                        messages = BuildCurrentGameKdaMessages(settings.GameKdaOnePlayerPerLine);
                    }
                    GameShoutSendResult result = await Program.GameMain.SendGameKdaAnnouncementAsync(
                        messages.Skip(sentCount).ToArray(), settings, requireForeground: true);
                    if (IsDisposed || generation != _gameAssessmentGeneration ||
                        signature != _gameAssessmentSignature) return;
                    sentCount += result.SentCount;
                    if (sentCount >= messages.Count)
                    {
                        _gameAssessmentSent = true;
                        Program.GameMain.infoMsg.AddMsg("对局双方近期 KDA 评估已注入游戏聊天；请确认聊天窗口。");
                        RuntimeDiagnostics.Report("对局 KDA 评估", "按键已注入", result.Message);
                        return;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                if (sentCount > 0 && !IsDisposed && generation == _gameAssessmentGeneration)
                    Program.GameMain.infoMsg.AddMsg($"对局 KDA 评估已注入 {sentCount}/{messages.Count} 条，对局结束或设置关闭后停止发送。");
            }
            catch (Exception ex)
            {
                if (IsDisposed || generation != _gameAssessmentGeneration) return;
                Program.GameMain.infoMsg.AddMsg($"对局双方近期 KDA 评估未发送：{ex.Message}");
                RuntimeDiagnostics.Report("对局 KDA 评估", "发送失败", ex.Message);
            }
            finally
            {
                if (!IsDisposed && generation == _gameAssessmentGeneration)
                    _gameAssessmentSending = false;
            }
        }

        /// <summary>组织选人阶段的近期表现测评文本。</summary>
        private string BuildChampSelectKdaAnnouncement(IReadOnlyList<string>? orderedPuuids = null)
        {
            var settings = AppCompositionRoot.ApplicationSettingsStore.Load();
            if (!settings.ChampSelectKdaAnnouncementEnabled) return "";

            var players = (orderedPuuids ?? _champSelectAssessmentOrder)
                .Select((puuid, index) => (Puuid: puuid, Floor: index + 1))
                .Where(member => orderedPuuids != null || _expectedChampSelectAssessmentPuuids.Contains(member.Puuid))
                .Select(member => new ChampSelectKdaPlayerSummary(member.Floor,
                    _champSelectAssessments.GetValueOrDefault(member.Puuid)?.Assessment,
                    _champSelectAssessments.GetValueOrDefault(member.Puuid)?.DisplayName ?? ""));
            return ChampSelectKdaAnnouncementBuilder.Build(players, settings.ChampSelectKdaAnnouncementTemplate);
        }

        /// <summary>将选人阶段测评内容发送到客户端聊天。</summary>
        private async Task<bool> SendChampSelectKdaAnnouncementAsync(CancellationToken token)
        {
            bool CanSend() => !IsDisposed && !token.IsCancellationRequested && _champSelectPhaseActive &&
                AreChampSelectAssessmentsReady &&
                Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect &&
                AppCompositionRoot.ApplicationSettingsStore.Load().ChampSelectKdaAnnouncementEnabled &&
                !AppCompositionRoot.Automation.IsPaused;
            try
            {
                if (!CanSend()) return false;
                // 战绩齐备并等待四秒后发送，使用已确认的开黑信息。
                var session = await _championSelectService.GetSessionAsync(token);
                if (!CanSend()) return false;
                if (session == null || session.MyTeam.Count == 0)
                {
                    RuntimeDiagnostics.Report("选人 KDA 评估", "等待", "当前阵容尚未确认，等待下一次阵容刷新");
                    return false;
                }
                if (!_expectedChampSelectAssessmentPuuids.SetEquals(session.MyTeam
                    .Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                    .Select(member => member.Puuid))) return false;
                // 发出前按最新 CellId 重新生成，避免等待聊天会话时换楼导致编号过期。
                string message = BuildChampSelectKdaAnnouncement(session.MyTeam.OrderBy(member => member.CellId)
                    .Select(member => member.Puuid ?? "").ToArray());
                if (string.IsNullOrWhiteSpace(message)) return false;
                message = AddChampSelectPremadeMessages(message, session,
                    AppCompositionRoot.ApplicationSettingsStore.Load().GameKdaPremadeAnnouncementEnabled);
                string signature = _champSelectAssessmentSignature;
                var result = await AppCompositionRoot.ChampionSelectChatService.SendAsync(message,
                    () => CanSend() && signature == _champSelectAssessmentSignature, token);
                if (!CanSend()) return result.Succeeded;
                if (result.Succeeded)
                    Program.GameMain.infoMsg.AddMsg("选人近期 KDA 评估已发送到聊天窗口。");
                else
                    RuntimeDiagnostics.Report("选人 KDA 评估", "等待重试", result.Message);
                return result.Succeeded;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception e) { if (CanSend()) RuntimeDiagnostics.Report("选人 KDA 评估", "发送失败", e.Message); return false; }
        }

        /// <summary>
        /// 将本局房间标识的分组结果应用到表头与玩家卡片。
        /// </summary>
        private void ApplyPremadeResult(CurrentPartyDetectionResult detection)
        {
            _currentPartyDetection = detection;
            detection = detection.WithHistoryFallback(_historyParties);
            PremadeDetectionResult result = detection.Groups;
            lblTeamTitle1.Text = _teamTitleBase1;
            lblTeamTitle2.Text = _teamTitleBase2;

            SetTeamQueueTag(_teamQueueTag1, detection.GetTeamStatus(0), detection.GetTeamDetail(0));
            SetTeamQueueTag(_teamQueueTag2, detection.GetTeamStatus(1), detection.GetTeamDetail(1));

            ApplyPremadeToPanel(panelTeam1, result);
            ApplyPremadeToPanel(panelTeam2, result);
        }

        /// <summary>重置历史同队关系推断状态。</summary>
        private void ResetHistoryParties()
        {
            _historyPartyCancellation?.Cancel();
            _historyPartyCancellation?.Dispose();
            _historyPartyCancellation = null;
            _historyPartyTask = Task.CompletedTask;
            _historyPartySignature = "";
            _historyParties = new([]);
        }

        /// <summary>当前组队数据不足时启动历史战绩推断。</summary>
        private void StartHistoryPartyFallback(IReadOnlyList<GameTeamMember> blue, IReadOnlyList<GameTeamMember> red)
        {
            if (_currentPartyDetection == null) return;
            if (Program.GameMain.gameFlowPhase is not (GameFlowPhase.ChampSelect or GameFlowPhase.InProgress)) return;
            var teamOne = _currentPartyDetection.NeedsHistoryFallback(0)
                ? blue.Where(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid)).Select(member => new TeamMemberIdentity(member.Puuid, member.SummonerName)).ToArray() : [];
            var teamTwo = _currentPartyDetection.NeedsHistoryFallback(1)
                ? red.Where(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid)).Select(member => new TeamMemberIdentity(member.Puuid, member.SummonerName)).ToArray() : [];
            if (teamOne.Length < 2) teamOne = [];
            if (teamTwo.Length < 2) teamTwo = [];
            string signature = $"{Program.GameMain.gameFlowPhase}:blue:{string.Join(",", teamOne.Select(player => player.Puuid).Order())}|red:{string.Join(",", teamTwo.Select(player => player.Puuid).Order())}";
            if (signature == _historyPartySignature) return;
            ResetHistoryParties();
            _historyPartySignature = signature;
            ApplyPremadeResult(_currentPartyDetection);
            if (teamOne.Length == 0 && teamTwo.Length == 0) return;
            _historyPartyCancellation = new CancellationTokenSource();
            _historyPartyTask = DetectHistoryPartiesAsync(signature, teamOne, teamTwo, _historyPartyCancellation.Token);
        }

        /// <summary>从近期战绩推断可能的同队关系。</summary>
        private async Task DetectHistoryPartiesAsync(string signature, IReadOnlyList<TeamMemberIdentity> blue,
            IReadOnlyList<TeamMemberIdentity> red, CancellationToken cancellationToken)
        {
            try
            {
                var result = await AppCompositionRoot.PremadeDetectionService.DetectAsync(blue, red, cancellationToken);
                if (IsDisposed || cancellationToken.IsCancellationRequested || signature != _historyPartySignature) return;
                _historyParties = result;
                if (_currentPartyDetection != null) ApplyPremadeResult(_currentPartyDetection);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { RuntimeDiagnostics.Report("疑似开黑检测", "未完成", ex.Message); }
        }

        /// <summary>
        /// 给单个队伍面板中的卡片设置/清除开黑标记。
        /// </summary>
        private static void ApplyPremadeToPanel(
            Control panel,
            PremadeDetectionResult result)
        {
            foreach (Control card in panel.Controls)
            {
                if (card is not LivePlayerForm player || player.Puuid == null) continue;
                var group = result.GroupByPuuid.GetValueOrDefault(player.Puuid);
                player.SetPremadeGroup(group?.Index, group?.Names?.ToList(), group?.IsInferred ?? false);
            }
        }

        /// <summary>
        /// 按队伍面板的实际可用宽度重排卡片：在保持最小可读宽度的前提下自动增加列数。
        /// 滚动条和卡片外边距均纳入计算，避免临界宽度下第二张卡片错误换行。
        /// </summary>
        private void LayoutPlayerCards()
        {
            if (IsDisposed || _layingOutPlayerCards) return;
            _layingOutPlayerCards = true;
            try
            {
                ResizePlayerCards(panelTeam1);
                ResizePlayerCards(panelTeam2);
            }
            finally { _layingOutPlayerCards = false; }
        }

        /// <summary>按队伍区域的可用空间调整玩家卡片。</summary>
        private static void ResizePlayerCards(FlowLayoutPanel panel)
        {
            var cards = panel.Controls.OfType<LivePlayerForm>().ToList();
            if (cards.Count == 0 || panel.ClientSize.Width <= 0) return;

            int width = CalculatePlayerCardWidth(panel, cards.Count);
            panel.SuspendLayout();
            try
            {
                panel.FlowDirection = FlowDirection.LeftToRight;
                panel.WrapContents = true;
                foreach (var card in cards)
                {
                    panel.SetFlowBreak(card, false);
                    card.Width = width;
                    card.Height = PlayerCardHeight;
                }
            }
            finally
            {
                panel.ResumeLayout(true);
            }
        }

        /// <summary>计算玩家卡片在当前容器中的目标宽度。</summary>
        private static int CalculatePlayerCardWidth(FlowLayoutPanel panel, int cardCount)
        {
            int contentWidth = panel.ClientSize.Width - panel.Padding.Horizontal;
            if (contentWidth <= 0) return PlayerCardMinimumWidth;

            int margin = panel.Controls.OfType<LivePlayerForm>().Select(card => card.Margin.Horizontal)
                .DefaultIfEmpty(PlayerCardHorizontalMargin).Max();
            // 从能容纳全部玩家的列数向下尝试，预留实际外边距、滚动条及舍入空间。
            for (int columns = cardCount; columns >= 2; columns--)
            {
                int rows = (cardCount + columns - 1) / columns;
                int scrollbar = !panel.VerticalScroll.Visible && NeedsVerticalScrollbar(panel, rows)
                    ? SystemInformation.VerticalScrollBarWidth : 0;
                int width = (contentWidth - scrollbar - columns * margin - 2) / columns;
                if (width >= PlayerCardMinimumWidth) return Math.Min(PlayerCardPreferredWidth, width);
            }

            // 单列时让卡片填充所在队列，避免旧逻辑在窗口变宽后仍停留在固定 450px。
            int singleColumnScrollbar = !panel.VerticalScroll.Visible && NeedsVerticalScrollbar(panel, cardCount)
                ? SystemInformation.VerticalScrollBarWidth
                : 0;
            int singleColumnWidth = contentWidth - singleColumnScrollbar - margin - 2;
            return Math.Max(1, Math.Min(PlayerCardSingleColumnMaxWidth, singleColumnWidth));
        }

        /// <summary>判断当前内容高度是否需要纵向滚动条。</summary>
        private static bool NeedsVerticalScrollbar(FlowLayoutPanel panel, int rows)
        {
            int contentHeight = panel.Padding.Vertical + rows * (PlayerCardHeight + PlayerCardVerticalMargin);
            return contentHeight > panel.ClientSize.Height;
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
                    currentGameMode, _playerProfileService, AppCompositionRoot.ProfileIconService,
                    _matchHistoryService, AppCompositionRoot.GameAssetService, AppCompositionRoot.RankedStatsService)
                {
                    Width = PlayerCardPreferredWidth,
                    Height = PlayerCardHeight,
                    Margin = new Padding(0, 0, PlayerCardHorizontalMargin, PlayerCardVerticalMargin),
                    RefreshPlayerData = _forcePlayerData
                };
                card.SetHistoryFilter(_historyFilter);
                UiTheme.Apply(card);
                card.RecentPerformanceReady += OnPlayerRecentPerformanceReady;
                card.OverviewChanged += (_, _) => { UpdateTeamOverview(); UpdateRecentEncounters(); };
                panel.Controls.Add(card);
            }
        }
    }
}
