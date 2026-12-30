using LOL_GameAssistant.Application.Files;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Profiles;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Helper;
using System.Globalization;
using System.Text;
using Panel = AntdUI.Panel;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    /// <summary>战绩查询页：管理玩家搜索、统计、分页和收藏操作。</summary>
    public partial class BattleQueryForm : UserControl, IThemeAware
    {
        private PlayerProfile? _currentPlayer;
        private IPlayerProfileService _playerProfileService;
        private readonly IProfileIconService _profileIconService;
        private IMatchHistoryService _matchHistoryService;
        private IRankedStatsService _rankedStatsService;
        private readonly IRegionalPlayerQueryFactory? _regionalQueries;
        private string _queryPlatform = "";
        private readonly AntdUI.Select _regionSelect = new() { Width = 185, Height = UiMetrics.ControlHeight };
        private readonly IFavoritePlayerStore _favoritePlayerStore;
        private readonly ITextExportService _textExportService;
        private readonly Func<PlayerNameSearchResult, CancellationToken, Task<PlayerSearchCandidate?>> _pickCandidate;

        private sealed class PlayerSelectionCanceledException : Exception
        { }

        private MatchHistoryResponse? _matchHistory;
        private Image? _ownedPlayerImage;
        private int _totalGameCount;
        private bool _historyTotalKnown = true;
        private bool _exportTruncated;
        private int _currentPage = 1;
        private int _pageSize = 20;
        private const int FilterLoadLimit = 5000;
        private List<MatchHistoryGame>? _filterHistory;
        private string _selectedMode = "全部";
        private bool _suppressModeEvents;
        private readonly AntdUI.Select _modeSelect = new() { Width = 180, Height = UiMetrics.ControlHeight };
        private const int MatchListHorizontalInset = 20;

        private List<FavoritePlayer> _favorites;

        private bool _resizingMatchRows;
        private bool _updatingResponsiveLayout;
        private TableLayoutPanel? _rootLayout;
        private AntdUI.Button? _myHistoryButton;
        private FlowLayoutPanel? _pageSizeArea;
        private AntdUI.Button? _backToTopButton;
        private AntdUI.Panel? _historyHeader;
        private AntdUI.Panel? _viewBar;

        private CancellationTokenSource? _pageLoadCts;
        private readonly UiRequestScope _searchScope = new();
        private readonly UiRequestScope _exportScope = new();
        private string _searchSession = PlayerHistorySession.Key;
        internal sealed record SearchDraft(string Session, string Platform, string Input);

        internal bool CanReleaseWhenIdle => _pageLoadCts == null && !_searchScope.HasActiveRequest &&
            !_exportScope.HasActiveRequest && !_detailScope.HasActiveRequest && !_spectateScope.HasActiveRequest;

        internal SearchDraft CaptureSearchDraft() => new(_searchSession, _queryPlatform, inpSearch.Text);

        internal void RestoreSearchDraft(SearchDraft draft)
        {
            if (draft.Session != PlayerHistorySession.Key) return;
            if (draft.Platform.Length != 0 && _regionalQueries?.Regions.Any(r => r.Platform == draft.Platform) == true)
                SelectQueryRegion(draft.Platform);
            inpSearch.Text = draft.Input;
        }

        private bool _suppressPaginationEvents;
        private readonly ToolTip _playerIdentityTip = new();
        private readonly AntdUI.Label _historyTitle = new();
        private readonly AntdUI.Label _historyHint = new();
        private readonly AntdUI.Panel _searchSurface = new() { Radius = 10, BorderWidth = 1, Padding = new Padding(12) };
        private readonly AntdUI.Panel _profileSurface = new() { Radius = 10, BorderWidth = 1, Padding = new Padding(8) };
        private readonly AntdUI.Label _recordsLabel = new() { Text = "对局记录", TextAlign = ContentAlignment.MiddleCenter };
        private readonly AntdUI.Select _favoriteSelect = new() { Width = 245, Height = UiMetrics.ControlHeight, PlaceholderText = "收藏玩家" };
        private readonly AntdUI.Select _pageSizeSelect = new() { Width = 90, Height = UiMetrics.ControlHeight };

        private readonly AntdUI.Label _playerPlaceholder = new()
        {
            Dock = DockStyle.Fill,
            Text = "查询玩家后显示头像、等级与排位信息",
            TextAlign = ContentAlignment.MiddleCenter
        };

        private readonly FlowLayoutPanel _searchActions = new() { Dock = DockStyle.Top, Height = 42, WrapContents = false };
        private readonly FlowLayoutPanel _favoriteActions = new() { Dock = DockStyle.Bottom, Height = 42, WrapContents = true };
        private RankedQueue? solo, flex;

        /// <summary>初始化 BattleQueryForm 的实例状态。</summary>
        public BattleQueryForm() : this(
            AppCompositionRoot.PlayerProfileService,
            AppCompositionRoot.ProfileIconService,
            AppCompositionRoot.MatchHistoryService,
            AppCompositionRoot.RankedStatsService,
            AppCompositionRoot.FavoritePlayerStore,
            AppCompositionRoot.TextExportService, regionalQueries: AppCompositionRoot.RegionalPlayerQueries)
        {
        }

        /// <summary>战绩查询页只依赖应用服务，不直接解析 LCU JSON 或调用静态数据接口。</summary>
        internal BattleQueryForm(
            IPlayerProfileService playerProfileService,
            IProfileIconService profileIconService,
            IMatchHistoryService matchHistoryService,
            IRankedStatsService rankedStatsService,
            IFavoritePlayerStore favoritePlayerStore,
            ITextExportService textExportService,
            IRegionalPlayerQueryFactory? regionalQueries = null,
            Func<PlayerNameSearchResult, CancellationToken, Task<PlayerSearchCandidate?>>? pickCandidate = null,
            LOL_GameAssistant.Application.GameData.IGameAssetService? listAssets = null,
            LOL_GameAssistant.Application.GameData.IChampionCatalog? listChampions = null,
            IPlayerSpectateService? playerSpectateService = null)
        {
            _playerProfileService = playerProfileService;
            _playerSpectateService = playerSpectateService ?? AppCompositionRoot.PlayerSpectateService;
            _regionalQueries = regionalQueries;
            _profileIconService = profileIconService;
            _matchHistoryService = matchHistoryService;
            _rankedStatsService = rankedStatsService;
            _favoritePlayerStore = favoritePlayerStore;
            _textExportService = textExportService;
            _pickCandidate = pickCandidate ?? PickCandidateAsync;
            _listAssets = listAssets ?? AppCompositionRoot.GameAssetService;
            _listChampions = listChampions ?? AppCompositionRoot.ChampionCatalog;
            _favorites = UiDesignMode.IsActive(this) ? [] : _favoritePlayerStore.Load();
            InitializeComponent();
            inpSearch.TextChanged += (_, _) => _searchSession = PlayerHistorySession.Key;
            WindowLayout.ConfigureDpi(this);
            Resize += (_, _) => UpdateResponsiveLayout();
            DpiChangedAfterParent += (_, _) => UpdateResponsiveLayout();
            stackMatches.SizeChanged += (_, _) => ResizeMatchRows();
            stackMatches.Scroll += (_, _) => LoadVisibleMatchIcons();
            stackMatches.VisibleChanged += (_, _) => LoadVisibleMatchIcons();
            ConfigureCopyablePlayerIdentity();
            InitializeModernLayout();
            Disposed += (_, _) =>
            {
                _searchScope.Dispose();
                _exportScope.Dispose();
                _spectateScope.Dispose();
                _detailScope.Dispose();
                CancelPageLoad();
                _playerIdentityTip.Dispose();
                _ownedPlayerImage?.Dispose();
            };
        }

        /// <summary>组装战绩查询界面的现代布局和操作控件。</summary>
        private void InitializeModernLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(UiMetrics.SpaceLarge, UiMetrics.SpaceMedium, UiMetrics.SpaceLarge, 10) };
            _rootLayout = root;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));

            inpSearch.Width = 420;
            inpSearch.Height = UiMetrics.ControlHeight;
            _searchActions.Controls.Add(inpSearch);
            RefreshRegionChoices();
            _regionSelect.Enabled = _regionalQueries != null;
            _regionSelect.SelectedIndexChanged += (_, _) =>
            {
                if (_regionSelect.SelectedValue is PlayerQueryRegion region) SelectQueryRegion(region.Platform);
            };
            _playerIdentityTip.SetToolTip(_regionSelect, "跨区查询请使用 PUUID；跨区排位、回放及本机英雄档案不可用。");
            _searchActions.Controls.Add(_regionSelect);
            _searchActions.Controls.Add(btnSearch);
            var myHistory = new AntdUI.Button { Text = "我的战绩", Size = new Size(92, UiMetrics.ControlHeight), Margin = new Padding(6, 1, 0, 0) };
            _myHistoryButton = myHistory;
            myHistory.Click += async (_, _) =>
            {
                if (IsDisposed) return;
                SelectQueryRegion("");
                using var request = _searchScope.Begin();
                try
                {
                    PlayerProfile? self = await _playerProfileService.GetCurrentAsync(request.Token);
                    if (request.IsCurrent && !string.IsNullOrWhiteSpace(self?.Puuid)) await PerformSearchAsync(self.Puuid);
                }
                catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
                catch (Exception ex) { RuntimeDiagnostics.WriteException(ex); }
            };
            _searchActions.Controls.Add(myHistory);

            foreach (int size in new[] { 10, 20, 50 }) _pageSizeSelect.Items.Add(size);
            _pageSizeSelect.SelectedIndex = 1;
            _pageSize = 20;
            _pageSizeSelect.SelectedIndexChanged += PageSizeChanged;
            _favoriteActions.Controls.Add(_favoriteSelect);
            _favoriteActions.Controls.Add(btnLoadFavorite);
            _favoriteActions.Controls.Add(btnFavorite);
            _favoriteActions.Controls.Add(btnExport);
            _searchSurface.Dock = DockStyle.Fill;
            _searchSurface.Margin = new Padding(0, 0, 0, 8);
            _searchSurface.Controls.Add(_searchActions);
            _searchSurface.Controls.Add(_favoriteActions);

            panelPlayer.Dock = DockStyle.Fill;
            panelPlayer.Visible = false;
            _profileSurface.Dock = DockStyle.Fill;
            _profileSurface.Margin = new Padding(0, 0, 0, 8);
            _profileSurface.Controls.Add(panelPlayer);
            _profileSurface.Controls.Add(_playerPlaceholder);
            lblPlayerName.AutoEllipsis = lblPlayerTag.AutoEllipsis = true;
            lblSoloStats.TextMultiLine = lblFlexStats.TextMultiLine = true;

            var viewBar = new AntdUI.Panel { Dock = DockStyle.Fill, Radius = 8, BorderWidth = 1, Margin = new Padding(0, 0, 0, 8) };
            _viewBar = viewBar;
            viewBar.Controls.Add(_recordsLabel);
            var pageSizeArea = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 145, WrapContents = false };
            _pageSizeArea = pageSizeArea;
            pageSizeArea.Controls.Add(new AntdUI.Label { Text = "每页", Width = 42, Height = 34 });
            pageSizeArea.Controls.Add(_pageSizeSelect);
            viewBar.Controls.Add(pageSizeArea);
            var backToTop = new AntdUI.Button { Text = "回到顶部", Dock = DockStyle.Right, Width = 96 };
            _backToTopButton = backToTop;
            backToTop.Click += (_, _) => stackMatches.SetViewportOffset(0);
            viewBar.Controls.Add(backToTop);
            _spectateButton.Click += async (_, _) => await TrySpectatePlayerAsync();
            _playerIdentityTip.SetToolTip(_spectateButton, "尝试观战当前查询的玩家（无需好友）；仅支持当前大区，目标须有可观战对局。");
            viewBar.Controls.Add(_spectateButton);

            panelContent.Dock = DockStyle.Fill;
            panelContent.Margin = Padding.Empty;
            lblStatus.Dock = DockStyle.Fill;
            root.Controls.Add(_searchSurface, 0, 0);
            root.Controls.Add(_profileSurface, 0, 1);
            root.Controls.Add(viewBar, 0, 2);
            root.Controls.Add(panelContent, 0, 3);
            root.Controls.Add(lblStatus, 0, 4);
            Controls.Add(root);

            var historyHeader = new AntdUI.Panel { Dock = DockStyle.Top, Height = 46, Radius = 0, Padding = new Padding(10, 3, 10, 0) };
            _historyHeader = historyHeader;
            _historyTitle.Dock = DockStyle.Top;
            _historyTitle.Height = 23;
            _historyTitle.Text = "最近对局";
            _historyTitle.Font = new Font(UiMetrics.FontFamily, 10F, FontStyle.Bold);
            _historyHint.Dock = DockStyle.Fill;
            _historyHint.Text = "滚轮浏览记录 · 点击详情查看完整对局";
            historyHeader.Controls.Add(_historyHint);
            historyHeader.Controls.Add(_historyTitle);
            var modeArea = new Panel { Dock = DockStyle.Right, Width = 190, Padding = new Padding(4, 2, 0, 0) };
            foreach (string mode in new[] { "全部", "峡谷单双排", "峡谷灵活组排", "峡谷匹配", "峡谷匹配（盲选）",
                "峡谷快速游戏", "深渊大乱斗", "海克斯大乱斗", "斗魂竞技场", "无限火力", "克隆大作战",
                "终极魔典", "极限闪击", "人机对战", "自定义对局", "其他模式" })
                _modeSelect.Items.Add(new FilterChoice(mode));
            _modeSelect.Name = "matchModeFilter";
            _modeSelect.SelectedIndex = 0;
            _modeSelect.SelectedIndexChanged += async (_, _) =>
            {
                if (!_suppressModeEvents) await ApplyModeFilterAsync(FilterValue(_modeSelect));
            };
            modeArea.Controls.Add(_modeSelect);
            historyHeader.Controls.Add(modeArea);
            // 先为右侧筛选器分配空间，再让标题与提示填充余下区域。
            modeArea.SendToBack();
            panelHistory.Controls.Add(historyHeader);
            historyHeader.SendToBack();
            pagination.BringToFront();
            stackMatches.Controls.Add(new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Text = "输入 Riot ID（名称#TAG）或 PUUID 查询战绩",
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = UiTheme.Palette.TextSecondary
            });
            InitializeListWorkspace();
            ApplyTheme(UiTheme.Palette);
        }

        /// <summary>将语义主题颜色应用到当前控件或窗口。</summary>
        public void ApplyTheme(ThemePalette palette)
        {
            BackColor = palette.Surface;
            _searchSurface.BackColor = palette.SurfaceRaised;
            _searchSurface.BorderColor = _profileSurface.BorderColor = palette.Border;
            _profileSurface.BackColor = palette.SurfaceRaised;
            _playerPlaceholder.ForeColor = palette.TextSecondary;
            // 工具栏由 AntdUI.Panel 绘制圆角背景，标题和两组筛选控件应透出同一层底色。
            _recordsLabel.BackColor = _listFilters.BackColor = Color.Transparent;
            if (_pageSizeArea != null)
            {
                _pageSizeArea.BackColor = Color.Transparent;
                _pageSizeArea.Controls[0].BackColor = Color.Transparent;
            }
            panelPlayer.BackColor = palette.SurfaceRaised;
            panelContent.BackColor = palette.Surface;
            panelHistory.BackColor = palette.Surface;
            stackMatches.BackColor = palette.Surface;
            _historyTitle.ForeColor = palette.TextPrimary;
            _historyHint.ForeColor = palette.TextSecondary;
            lblStatus.ForeColor = palette.TextSecondary;
            _recentSummary.ForeColor = palette.TextPrimary;
            _sourceLabel.ForeColor = palette.TextSecondary;
            _matchWorkspace.BackColor = palette.Border;
            _columnHeader?.ApplyTheme(palette);
            _detailPane?.ApplyTheme(palette);
            ApplyListWorkspaceTheme(this, palette);
        }

        /// <summary>更新战绩区域的标题和分页信息。</summary>
        private void UpdateHistoryHeader(int totalGames = 0)
        {
            _historyTitle.Text = !_historyTotalKnown && _selectedMode == "全部" ? $"最近对局 · {_matchHistory?.Games?.Source ?? "接口"}（总数未知）" : _selectedMode == "全部"
                ? totalGames > 0 ? $"最近对局 · {totalGames} 场" : "最近对局"
                : $"{_selectedMode} · {totalGames} 场";
            if (!HasListFilters && _matchHistory?.Games?.MissingSummaryCount > 0 && _historyTotalKnown)
                _historyTitle.Text = $"最近对局 · {totalGames} 条历史索引（含不可读记录）";
            _historyHint.Text = totalGames > 0
                ? "点击一行加载本局详情 · 列表位置保持不变"
                : "输入 Riot ID（名称#TAG）或 PUUID 查询；详情仅在选中时加载。";
            if (_selectedMode != "全部") _historyHint.Text = "按客户端可读取的最近记录筛选（最多 5000 场）";
            if (_queryPlatform.Length > 0) _historyHint.Text = $"查询大区：{_queryPlatform} · 跨区请用 PUUID · 支持查看对局记录；跨区排位与回放不可用。";
        }

        /// <summary>
        /// 玩家名称与 Riot ID 均可直接点击复制，方便转发或再次检索。
        /// </summary>
        private void ConfigureCopyablePlayerIdentity()
        {
            lblPlayerName.Cursor = Cursors.Hand;
            lblPlayerTag.Cursor = Cursors.Hand;
            lblPlayerName.Click += (_, _) => CopyPlayerIdentity(_currentPlayer?.GameName, "名称");
            lblPlayerTag.Click += (_, _) => CopyPlayerIdentity(lblPlayerTag.Text, "ID");
            _playerIdentityTip.SetToolTip(lblPlayerName, "点击复制名称");
            _playerIdentityTip.SetToolTip(lblPlayerTag, "点击复制 ID");
        }

        /// <summary>复制当前玩家的 Riot ID，供搜索或分享使用。</summary>
        private void CopyPlayerIdentity(string? value, string label)
        {
            if (string.IsNullOrWhiteSpace(value)) return;

            try
            {
                Clipboard.SetText(value);
                lblStatus.Text = $"已复制{label}：{value}";
                if (ParentForm != null)
                {
                    LOL_GameAssistant.Helper.UiMessage.success(ParentForm, $"已复制{label}");
                }
            }
            catch
            {
                lblStatus.Text = $"复制{label}失败";
                if (ParentForm != null)
                {
                    LOL_GameAssistant.Helper.UiMessage.error(ParentForm, $"复制{label}失败，请重试");
                }
            }
        }

        /// <summary>在控件加载后完成依赖尺寸或句柄的初始化。</summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            RefreshFavoriteList(null);
            UpdateResponsiveLayout();
            _ = InitializeDefaultSearchAsync();
        }

        /// <summary>按可用宽度调整界面布局，避免内容超出容器。</summary>
        private void UpdateResponsiveLayout()
        {
            if (IsDisposed || _updatingResponsiveLayout || _rootLayout == null || _detailPane == null) return;
            _updatingResponsiveLayout = true;
            try
            {
                int S(int n) => WindowLayout.Px(this, n);
                AutoScrollMinSize = new Size(0, S(460));
                bool shortPage = ClientSize.Height < S(600);
                int height = S(shortPage ? 34 : UiMetrics.ControlHeight);
                _rootLayout.Padding = shortPage ? new Padding(S(8), S(4), S(8), S(4))
                    : new Padding(S(UiMetrics.SpaceLarge), S(UiMetrics.SpaceMedium), S(UiMetrics.SpaceLarge), S(10));
                _rootLayout.RowStyles[4].Height = S(shortPage ? 27 : 33);
                _searchSurface.Margin = _profileSurface.Margin = _viewBar!.Margin = new Padding(0, 0, 0, S(shortPage ? 4 : 8));
                _searchSurface.Padding = _profileSurface.Padding = new Padding(S(shortPage ? 4 : 8));
                _pageSizeSelect.Size = new Size(S(90), height);
                _pageSizeArea!.Controls[0].Size = new Size(S(UiLanguage.IsEnglish ? 58 : 48), S(34));
                foreach (Control control in _listFilters.Controls) control.Height = height;
                LayoutSearchPanel(height);
                LayoutPlayerPanel();
                LayoutListFilters();
            }
            finally { _updatingResponsiveLayout = false; }
            ResizeMatchRows();
        }

        /// <summary>
        /// 搜索工具栏在窄窗口中自动换行并增加高度，避免固定 56px 时裁剪控件。
        /// </summary>
        private void LayoutSearchPanel(int height)
        {
            int width = _searchSurface.DisplayRectangle.Width;
            if (width <= 0) return;
            int S(int n) => WindowLayout.Px(this, n);
            static int OuterWidth(Control control) => control.Width + control.Margin.Horizontal;
            _searchSurface.SuspendLayout();
            _searchActions.SuspendLayout();
            _favoriteActions.SuspendLayout();
            try
            {
                btnLoadFavorite.AutoSize = false;
                btnLoadFavorite.Width = S(48);
                btnFavorite.Width = S(UiLanguage.IsEnglish ? 100 : 74);
                btnExport.Width = S(UiLanguage.IsEnglish ? 110 : 82);
                _myHistoryButton!.Width = S(100);
                int rowHeight = height + S(6);
                foreach (Control control in _searchActions.Controls) control.Height = height;
                foreach (Control control in _favoriteActions.Controls) control.Height = height;

                int buttons = OuterWidth(btnLoadFavorite) + OuterWidth(btnFavorite) + OuterWidth(btnExport);
                _favoriteSelect.Width = Math.Clamp(width - buttons - _favoriteSelect.Margin.Horizontal, 1, S(170));
                int favorites = buttons + OuterWidth(_favoriteSelect);
                bool wide = width >= favorites + S(770);
                _favoriteActions.WrapContents = false;
                _favoriteActions.Dock = wide ? DockStyle.Right : DockStyle.Bottom;
                if (wide) _favoriteActions.Width = favorites;
                else _favoriteActions.Height = rowHeight;

                int searchWidth = width - (wide ? favorites : 0);
                int free = searchWidth - OuterWidth(btnSearch) - OuterWidth(_myHistoryButton)
                    - _regionSelect.Margin.Horizontal - inpSearch.Margin.Horizontal;
                bool wrap = free < S(230);
                _regionSelect.Width = wrap ? S(170) : Math.Min(S(170), free - S(120));
                inpSearch.Width = Math.Max(1, wrap ? searchWidth - inpSearch.Margin.Horizontal : Math.Min(S(620), free - _regionSelect.Width));
                _searchActions.WrapContents = wrap;
                _searchActions.Dock = wide ? DockStyle.Fill : DockStyle.Top;
                int searchHeight = rowHeight * (wrap ? 2 : 1);
                if (!wide) _searchActions.Height = searchHeight;
                _rootLayout!.RowStyles[0].Height = searchHeight + (wide ? 0 : rowHeight)
                    + _searchSurface.ClientSize.Height - _searchSurface.DisplayRectangle.Height + _searchSurface.Margin.Vertical;
            }
            finally
            {
                _searchSurface.ResumeLayout(true);
                _searchActions.ResumeLayout(true);
                _favoriteActions.ResumeLayout(true);
            }
        }

        /// <summary>
        /// 玩家概览优先保留资料区域，剩余空间再分配给排位面板，防止窄窗口中两个区域重叠。
        /// </summary>
        private void LayoutPlayerPanel()
        {
            if (panelPlayer.ClientSize.Width <= 0) return;
            int Scale(int value) => value * DeviceDpi / 96;
            void Bounds(Control control, int x, int y, int width, int height) => control.SetBounds(x, Scale(y), width, Scale(height));
            if (_currentPlayer == null)
            {
                if (_rootLayout != null) _rootLayout.RowStyles[1].Height = Scale(72);
                return;
            }
            panelRanked.Dock = DockStyle.None;
            panelPlayerInfo.Dock = DockStyle.None;
            avatarPlayer.Dock = DockStyle.None;
            lblPlayerName.Dock = DockStyle.None;
            lblPlayerTag.Dock = DockStyle.None;
            lblPlayerLevel.Dock = DockStyle.None;
            lblSoloTitle.Dock = DockStyle.None;
            lblSoloStats.Dock = DockStyle.None;
            lblFlexTitle.Dock = DockStyle.None;
            lblFlexStats.Dock = DockStyle.None;
            int width = panelPlayer.ClientSize.Width;
            bool shortPage = ClientSize.Height < Scale(520);
            bool stacked = width < Scale(shortPage ? 560 : 700);
            if (_rootLayout != null) _rootLayout.RowStyles[1].Height = Scale(stacked ? 118 : 72)
                + _profileSurface.Margin.Vertical + _profileSurface.ClientSize.Height - _profileSurface.DisplayRectangle.Height;
            Bounds(avatarPlayer, Scale(6), 2, Scale(stacked ? 44 : 62), stacked ? 44 : 68);
            int identity = stacked ? Math.Max(1, width - Scale(70))
                : Math.Min(Scale(315), width < Scale(700) ? width / 4 : width / 3);
            Bounds(panelPlayerInfo, Scale(stacked ? 60 : 78), 0, identity, stacked ? 48 : 72);
            bool showRecent = width >= Scale(1180);
            _recentSummary.Visible = showRecent;
            int recent = showRecent ? Scale(245) : 0;
            if (stacked) Bounds(panelRanked, Scale(6), 52, Math.Max(1, width - Scale(12)), 66);
            else Bounds(panelRanked, Scale(90) + identity, 0, Math.Max(Scale(180), width - Scale(100) - identity - recent), 72);
            Bounds(_recentSummary, width - recent, 0, recent, 72);
            int identityWidth = panelPlayerInfo.ClientSize.Width;
            Bounds(lblPlayerName, 0, 0, identityWidth, 26);
            int tagWidth = stacked ? identityWidth / 2 : identityWidth;
            Bounds(lblPlayerTag, 0, 27, tagWidth, 20);
            Bounds(lblPlayerLevel, stacked ? tagWidth : 0, stacked ? 27 : 48, stacked ? identityWidth - tagWidth : identityWidth, 20);
            int rankedTextWidth = panelRanked.ClientSize.Width;
            int gap = Scale(12);
            int half = Math.Max(1, (rankedTextWidth - gap) / 2);
            Bounds(lblSoloTitle, 0, 0, half, 21); Bounds(lblSoloStats, 0, 22, half, 42);
            Bounds(lblFlexTitle, half + gap, 0, half, 21); Bounds(lblFlexStats, half + gap, 22, half, 42);
        }

        /// <summary>
        /// 查询结果为手工定位控件；容器宽度改变后必须重新设置每行宽度和滚动范围。
        /// </summary>
        private void ResizeMatchRows()
        {
            if (_resizingMatchRows || _updatingResponsiveLayout || IsDisposed || stackMatches.ClientSize.Width <= 0) return;
            var rows = stackMatches.Controls.Cast<Control>()
                .Where(row => row is MatchHistoryListRow)
                .OrderBy(row => row.Tag is int index ? index : int.MaxValue)
                .ToList();
            if (rows.Count == 0) return;
            if (_detailPane?.Parent == stackMatches && _selectedGame != null)
            {
                int selected = rows.FindIndex(row => row is MatchHistoryListRow item && item.Game.GameId == _selectedGame.GameId);
                if (selected >= 0) rows.Insert(selected + 1, _detailPane);
            }
            _resizingMatchRows = true;
            try
            {
                // AutoScroll updates native scrollbars only after ResumeLayout. Recheck the
                // client width then, otherwise an async first load can leave rows 17px too wide.
                for (int pass = 0; pass < 3; pass++)
                {
                    int clientWidth = stackMatches.ClientSize.Width;
                    MatchListScrolling.LayoutRows(stackMatches, rows, 4, 0);
                    if (stackMatches.HorizontalScroll.Visible) stackMatches.PerformLayout();
                    if (clientWidth == stackMatches.ClientSize.Width) break;
                }
                _columnHeader?.Invalidate();
                _queryViewport?.RefreshThumb();
                LoadVisibleMatchIcons();
            }
            finally { _resizingMatchRows = false; }
        }

        private void LoadVisibleMatchIcons()
        {
            int height = stackMatches.ClientSize.Height;
            if (!stackMatches.Visible || !stackMatches.IsHandleCreated || height <= 0) return;
            foreach (Control control in stackMatches.Controls)
            {
                if (control is MatchHistoryListRow row && row.Bottom > -height && row.Top < height * 2)
                    row.LoadIcons();
            }
        }

        /// <summary>
        /// 默认在搜索框填入当前登录玩家 puuid。
        /// </summary>
        private async Task InitializeDefaultSearchAsync()
        {
            string initial = inpSearch.Text;
            if (!string.IsNullOrWhiteSpace(initial) || _queryPlatform.Length != 0) return;
            try
            {
                PlayerProfile? self = await _playerProfileService.GetCurrentAsync(_searchScope.Token);
                if (!string.IsNullOrEmpty(self?.Puuid) && !IsDisposed && inpSearch.Text == initial && string.IsNullOrWhiteSpace(initial))
                {
                    inpSearch.Text = self.Puuid;
                }
            }
            catch
            {
                // 默认值获取失败不阻塞界面
            }
        }

        // ── 搜索 ──

        private void InpSearch_KeyPress(object? sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == (char)Keys.Enter)
            {
                e.Handled = true;
                _ = PerformSearchAsync();
            }
        }

        /// <summary>响应查询按钮，解析输入并启动玩家查询。</summary>
        private async void BtnSearch_Click(object? sender, EventArgs e)
        {
            await PerformSearchAsync();
        }

        /// <summary>
        /// 执行搜索；可从其他界面传入 puuid / 名称#TAG 直接跳转查询。
        /// </summary>
        public async Task PerformSearchAsync(string? input = null)
        {
            if (IsDisposed) return;
            input = (input ?? inpSearch.Text).Trim();
            if (string.IsNullOrEmpty(input))
            {
                LOL_GameAssistant.Helper.UiMessage.warn(ParentForm!, "请输入 puuid 或 名称#TAG");
                return;
            }
            inpSearch.Text = input;

            using var request = _searchScope.Begin();
            var token = request.Token;
            _exportScope.Cancel();
            CancelPageLoad();

            lblStatus.Text = "正在搜索...";
            btnSearch.Enabled = false;
            try
            {
                string? puuid = await ResolvePuuidAsync(input, token);
                if (!request.IsCurrent) return;
                if (string.IsNullOrEmpty(puuid))
                {
                    lblStatus.Text = "未找到该玩家";
                    LOL_GameAssistant.Helper.UiMessage.error(ParentForm!, "未找到该玩家");
                    return;
                }

                await LoadPlayerDataAsync(puuid, token);
            }
            catch (PlayerSelectionCanceledException)
            {
                if (request.IsCurrent) lblStatus.Text = "已取消玩家选择";
            }
            catch (Exception ex)
            {
                if (!request.IsCurrent) return;
                lblStatus.Text = $"查询失败：{ex.Message}";
                RuntimeDiagnostics.Report("战绩查询", "查询失败", ex.Message);
            }
            finally
            {
                if (request.IsCurrent) { btnSearch.Enabled = true; }
            }
        }

        private void RefreshRegionChoices()
        {
            var regions = _regionalQueries?.Regions ?? [new PlayerQueryRegion("", "当前大区（自动）")];
            _regionSelect.SelectedIndex = -1;
            _regionSelect.Items.Clear();
            int selected = 0;
            for (int index = 0; index < regions.Count; index++)
            {
                var region = regions[index];
                if (region.Platform == _queryPlatform) selected = index;
                _regionSelect.Items.Add(region with { Name = UiLanguage.T(region.Name) });
            }
            _regionSelect.SelectedIndex = selected;
            _regionSelect.Text = _regionSelect.SelectedValue?.ToString() ?? "";
        }

        internal void SelectQueryRegion(string platform)
        {
            if (_regionalQueries == null) return;
            platform = platform.ToUpperInvariant();
            if (_queryPlatform == platform) return;
            var services = _regionalQueries.Create(platform);
            _searchScope.Cancel(); _exportScope.Cancel(); CancelPageLoad();
            _queryPlatform = platform;
            _recentSummary.Text = "";
            _playerProfileService = services.Profiles; _matchHistoryService = services.History;
            _rankedStatsService = services.Ranked;
            _currentPlayer = null; _matchHistory = null; _filterHistory = null;
            UpdateSpectateButton();
            _currentPage = 1; _totalGameCount = 0; _historyTotalKnown = true;
            solo = flex = null; ClearMatchControls(); pagination.Visible = false;
            avatarPlayer.Image = null; _ownedPlayerImage?.Dispose(); _ownedPlayerImage = null;
            lblPlayerName.Visible = lblPlayerTag.Visible = lblPlayerLevel.Visible = avatarPlayer.Visible = false;
            lblSoloTitle.Visible = lblSoloStats.Visible = lblFlexTitle.Visible = lblFlexStats.Visible = false;
            _playerPlaceholder.Visible = true;
            btnSearch.Enabled = true;
            _regionSelect.SelectedIndex = _regionalQueries.Regions.ToList().FindIndex(r => r.Platform == platform);
            inpSearch.PlaceholderText = platform.Length == 0 ? "名称#TAG 或 PUUID" : "跨区查询请输入目标玩家 PUUID";
            UpdateHistoryHeader();
            lblStatus.Text = platform.Length == 0 ? "已切回当前大区" : $"已选择 {platform} · 跨区请使用 PUUID，排位不可用";
        }

        /// <summary>
        /// 从其他界面（首页战绩卡、对局详情等）跳转到战绩查询并搜索指定玩家。
        /// </summary>
        public static async Task QueryPlayerAsync(string? puuid, string? platform = null)
        {
            if (string.IsNullOrEmpty(puuid)) return;
            var main = Program.GameMain;
            if (main == null) return;

            main.ShowBattleQueryPage();
            string target = platform?.ToUpperInvariant() ?? "";
            main.battleQueryForm.SelectQueryRegion(AppCompositionRoot.RegionalPlayerQueries.Regions.Any(r => r.Platform == target) ? target : "");
            await main.battleQueryForm.PerformSearchAsync(puuid);
        }

        /// <summary>
        /// 名称检索返回所有已发现的候选，由用户确认；完整 Riot ID 的实时精确结果可直接读取。
        /// </summary>
        private async Task<string?> ResolvePuuidAsync(string input, CancellationToken token)
        {
            if (!input.Contains('#') && input.Length >= 30) return input;
            var knownGames = (_filterHistory ?? []).Concat(_matchHistory?.Games?.Games ?? []).DistinctBy(g => g.GameId).ToArray();
            var result = await new PlayerNameSearchService(_playerProfileService, _matchHistoryService)
                .SearchAsync(input, _queryPlatform, _favorites.ToArray(), knownGames, token);
            token.ThrowIfCancellationRequested();
            if (result.Candidates.Count == 0) throw new InvalidOperationException("未找到匹配候选。" + result.ScopeMessage);
            if (result.IsComplete && result.Candidates.Count == 1) return result.Candidates[0].Puuid;
            lblStatus.Text = $"找到 {result.Candidates.Count} 个候选，请选择玩家（非全区名单）";
            var selected = await _pickCandidate(result, token);
            token.ThrowIfCancellationRequested();
            if (selected == null) throw new PlayerSelectionCanceledException();
            if (!result.Candidates.Contains(selected)) throw new InvalidOperationException("所选玩家已失效，请重新查询。");
            return selected.Puuid;
        }

        private Task<PlayerSearchCandidate?> PickCandidateAsync(PlayerNameSearchResult result, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var picker = new PlayerCandidatePickerForm(result);
            using var canceled = token.Register(() =>
            {
                if (!picker.IsDisposed && picker.IsHandleCreated)
                {
                    try
                    {
                        picker.BeginInvoke(new Action(() =>
                    {
                        if (!picker.IsDisposed) { picker.DialogResult = DialogResult.Cancel; picker.Close(); }
                    }));
                    }
                    catch (InvalidOperationException) { }
                }
            });
            picker.Shown += (_, _) => { if (token.IsCancellationRequested) picker.Close(); };
            if (FindForm() is { } owner)
            {
                var area = Screen.FromControl(owner).WorkingArea;
                picker.Size = new Size(Math.Min(picker.Width, area.Width - 32), Math.Min(picker.Height, area.Height - 32));
                picker.ShowDialog(owner);
            }
            else picker.ShowDialog();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(picker.SelectedCandidate);
        }

        // ── 加载玩家数据 ──

        private async Task LoadPlayerDataAsync(string puuid, CancellationToken token)
        {
            lblStatus.Text = "正在加载玩家数据...";

            var player = await _playerProfileService.GetByPuuidAsync(puuid, token);
            if (IsDisposed || token.IsCancellationRequested) return;
            _currentPlayer = player;
            UpdateSpectateButton();
            if (_currentPlayer == null) { lblStatus.Text = "获取玩家信息失败，请确认客户端已启动并登录。"; return; }

            CancelPageLoad();
            ClearMatchControls();
            pagination.Visible = false;
            _filterHistory = null;
            _matchHistory = null;
            _totalGameCount = 0;
            UpdateHistoryHeader();

            solo = null;
            flex = null;
            lblSoloTitle.Visible = lblSoloStats.Visible = lblFlexTitle.Visible = lblFlexStats.Visible = false;
            var rankedTask = LoadRankedDataAsync(puuid, token);
            var matchTask = LoadMatchHistoryAsync(puuid);

            avatarPlayer.Visible = true;
            try
            {
                byte[]? iconBytes = await _profileIconService.GetProfileIconAsync(player!.ProfileIconId, token);
                if (IsDisposed || token.IsCancellationRequested) { await Task.WhenAll(rankedTask, matchTask); return; }
                Image? profileImage = CopyToImage(iconBytes);
                if (profileImage != null)
                {
                    avatarPlayer.Image = profileImage;
                    _ownedPlayerImage?.Dispose();
                    _ownedPlayerImage = profileImage;
                }
            }
            catch { }

            if (IsDisposed || token.IsCancellationRequested) { await Task.WhenAll(rankedTask, matchTask); return; }
            lblPlayerName.Text = _currentPlayer.GameName;
            lblPlayerName.Visible = true;
            lblPlayerTag.Text = $"#{_currentPlayer.TagLine}";
            lblPlayerTag.Visible = true;
            lblPlayerLevel.Text = _currentPlayer.SummonerLevel > 0 ? $"等级: {_currentPlayer.SummonerLevel}" : "等级未提供";
            _playerIdentityTip.SetToolTip(lblPlayerLevel, _currentPlayer.SourceText);
            lblPlayerLevel.Visible = true;
            panelPlayer.Visible = true;
            _playerPlaceholder.Visible = false;
            UpdateResponsiveLayout();

            await Task.WhenAll(rankedTask, matchTask);

            if (!IsDisposed && !token.IsCancellationRequested) RefreshFavoriteState();
        }

        /// <summary>头像字节由应用服务提供，窗体只负责解码为 WinForms 图片。</summary>
        private static Image? CopyToImage(byte[]? bytes)
        {
            try
            {
                if (bytes == null || bytes.Length == 0) return null;
                using var ms = new MemoryStream(bytes);
                using var temp = Image.FromStream(ms);
                return new Bitmap(temp);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>异步读取玩家排位数据并更新显示。</summary>
        private async Task LoadRankedDataAsync(string puuid, CancellationToken token)
        {
            try
            {
                var rankedData = await _rankedStatsService.GetAsync(puuid, cancellationToken: token);
                if (rankedData == null || IsDisposed || token.IsCancellationRequested) return;
                _playerIdentityTip.SetToolTip(lblSoloStats, rankedData.SourceText); _playerIdentityTip.SetToolTip(lblFlexStats, rankedData.SourceText);
                solo = rankedData.GetQueue(RankedQueues.Solo5x5);
                flex = rankedData.GetQueue(RankedQueues.Flex5x5);

                if (solo != null)
                {
                    lblSoloTitle.Visible = true;
                    lblSoloTitle.Text = "单双排";
                    lblSoloStats.Text = FormatRanked(RankedRecordResolver.Resolve(solo, _matchHistory, puuid)!);
                    lblSoloStats.Visible = true;
                }
                if (flex != null)
                {
                    lblFlexTitle.Visible = true;
                    lblFlexTitle.Text = "灵活组排";
                    lblFlexStats.Text = FormatRanked(RankedRecordResolver.Resolve(flex, _matchHistory, puuid)!);
                    lblFlexStats.Visible = true;
                }
            }
            catch (NotSupportedException)
            {
                if (IsDisposed || token.IsCancellationRequested) return;
                lblSoloTitle.Visible = lblSoloStats.Visible = lblFlexTitle.Visible = lblFlexStats.Visible = true;
                lblSoloTitle.Text = "单双排"; lblFlexTitle.Text = "灵活组排";
                lblSoloStats.Text = lblFlexStats.Text = "跨区排位不可用";
            }
            catch { }
        }

        /// <summary>将排位信息转换为界面使用的文本。</summary>
        private static string FormatRanked(RankedQueue entry)
        {
            string extra = "";
            if (entry.IsProvisional)
                extra += $" · 定位赛 {entry.ProvisionalGamesRemaining}/{entry.ProvisionalGameThreshold}";
            if (!string.IsNullOrEmpty(entry.MiniSeriesProgress))
                extra += $" · 晋级赛 {entry.MiniSeriesProgress}";
            if (!string.IsNullOrEmpty(entry.HighestTier) && entry.HighestTier != "NONE")
                extra += $" · 最高 {TierToChinese(entry.HighestTier)}{entry.HighestDivision}";

            if (!string.IsNullOrEmpty(entry.Tier) && entry.Tier != "NONE")
            {
                string record = entry.HasWinLossRecord
                    ? $"{entry.WinRate}% ({entry.Wins}W/{entry.Losses}L)" + (entry.RecordScope.Length > 0 ? $" · {entry.RecordScope}" : "")
                    : "赛季胜负未提供";
                return $"{TierToChinese(entry.Tier)} {entry.Division} · {entry.LeaguePoints}LP · {record}{extra}";
            }
            if (entry.IsProvisional)
                return $"定位赛 ({entry.ProvisionalGamesRemaining}/{entry.ProvisionalGameThreshold})";
            return "暂无排位数据";
        }

        /// <summary>读取当前玩家的战绩列表并准备分页展示。</summary>
        private async Task LoadMatchHistoryAsync(string puuid)
        {
            _currentPage = 1;
            await RenderMatchPageAsync();
        }

        internal async Task ApplyModeFilterAsync(string mode)
        {
            if (_selectedMode == mode) return;
            _selectedMode = mode;
            _suppressModeEvents = true;
            try { _modeSelect.SelectedValue = new FilterChoice(mode); }
            finally { _suppressModeEvents = false; }
            _currentPage = 1;
            _totalGameCount = 0;
            UpdateHistoryHeader();
            if (_currentPlayer == null) return;
            await RenderMatchPageAsync();
        }

        private async Task<List<MatchHistoryGame>?> GetFilteredHistoryAsync(string puuid, string mode, CancellationToken token)
        {
            if (_filterHistory == null)
            {
                var history = await _matchHistoryService.GetAllAsync(puuid, FilterLoadLimit, token);
                token.ThrowIfCancellationRequested();
                if (_currentPlayer?.Puuid != puuid || IsDisposed) return null;
                if (history?.Games?.Games == null) return null;
                _filterHistoryTruncated = history.Games.IsTruncated;
                _filterHistorySource = history.Games.Source;
                _filterMissingSummaryCount = history.Games.MissingSummaryCount;
                _filterHistory = history.Games.Games.DistinctBy(game => game.GameId)
                    .OrderByDescending(game => game.GameCreation).ToList();
                _suppressModeEvents = true;
                try
                {
                    foreach (string availableMode in _filterHistory.Select(game => game.GetModeText()).Distinct())
                        if (!_modeSelect.Items.Contains(new FilterChoice(availableMode))) _modeSelect.Items.Add(new FilterChoice(availableMode));
                }
                finally { _suppressModeEvents = false; }
            }
            return _filterHistory.Where(game => MatchesListFilters(game, puuid)).ToList();
        }

        /// <summary>构建当前战绩页的卡片和占位状态。</summary>
        private async Task RenderMatchPageAsync(MatchHistoryResponse? preloadedPage = null)
        {
            if (_currentPlayer == null) return;
            CancelPageLoad();
            var pageLoad = CancellationTokenSource.CreateLinkedTokenSource(_searchScope.Token);
            _pageLoadCts = pageLoad;
            CancellationToken token = pageLoad.Token;
            string puuid = _currentPlayer.Puuid;
            int requestedPage = _currentPage;
            int requestedPageSize = _pageSize;
            string requestedMode = _selectedMode;
            try
            {
                int start = (requestedPage - 1) * requestedPageSize;
                ClearMatchControls();
                _recentSummary.Text = "正在读取摘要…";
                _sourceLabel.Text = "正在读取摘要…";
                // 加载中先显示微光占位，避免空白闪烁
                var shimmer = new ShimmerPanel
                {
                    Dock = DockStyle.Fill,
                    BackColor = UiTheme.Palette.SurfaceRaised
                };
                stackMatches.Controls.Add(shimmer);

                MatchHistoryResponse? page;
                if (!HasListFilters)
                    page = preloadedPage ?? await _matchHistoryService.GetPageAsync(
                        puuid, start, start + requestedPageSize - 1, token);
                else
                {
                    lblStatus.Text = "正在按模式筛选战绩…";
                    var filtered = await GetFilteredHistoryAsync(puuid, requestedMode, token);
                    page = filtered == null ? null : new MatchHistoryResponse
                    {
                        Games = new MatchHistoryGames
                        {
                            GameCount = filtered.Count,
                            GameIndexBegin = start,
                            Source = _filterHistorySource,
                            IsTruncated = _filterHistoryTruncated,
                            MissingSummaryCount = _filterMissingSummaryCount,
                            GameIndexEnd = start + requestedPageSize - 1,
                            Games = filtered.Skip(start).Take(requestedPageSize).ToList()
                        }
                    };
                }
                if (!IsCurrentPage(puuid, requestedPage, requestedPageSize, token)) return;
                _matchHistory = page;
                if (solo != null) lblSoloStats.Text = FormatRanked(RankedRecordResolver.Resolve(solo, page, puuid)!);
                if (flex != null) lblFlexStats.Text = FormatRanked(RankedRecordResolver.Resolve(flex, page, puuid)!);
                if (page == null)
                {
                    ClearMatchControls();
                    _recentSummary.Text = "摘要暂不可用"; _sourceLabel.Text = "读取失败 · 点击刷新";
                    lblStatus.Text = "战绩页读取失败，请稍后重试";
                    return;
                }
                var pageGames = page.Games?.Games?.OrderByDescending(g => g.GameCreation)
                    .Take(requestedPageSize).ToList();
                _historyTotalKnown = page.Games?.IsTotalKnown ?? true;
                _totalGameCount = Math.Max(page.Games?.GameCount ?? 0, pageGames?.Count ?? 0);
                _suppressPaginationEvents = true;
                try
                {
                    pagination.Total = _totalGameCount;
                    pagination.PageSize = requestedPageSize;
                    pagination.Current = requestedPage;
                    pagination.Visible = _totalGameCount > 0;
                }
                finally { _suppressPaginationEvents = false; }
                UpdateHistoryHeader(_totalGameCount);
                if (pageGames == null || pageGames.Count == 0)
                {
                    ClearMatchControls();
                    _recentSummary.Text = "暂无可读对局"; _sourceLabel.Text = "暂无可读记录";
                    lblStatus.Text = requestedMode == "全部" ? "该页暂无比赛记录" : $"{requestedMode}暂无比赛记录";
                    if (page.Games?.MissingSummaryCount > 0) lblStatus.Text = page.Games.DataWarning + " · 可切换其他页查看";
                    return;
                }
                stackMatches.SuspendLayout();
                try
                {
                    ClearMatchControls();
                    for (int index = 0; index < pageGames.Count; index++)
                    {
                        var preview = new MatchHistoryListRow(pageGames[index], puuid, _listAssets, _listChampions)
                        {
                            Tag = index,
                            Width = Math.Max(1, stackMatches.ClientSize.Width - MatchListHorizontalInset)
                        };
                        stackMatches.Controls.Add(preview);
                        preview.Height = WindowLayout.Px(this, 50);
                        preview.Activated += game => _ = SelectMatchAsync(game);
                    }
                }
                finally { stackMatches.ResumeLayout(false); }
                ResizeMatchRows();
                UpdateSummaryWidgets(pageGames, puuid);
                RefreshDetailPrefetch();
                lblStatus.Text = (_historyTotalKnown ? $"本页 {pageGames.Count} 场 · 第 {requestedPage} 页" : $"{page.Games?.Source ?? "接口"} · 第 {requestedPage} 页 · 总场数未知") + " · 点击一行查看详情";
                if (HasListFilters) lblStatus.Text += $" · 筛选范围：最近 {_filterHistory?.Count ?? 0} 场" + (_filterHistoryTruncated ? "（非全部历史）" : "");
                if (page.Games?.MissingSummaryCount > 0) lblStatus.Text += " · " + page.Games.DataWarning;
                UpdateHistoryHeader(_totalGameCount);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!IsCurrentPage(puuid, requestedPage, requestedPageSize, token)) return;
                ClearMatchControls();
                _recentSummary.Text = "摘要暂不可用"; _sourceLabel.Text = "读取失败 · 点击刷新";
                lblStatus.Text = $"战绩页读取失败：{ex.Message}";
                RuntimeDiagnostics.Report("战绩查询", "战绩页读取失败", ex.Message);
            }
            finally
            {
                if (ReferenceEquals(_pageLoadCts, pageLoad)) _pageLoadCts = null;
                pageLoad.Dispose();
            }
        }

        /// <summary>检查异步结果是否仍属于当前战绩页。</summary>
        private bool IsCurrentPage(string puuid, int page, int pageSize, CancellationToken token) =>
            !IsDisposed && !token.IsCancellationRequested &&
            _currentPlayer?.Puuid == puuid && _currentPage == page && _pageSize == pageSize;

        /// <summary>取消旧战绩页的后台加载，避免结果回写新页面。</summary>
        private void CancelPageLoad()
        {
            _recentDetails.Cancel();
            CloseSelectedDetail();
            _pageLoadCts?.Cancel();
            _pageLoadCts = null;
        }

        /// <summary>清空战绩卡片并释放已创建的控件资源。</summary>
        private void ClearMatchControls()
        {
            if (_detailPane?.Parent == stackMatches) CloseSelectedDetail();
            foreach (Control control in stackMatches.Controls.Cast<Control>().ToArray())
            {
                stackMatches.Controls.Remove(control);
                control.Dispose();
            }
            stackMatches.AutoScrollMinSize = Size.Empty;
            stackMatches.SetViewportOffset(0);
            _queryViewport?.RefreshThumb();
        }

        /// <summary>响应页码变化，加载对应的战绩页。</summary>
        private void Pagination_ValueChanged(object? sender, AntdUI.PagePageEventArgs e)
        {
            if (_suppressPaginationEvents) return;
            _currentPage = e.Current;
            _ = RenderMatchPageAsync();
        }

        /// <summary>
        /// 切换每页数量后重新加载当前页。
        /// </summary>
        private void PageSizeChanged(object? sender, AntdUI.IntEventArgs e)
        {
            if (_pageSizeSelect.SelectedValue is int size && size > 0)
            {
                _pageSize = size;
                if (_matchHistory != null)
                {
                    _currentPage = 1;
                    _suppressPaginationEvents = true;
                    try
                    {
                        pagination.PageSize = _pageSize;
                        pagination.Current = 1;
                    }
                    finally { _suppressPaginationEvents = false; }
                    _ = RenderMatchPageAsync();
                }
            }
        }

        // ── 收藏玩家（新增功能） ──

        private void BtnFavorite_Click(object? sender, EventArgs e)
        {
            if (_currentPlayer == null || string.IsNullOrEmpty(_currentPlayer.Puuid))
            {
                LOL_GameAssistant.Helper.UiMessage.warn(ParentForm!, "请先查询一名玩家再收藏");
                return;
            }

            var existing = _favorites.FirstOrDefault(f => f.Puuid == _currentPlayer.Puuid && (f.Platform ?? "") == _queryPlatform);
            var updated = new List<FavoritePlayer>(_favorites);
            if (existing != null)
            {
                updated.Remove(existing);
            }
            else
            {
                updated.Add(new FavoritePlayer
                {
                    Puuid = _currentPlayer.Puuid,
                    Platform = _queryPlatform,
                    GameName = _currentPlayer.GameName,
                    TagLine = _currentPlayer.TagLine,
                    SummonerLevel = _currentPlayer.SummonerLevel.ToString(),
                    AddedAt = DateTime.Now
                });
            }

            try { _favoritePlayerStore.Save(updated); }
            catch (Exception ex)
            {
                LOL_GameAssistant.Helper.UiMessage.error(ParentForm!, $"收藏保存失败：{ex.Message}");
                return;
            }
            _favorites = updated;
            LOL_GameAssistant.Helper.UiMessage.success(ParentForm!, existing != null
                ? $"已取消收藏 {_currentPlayer.GameName}"
                : $"已收藏 {_currentPlayer.GameName}");
            RefreshFavoriteState();
        }

        /// <summary>响应收藏玩家选择，查询所选玩家。</summary>
        private async void BtnLoadFavorite_Click(object? sender, EventArgs e)
        {
            string input;
            if (_favoriteSelect.SelectedIndex >= 0 && _favoriteSelect.SelectedIndex < _favorites.Count)
            {
                input = _favorites[_favoriteSelect.SelectedIndex].Puuid;
                SelectQueryRegion(_favorites[_favoriteSelect.SelectedIndex].Platform ?? "");
            }
            else
            {
                input = inpSearch.Text.Trim();
            }

            if (string.IsNullOrWhiteSpace(input))
            {
                lblStatus.Text = "请从收藏列表选择玩家，或在左侧输入 Riot ID 后加载";
                LOL_GameAssistant.Helper.UiMessage.warn(ParentForm!, "请选择收藏玩家或输入 Riot ID");
                return;
            }

            inpSearch.Text = input;
            await PerformSearchAsync(input);
        }

        /// <summary>重新读取收藏列表并更新选择控件。</summary>
        private void RefreshFavoriteList(string? selectedPuuid)
        {
            _favoriteSelect.Items.Clear();
            int selectedIndex = -1;
            for (int i = 0; i < _favorites.Count; i++)
            {
                var fav = _favorites[i];
                _favoriteSelect.Items.Add($"{fav.GameName}#{fav.TagLine} ({fav.SummonerLevel})" + (string.IsNullOrWhiteSpace(fav.Platform) ? "" : $" · {fav.Platform}"));
                if (fav.Puuid == selectedPuuid && (fav.Platform ?? "") == _queryPlatform) selectedIndex = i;
            }
            _favoriteSelect.SelectedIndex = selectedIndex >= 0 ? selectedIndex : -1;
            btnLoadFavorite.Enabled = true;
        }

        /// <summary>同步当前玩家的收藏状态到界面。</summary>
        private void RefreshFavoriteState()
        {
            bool isFavorite = _currentPlayer != null && _favorites.Any(f => f.Puuid == _currentPlayer.Puuid && (f.Platform ?? "") == _queryPlatform);
            btnFavorite.Text = isFavorite ? "★ 已收藏" : "☆ 收藏";
            RefreshFavoriteList(_currentPlayer?.Puuid);
        }

        // ── 导出战绩 CSV（新增功能） ──

        private async void BtnExport_Click(object? sender, EventArgs e)
        {
            if (_currentPlayer == null || _matchHistory?.Games?.Games == null || _matchHistory.Games.Games.Count == 0)
            {
                LOL_GameAssistant.Helper.UiMessage.warn(ParentForm!, "没有可导出的战绩数据");
                return;
            }

            using var dialog = new SaveFileDialog
            {
                Filter = "CSV 文件 (*.csv)|*.csv",
                FileName = $"战绩_{_currentPlayer.GameName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                AddExtension = true,
                DefaultExt = "csv"
            };
            if (dialog.ShowDialog(ParentForm ?? FindForm()) != DialogResult.OK) return;

            using var export = _exportScope.Begin();
            btnExport.Enabled = false;
            try
            {
                lblStatus.Text = "正在导出战绩...";
                int exported = await ExportMatchHistoryAsync(dialog.FileName, export.Token);
                if (!export.IsCurrent) return;
                lblStatus.Text = $"已导出 {exported} 场战绩" + (_exportTruncated ? "（已达最近 5000 场上限，并非全部历史）" : "");
                LOL_GameAssistant.Helper.UiMessage.success(ParentForm!, "导出完成");
            }
            catch (Exception ex)
            {
                if (!export.IsCurrent) return;
                lblStatus.Text = "导出失败";
                LOL_GameAssistant.Helper.UiMessage.error(ParentForm!, $"导出失败: {ex.Message}");
            }
            finally
            {
                if (!IsDisposed) btnExport.Enabled = true;
            }
        }

        /// <summary>将战绩数据组织成导出文本并保存。</summary>
        private async Task<int> ExportMatchHistoryAsync(string path, CancellationToken token)
        {
            var player = _currentPlayer ?? throw new InvalidOperationException("没有可导出的玩家。");
            var sb = new StringBuilder();
            sb.AppendLine("大区,GameId,模式,日期,时长,英雄,结果,KDA,击杀,死亡,助攻,补刀,伤害,金币,视野,装备");
            MatchHistoryResponse? complete = await _matchHistoryService.GetAllAsync(player.Puuid, FilterLoadLimit, token);
            _exportTruncated = complete?.Games?.IsTruncated ?? false;
            var games = complete?.Games?.Games;
            if (games == null) throw new InvalidOperationException("无法读取完整战绩，未写入导出文件。");

            for (int offset = 0; offset < games.Count; offset += 50)
            {
                var batch = games.Skip(offset).Take(50).ToList();
                int concurrency = Program.GameMain?.HighPerformanceEnabled == true ? 6 : 2;
                using var semaphore = new SemaphoreSlim(concurrency, concurrency);
                var details = await Task.WhenAll(batch.Select(async head =>
                {
                    await semaphore.WaitAsync(token);
                    try { return await _matchHistoryService.GetDetailAsync(head.GameId, cancellationToken: token); }
                    finally { semaphore.Release(); }
                }));
                for (int i = 0; i < batch.Count; i++)
                {
                    var head = batch[i];
                    var detail = details[i];
                    if (detail == null || _currentPlayer == null)
                        throw new InvalidOperationException($"第 {offset + i + 1} 场详情不可用，未写入不完整的导出文件。");
                    var gamer = detail.GetParticipant(player.Puuid);
                    if (gamer?.stats == null)
                        throw new InvalidOperationException($"第 {offset + i + 1} 场缺少玩家统计，未写入不完整的导出文件。");

                    var s = gamer.stats;
                    int cs = s.totalMinionsKilled + s.neutralMinionsKilled;
                    string date = detail.gameCreationDate?.Length >= 10 ? detail.gameCreationDate.Substring(0, 10) : "";
                    string champ = GetChampionDisplayName(gamer.championId);
                    int[] items = { s.item0, s.item1, s.item2, s.item3, s.item4, s.item5, s.item6 };
                    string itemsText = string.Join("|", items.Where(id => id > 0));

                    var fields = new[]
                    {
                    EscapeCsv(head.PlatformId),
                    head.GameId.ToString(CultureInfo.InvariantCulture),
                    EscapeCsv(detail.GetModeText()),
                    EscapeCsv(date),
                    detail.GetDurationText(),
                    EscapeCsv(champ),
                    gamer.IsWin() ? "胜利" : "失败",
                    gamer.GetKdaText(),
                    s.kills.ToString(CultureInfo.InvariantCulture),
                    s.deaths.ToString(CultureInfo.InvariantCulture),
                    s.assists.ToString(CultureInfo.InvariantCulture),
                    cs.ToString(CultureInfo.InvariantCulture),
                    s.totalDamageDealtToChampions.ToString(CultureInfo.InvariantCulture),
                    s.goldEarned.ToString(CultureInfo.InvariantCulture),
                    s.visionScore.ToString(CultureInfo.InvariantCulture),
                    EscapeCsv(itemsText)
                };
                    sb.AppendLine(string.Join(",", fields));
                }
                token.ThrowIfCancellationRequested();
                if (IsDisposed) return 0;
                lblStatus.Text = $"正在导出战绩... ({Math.Min(offset + batch.Count, games.Count)}/{games.Count})";
            }

            // 带 BOM 的 UTF-8，方便 Excel 直接打开中文
            await _textExportService.SaveUtf8WithBomAsync(path, sb.ToString(), token);
            return games.Count;
        }

        /// <summary>英雄显示名由应用目录提供，未知 ID 保留稳定的兜底文本。</summary>
        private static string GetChampionDisplayName(int championId)
        {
            string name = AppCompositionRoot.ChampionCatalog.GetDisplayName(championId);
            return string.IsNullOrWhiteSpace(name) ? $"英雄{championId}" : name;
        }

        /// <summary>转义 CSV 字段中的分隔符、引号和换行。</summary>
        private static string EscapeCsv(string value)
        {
            // CSV 可能直接在 Excel 中打开；外部文本不能被解释成公式。
            if (!string.IsNullOrEmpty(value) && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
            if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>将排位段位标识转换为中文名称。</summary>
        private static string TierToChinese(string tier) => tier switch
        {
            "IRON" => "黑铁",
            "BRONZE" => "青铜",
            "SILVER" => "白银",
            "GOLD" => "黄金",
            "PLATINUM" => "铂金",
            "DIAMOND" => "钻石",
            "MASTER" => "超凡大师",
            "GRANDMASTER" => "宗师",
            "CHALLENGER" => "最强王者",
            _ => tier
        };
    }
}
