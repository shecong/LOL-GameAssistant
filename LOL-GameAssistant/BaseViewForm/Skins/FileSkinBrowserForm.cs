using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;
using System.Diagnostics;
using System.Text;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Out-of-game resource browser. It has no native hero catalog, hotkeys, or in-game overlay state.</summary>
public sealed partial class FileSkinBrowserForm : UserControl, IThemeAware
{
    private const int PageSize = 16;
    private static readonly Font HeroFont = new(UiMetrics.FontFamily, 8);
    private readonly ICslolSkinService _files;
    private readonly ISkinEngineCoordinator _engines;
    private readonly IApplicationSettingsStore _settings;
    private readonly IFileSkinPreferencesStore _store;
    private readonly IFileSkinArtworkService _artwork;
    private readonly AntdUI.Progress _taskProgress = new() { Name = "FileSkinTaskProgress", Dock = DockStyle.Fill, Height = 12, UseSystemText = false, Animation = 0 };
    private DateTime _taskStart = DateTime.UtcNow;
    private string _taskEta = "";
    private readonly Func<bool> _gameRunning;
    private readonly Func<int, CancellationToken, Task<int?>>? _readConfirmedSlot;
    private readonly FileSkinBrowserModel _model = new();
    private readonly CslolSkinNames _names = new();
    private readonly CslolChampionSearch _championSearch = new();
    private static readonly string[] HeroPositions = ["", "TOP", "MIDDLE", "JUNGLE", "BOTTOM", "SUPPORT"];
    private FileSkinPreferences _preferences = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _cardsRequest, _heroesRequest, _applyRequest, _catalogRequest;
    private bool _prefetchArt;
    private readonly List<Control> _resourceActions = [];
    private bool IsIdle => !_busy && !_switching && _packTask is null && !_disposing;
    private string? _gameNotice;
    private readonly AntdUI.Input _path = new() { Name = "FileSkinGamePath", Dock = DockStyle.Fill, PlaceholderText = "选择英雄联盟 Game 目录" };
    private readonly AntdUI.Input _heroQuery = new() { Name = "FileSkinHeroSearch", Dock = DockStyle.Top, Height = 44, PlaceholderText = "英雄 · 中文 / 拼音 / 首字母 / 英文" };
    private readonly AntdUI.Select _heroLane = new() { Name = "FileSkinHeroLane", Dock = DockStyle.Top, Height = 38, List = true };
    private readonly AntdUI.Input _query = new() { Name = "FileSkinSearch", Dock = DockStyle.Fill, PlaceholderText = "在当前英雄中搜索皮肤…" };
    private readonly AntdUI.Select _filter = new() { Name = "FileSkinFilter", Width = 140, Height = 42, List = true };
    private readonly AntdUI.Label _status = new() { Name = "FileSkinStatus", Dock = DockStyle.Top, Height = 27, Text = "加载本地皮肤资源…", TextMultiLine = false, AutoEllipsis = true };
    private readonly AntdUI.Label _modeLabel = new() { Name = "FileSkinModeLabel", Dock = DockStyle.Top, Height = 24, Text = "环境检测中…", TextMultiLine = false, AutoEllipsis = true };
    private readonly Panel _loadPanel = new() { Name = "FileSkinLoadPanel", Dock = DockStyle.Top, Height = 96, Visible = false, Padding = new Padding(12, 0, 12, 4) };
    private readonly Panel _loadTop = new() { Dock = DockStyle.Top, Height = 25 };
    private readonly AntdUI.Label _loadSummary = new() { Dock = DockStyle.Fill, TextMultiLine = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Text = "尚未加载皮肤" };
    private readonly AntdUI.Label _loadPage = new() { Dock = DockStyle.Right, Width = 54, TextAlign = ContentAlignment.MiddleCenter, Text = "0 / 0" };
    private readonly AntdUI.Button _loadNext = new() { Dock = DockStyle.Right, Width = 32, Height = 24, Text = "›" };
    private readonly AntdUI.Button _loadPrev = new() { Dock = DockStyle.Right, Width = 32, Height = 24, Text = "‹" };
    private readonly FlowLayoutPanel _loadFlow = new() { Name = "FileSkinLoadFlow", Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true, Padding = new Padding(0, 2, 0, 2) };
    private readonly AntdUI.Input _loadDebug = new()
    {
        Name = "FileSkinLoadDebug", AccessibleName = UiLanguage.IsEnglish ? "Skin load log" : "皮肤加载日志",
        Dock = DockStyle.Bottom, Height = 58,
        Visible = false, Font = new Font(UiMetrics.FontFamily, 8), Multiline = true, ReadOnly = true, AutoScroll = true
    };
    private string _loadSnapshot = "";
    private readonly AntdUI.Label _count = new() { Name = "FileSkinCount", Dock = DockStyle.Top, Height = 30 };
    private readonly FlowLayoutPanel _heroes = new() { Name = "FileSkinHeroes", Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(6) };
    private readonly FlowLayoutPanel _cards = new() { Name = "FileSkinCards", Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12, 4, 4, 12) };
    private readonly FlowLayoutPanel _tray = new() { Name = "FileSkinSelectionTray", Dock = DockStyle.Top, Height = 40, AutoScroll = true, WrapContents = false };
    private Action? _resizeFooter;
    private readonly FlowLayoutPanel _sourceSlotRow = new() { Dock = DockStyle.Top, Height = 42, WrapContents = false, Visible = false };
    private readonly AntdUI.Input _sourceSlot = new() { Name = "FileSkinSourceSlot", Width = 160, Height = 36, PlaceholderText = "客户端槽位，如 6" };
    private readonly AntdUI.Button _applySlot = new() { Name = "FileSkinApplySlot", Text = "应用到指定槽位", Width = 172, Height = 36, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Label _selection = new() { Name = "FileSkinSelectionCount", Width = 160, Height = 42 };
    private readonly AntdUI.Button _apply = new() { Name = "FileSkinApply", Text = "应用所选皮肤", Width = 174, Height = 44, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _stop = new() { Name = "FileSkinStop", Text = "停止 / 取消", Width = 120, Height = 44 };
    private readonly AntdUI.Button _clearCache = new() { Name = "FileSkinClearCache", Text = "清理缓存", Width = 110, Height = 44 };
    private readonly AntdUI.Button _clear = new() { Name = "FileSkinClear", Text = "清除全部", Width = 100, Height = 42 };
    private readonly AntdUI.Select _presets = new() { Name = "FileSkinPresets", Width = 145, Height = 42, List = true, PlaceholderText = "恢复预设" };
    private readonly AntdUI.Input _presetName = new() { Name = "FileSkinPresetName", Width = 130, Height = 42, Text = "我的预设" };
    private readonly AntdUI.Button _save = new() { Name = "FileSkinSavePreset", Text = "保存预设", Width = 110, Height = 42 };
    private readonly AntdUI.Label _pageLabel = new() { Name = "FileSkinPageNumber", Width = 130, Height = 36, TextAlign = ContentAlignment.MiddleCenter };
    private readonly AntdUI.Button _previous = new() { Name = "FileSkinPreviousPage", Text = "上一页", Width = 90, Height = 36 };
    private readonly AntdUI.Button _next = new() { Name = "FileSkinNextPage", Text = "下一页", Width = 90, Height = 36 };
    private readonly TableLayoutPanel _body = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _heroSearchDelay = new() { Interval = 300 };
    private readonly AntdUI.Switch _enabled = new() { Name = "FileSkinEnabled", Width = 52, Height = 30 };
    private bool _syncingEnabled, _switching;
    private string? _champion;
    private IReadOnlyList<CslolSkinEntry> _filtered = [];
    private readonly Dictionary<FileSkinArtTile, CslolSkinEntry> _skinTiles = [];
    private readonly Dictionary<FileSkinArtTile, string> _heroTiles = [];
    private bool _loaded, _busy, _disposing;
    private readonly AntdUI.Button _resourceToggle = new() { Name = "FileSkinResourceToggle", Dock = DockStyle.Top, Height = 36, Text = "游戏路径与资源管理" };
    private int _page;
    private readonly UiToolTip _resourceTips = new();
    private bool _catalogRefreshPending;
    private string? _slotChampion;

    internal void InvalidateCatalog()
    {
        if (_disposing) return;
        _catalogRefreshPending = true;
        _loaded = false;
        _catalogRequest?.Cancel();
        _applyRequest?.Cancel();
        UpdateControls();
    }

    public FileSkinBrowserForm(ICslolSkinService files, ISkinEngineCoordinator engines, IApplicationSettingsStore settings,
        IFileSkinPreferencesStore preferences, IFileSkinArtworkService artwork, Func<bool>? gameRunning = null,
        Func<int, CancellationToken, Task<int?>>? readConfirmedSlot = null)
    {
        _files = files; _engines = engines; _settings = settings; _store = preferences; _artwork = artwork;
        _gameRunning = gameRunning ?? CslolSkinService.IsGameRunning;
        _readConfirmedSlot = readConfirmedSlot;
        Dock = DockStyle.Fill; Font = new Font(UiMetrics.FontFamily, 10); Name = "FileSkinBrowser";
        _resourceTips.SetToolTip(_sourceSlot, "输入客户端实际使用的 SkinID 槽位（1–999），不是目标皮肤 ID。原皮使用普通应用。");
        BuildLayout();
        _heroQuery.TextChanged += (_, _) => { _heroSearchDelay.Stop(); _heroSearchDelay.Start(); };
        _heroSearchDelay.Tick += (_, _) => { _heroSearchDelay.Stop(); FilterHeroes(); };
        _heroLane.Items.AddRange(["全部分路", "上单", "中单", "打野", "下路", "辅助"]); _heroLane.SelectedIndex = 0;
        _heroLane.SelectedIndexChanged += (_, _) => { _heroSearchDelay.Stop(); FilterHeroes(); };
        _query.TextChanged += (_, _) => FilterCards();
        _filter.Items.AddRange(["仅皮肤", "含炫彩 / 形态", "仅收藏", "仅已选择"]); _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => FilterCards();
        _clear.Click += (_, _) => { _model.Clear(); RefreshSelection(); FilterCards(); };
        _previous.Click += (_, _) => { _page--; RenderCards(); };
        _next.Click += (_, _) => { _page++; RenderCards(); };
        _apply.Click += async (_, _) => await ApplyAsync(sourceSlot: null);
        _applySlot.Click += async (_, _) => { if (int.TryParse(_sourceSlot.Text, out int slot)) await ApplyAsync(slot); };
        _sourceSlot.TextChanged += (_, _) => UpdateSlotButton();
        _clearCache.Click += async (_, _) =>
        {
            if (!CanMaintainResources()) return;
            _busy = true;
            UpdateControls();
            _status.Text = "正在清理换肤缓存…";
            try
            {
                var cache = await Task.Run(() =>
                {
                    _files.ClearOverlayCache();
                    return _files.GetOverlayCacheInfo();
                });
                if (!_disposing) _status.Text = $"已清理换肤缓存，当前占用 {cache.Bytes / 1048576d:F0} MB";
            }
            catch (Exception error) { if (!_disposing) _status.Text = "清理缓存未完成：" + error.Message; }
            finally { _busy = false; if (!_disposing) UpdateControls(); }
        };
        _stop.Click += async (_, _) =>
        {
            if (_catalogRequest is { } load) load.Cancel();
            else if (_applyRequest is { } apply) apply.Cancel();
            else if (_files.IsRunning) await StopRunningAsync();
            UpdateControls();
        };
        SkinModeWarning.BindSwitch(_enabled, () => SkinModeWarning.Confirm(this, SkinEngineMode.File));
        _enabled.CheckedChanged += async (_, _) => { if (!_syncingEnabled) await ToggleEnabledAsync(_enabled.Checked); };
        _engines.Changed += EngineChanged;
        _save.Click += (_, _) => SavePreset();
        _presets.SelectedIndexChanged += (_, _) =>
        {
            if (!IsIdle || !_loaded || _presets.SelectedIndex < 0) return;
            var key = _presets.Items[_presets.SelectedIndex]?.ToString() ?? "";
            if (_preferences.Presets.TryGetValue(key, out var picks)) { _model.Restore(picks); RefreshSelection(); FilterCards(); }
        };
        _files.StatusChanged += Progress;
        Load += async (_, _) => await LoadCatalogAsync();
        _watch.Tick += async (_, _) =>
        {
            SyncEnabled();
            UpdateControls();
            SyncLoadFlow();
            if (_catalogRefreshPending && IsIdle) await LoadCatalogAsync();
        };
        _watch.Start();
        VisibleChanged += (_, _) => { SyncEnabled(); UpdateControls(); FocusDraftChampion(); };
        _cards.Resize += (_, _) => ResizeCards();
        _heroes.Resize += (_, _) => ResizeHeroes();
        Resize += (_, _) => ResizeSidebar();
        DpiChangedAfterParent += (_, _) => { ResizeSidebar(); ResizeHeroes(); ResizeCards(); };
        ResizeSidebar();
        _status.TextChanged += (_, _) => _resourceTips.SetToolTip(_status, _status.Text ?? "");
        UiTheme.Apply(this); SyncEnabled(); UpdateControls();
        SkinOwnershipBadges.Observe(this, RefreshOwnershipBadges);
    }

    private void BuildLayout()
    {
        _body.ColumnStyles.Add(new(SizeType.Absolute, 260)); _body.ColumnStyles.Add(new(SizeType.Percent, 100));
        _body.RowStyles.Add(new(SizeType.Percent, 100));
        var sidebar = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10, 6, 10, 8), Name = "FileSkinSidebar" };
        var all = new AntdUI.Button { Name = "FileSkinAllHeroes", Dock = DockStyle.Top, Height = 38, Text = "全部英雄 · 跨英雄搜索" };
        all.Click += (_, _) => { _champion = null; _query.PlaceholderText = "在所有英雄中搜索皮肤…"; FilterCards(); HighlightHeroes(); };
        var filters = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 78, ColumnCount = 1, RowCount = 2 };
        filters.ColumnStyles.Add(new(SizeType.Percent, 100));
        filters.RowStyles.Add(new(SizeType.Percent, 50)); filters.RowStyles.Add(new(SizeType.Percent, 50));
        _filter.Dock = DockStyle.Fill;
        filters.Controls.Add(_query, 0, 0); filters.Controls.Add(_filter, 0, 1);
        var resources = BuildResourceSection();
        sidebar.Controls.AddRange([_heroes, filters, all, _heroLane, _heroQuery, resources]);
        void KeepHeroRowVisible()
        {
            int minimum = resources.Height + all.Height + _heroLane.Height + _heroQuery.Height + filters.Height + Scale(94) + sidebar.Padding.Vertical;
            sidebar.AutoScrollMinSize = new Size(0, minimum);
        }
        resources.SizeChanged += (_, _) => KeepHeroRowVisible();
        DpiChangedAfterParent += (_, _) => KeepHeroRowVisible();
        KeepHeroRowVisible();

        var gallery = new Panel { Dock = DockStyle.Fill, Name = "FileSkinGallery" };
        var pagination = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 4, 12, 4) };
        pagination.Controls.AddRange([_next, _pageLabel, _previous]);
        _count.Padding = new Padding(12, 0, 0, 0);
        _loadSummary.Dock = DockStyle.Fill;
        _loadTop.Controls.Add(_loadSummary);
        _loadTop.Controls.Add(_loadPage);
        _loadTop.Controls.Add(_loadNext);
        _loadTop.Controls.Add(_loadPrev);
        _loadFlow.Scroll += (_, _) => UpdateLoadPage();
        _loadFlow.Resize += (_, _) => UpdateLoadPage();
        _loadPrev.Click += (_, _) => ScrollLoadFlow(-220);
        _loadNext.Click += (_, _) => ScrollLoadFlow(220);
        _loadPanel.Controls.Add(_loadDebug);
        _loadPanel.Controls.Add(_loadFlow);
        _loadPanel.Controls.Add(_loadTop);
        gallery.Controls.AddRange([_cards, pagination, _loadPanel, _count]);
        _body.Controls.Add(sidebar, 0, 0); _body.Controls.Add(gallery, 1, 0);

        var footer = new Panel { Name = "FileSkinFooter", Dock = DockStyle.Bottom, Height = 72, Padding = new Padding(12, 3, 12, 3) };
        var actions = new Panel { Dock = DockStyle.Fill };
        var choices = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
        var run = new FlowLayoutPanel { Dock = DockStyle.Right, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
        choices.Controls.AddRange([_selection, _clear, _presetName, _save, _presets]); run.Controls.AddRange([_apply, _stop, _clearCache]);
        actions.Controls.AddRange([choices, run]);
        _tray.Height = 37;
        _tray.Visible = false;
        _sourceSlotRow.Controls.AddRange([_sourceSlot, _applySlot]);
        footer.Controls.AddRange([actions, _sourceSlotRow, _tray]);
        void ResizeFooter()
        {
            if (_disposing || !footer.Visible) return;
            // 固定 320 像素装不下全部三个操作。空间不足时把操作移到预设下方。
            int available = ClientSize.Width - Padding.Horizontal - footer.Padding.Horizontal;
            bool compact = available < Scale(680);
            choices.SuspendLayout();
            try
            {
                _selection.Width = Scale(compact ? 124 : 160);
                _clear.Width = Scale(compact ? 82 : 100);
                _presetName.Width = Scale(compact ? 100 : 130);
                _save.Width = Scale(compact ? 86 : 110);
                _presets.Width = Scale(compact ? 116 : 145);
            }
            finally { choices.ResumeLayout(true); }
            Size runSize = run.GetPreferredSize(Size.Empty);
            Size choiceSize = choices.GetPreferredSize(Size.Empty);
            bool stacked = available < runSize.Width + choiceSize.Width;
            int actionHeight = stacked ? runSize.Height + choiceSize.Height : Math.Max(runSize.Height, choiceSize.Height);
            int scrollBar = SystemInformation.GetHorizontalScrollBarHeightForDpi(DeviceDpi);
            if (available < choiceSize.Width) actionHeight += scrollBar;
            actions.SuspendLayout();
            try
            {
                run.Dock = stacked ? DockStyle.Bottom : DockStyle.Right;
                if (stacked) run.Height = runSize.Height;
                else run.Width = runSize.Width;
                if (_tray.Visible)
                {
                    int trayWidth = _tray.Controls.Cast<Control>().Sum(chip => chip.Width + chip.Margin.Horizontal);
                    _tray.Height = Scale(37) + (trayWidth > available ? scrollBar : 0);
                }
                footer.Height = Math.Max(Scale(72), actionHeight + footer.Padding.Vertical) +
                    (_tray.Visible ? _tray.Height : 0) + (_sourceSlotRow.Visible ? _sourceSlotRow.Height : 0);
            }
            finally { actions.ResumeLayout(true); }
        }
        ClientSizeChanged += (_, _) => ResizeFooter();
        footer.VisibleChanged += (_, _) => { if (footer.Visible) ResizeFooter(); };
        _resizeFooter = ResizeFooter;
        DpiChangedAfterParent += (_, _) => ResizeFooter();
        Controls.AddRange([_body, footer]);
        ResizeFooter();
    }

    private Control BuildResourceSection()
    {
        var header = new Panel { Name = "FileSkinHeader", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var title = new AntdUI.Label { Dock = DockStyle.Top, Height = 30, Text = "游戏外换肤", Font = new Font(UiMetrics.FontFamily, 13, FontStyle.Bold) };
        var toggleRow = new Panel { Dock = DockStyle.Top, Height = 30 };
        _enabled.Dock = DockStyle.Right;
        toggleRow.Controls.Add(new AntdUI.Label { Dock = DockStyle.Fill, Text = "启用游戏外换肤" });
        toggleRow.Controls.Add(_enabled);
        var tools = new TableLayoutPanel { Name = "FileSkinResourceTools", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Visible = false };
        tools.ColumnStyles.Add(new(SizeType.Percent, 50)); tools.ColumnStyles.Add(new(SizeType.Percent, 50));
        _resourceToggle.IconSvg = "DownOutlined";
        _resourceToggle.Click += (_, _) =>
        {
            tools.Visible = !tools.Visible;
            _resourceToggle.IconSvg = tools.Visible ? "UpOutlined" : "DownOutlined";
        };
        void AddRow(int row, int height, Control first, Control? second = null)
        {
            tools.RowStyles.Add(new(SizeType.Absolute, height));
            first.Dock = DockStyle.Fill;
            tools.Controls.Add(first, 0, row);
            if (second is null) tools.SetColumnSpan(first, 2);
            else
            {
                second.Dock = DockStyle.Fill;
                tools.Controls.Add(second, 1, row);
            }
        }
        var browse = new AntdUI.Button { Text = "选择目录", Dock = DockStyle.Fill };
        var reload = new AntdUI.Button { Name = "FileSkinReload", Text = "刷新资源", Dock = DockStyle.Fill };
        browse.Click += (_, _) =>
        {
            if (!IsIdle) return;
            using var dialog = new FolderBrowserDialog { Description = "选择英雄联盟 Game 目录" };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK && TrySaveGamePath(dialog.SelectedPath))
                _status.Text = "已保存游戏目录 " + _path.Text;
        };
        reload.Click += async (_, _) => { if (IsIdle && TrySaveGamePath()) await LoadCatalogAsync(); };
        var config = _settings.Load();
        _prefetchArt = config.HighPerformanceEnabled;
        _path.Text = FileSkinGamePath.Resolve(config.CslolGamePath, config.GameClientPath) ?? config.CslolGamePath;
        _path.Leave += (_, _) => { if (IsIdle) TrySaveGamePath(); };
        _path.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (IsIdle && TrySaveGamePath() && _path.Text.Length > 0) _status.Text = "已保存游戏目录 " + _path.Text;
        };
        AddRow(0, 36, _path);
        AddRow(1, 36, browse, reload);
        int nextRow = 2;
        if (_files is IFileSkinResourceInstaller)
        {
            var manage = new AntdUI.Button { Text = "前往下载中心", Dock = DockStyle.Fill };
            manage.Click += (_, _) => DownloadCenterForm.TryOpen(this, DownloadCategory.FileSkins);
            AddRow(nextRow++, 36, manage);
        }
        var generate = new AntdUI.Button { Name = "FileSkinGeneratePacks", Text = "生成 / 更新皮肤包", Dock = DockStyle.Fill };
        generate.Click += async (_, _) => await GenerateSkinPacksAsync();
        var cancel = new AntdUI.Button { Text = "取消生成" };
        cancel.Click += (_, _) => _packTask?.Cancel();
        AddRow(nextRow++, 36, generate, cancel);
        var verify = new AntdUI.Button { Text = "重新验证全部" };
        verify.Click += async (_, _) => await GenerateSkinPacksAsync(force: true);
        var retry = new AntdUI.Button { Text = "重试失败项" };
        retry.Click += async (_, _) => await GenerateSkinPacksAsync();
        AddRow(nextRow++, 36, verify, retry);
        var rebuild = new AntdUI.Button { Text = "重建所选英雄" };
        rebuild.Click += async (_, _) =>
        {
            if (_champion == null) { _status.Text = "请先选择一个英雄"; return; }
            await GenerateSkinPacksAsync(champion: _champion);
        };
        var restore = new AntdUI.Button { Text = "恢复上一版本" };
        restore.Click += async (_, _) =>
        {
            if (!CanMaintainResources()) return;
            try
            {
                PackAudit.Rollback();
                if (await RefreshCatalogAsync(resetSelection: true) && !_disposing)
                    _status.Text = "已切换到上一版本，请重新选择皮肤";
            }
            catch (Exception e) { _status.Text = e.Message; }
        };
        AddRow(nextRow++, 36, rebuild, restore);
        void OpenReport(string? file)
        {
            try
            {
                string dir = SkinPackTooling.LocalPacksDirectory;
                Process.Start(new ProcessStartInfo(file == null ? dir : Path.Combine(dir, file)) { UseShellExecute = true });
            }
            catch (Exception e) { _status.Text = e.Message; }
        }
        var report = new AntdUI.Button { Text = "查看验证报告" };
        report.Click += (_, _) => OpenReport("review.tsv");
        var folder = new AntdUI.Button { Text = "打开资源目录" };
        folder.Click += (_, _) => OpenReport(null);
        AddRow(nextRow++, 36, report, folder);
        var cleanup = new AntdUI.Button { Name = "FileSkinCleanupHistory", Text = "清理历史垃圾", Dock = DockStyle.Fill };
        cleanup.Click += async (_, _) => await CleanupHistoryAsync();
        _resourceActions.AddRange([generate, verify, retry, rebuild, restore, cleanup]);
        AddRow(nextRow++, 36, cleanup);
        AddRow(nextRow++, 14, _taskProgress);
        header.Controls.AddRange([tools, _resourceToggle]);
        header.Controls.AddRange([_status, _modeLabel, toggleRow, title]);
        return header;
    }

    private int _draftChampionId;
    [System.ComponentModel.DefaultValue(0)]
    internal int LockedChampionId { get; set; }

    [System.ComponentModel.DefaultValue(0)]
    internal int DraftChampionId
    {
        get => _draftChampionId;
        set
        {
            if (_draftChampionId == value) return;
            _draftChampionId = value;
            FocusDraftChampion();
        }
    }

    private bool FocusDraftChampion()
    {
        if (_disposing || !Visible || !_loaded || _draftChampionId <= 0) return false;
        var entry = _model.Catalog.FirstOrDefault(e => e.ChampionId == _draftChampionId);
        if (entry == null) return false;
        var tile = _heroTiles.FirstOrDefault(p => p.Value == entry.ChampionKey).Key;
        if (tile == null) return false;
        _champion = entry.ChampionKey;
        _heroQuery.Text = "";
        _heroLane.SelectedIndex = 0;
        _heroSearchDelay.Stop();
        FilterHeroes();
        _query.Text = "";
        if (_filter.SelectedIndex >= 2) _filter.SelectedIndex = 0;
        _query.PlaceholderText = $"在{_names.Champion(_champion)}的皮肤中搜索…";
        HighlightHeroes();
        FilterCards();
        _heroes.ScrollControlIntoView(tile);
        return true;
    }

    private string SaveGamePath(string? selected = null)
    {
        string input = (selected ?? _path.Text).Trim();
        var config = _settings.Load();
        if (input.Length == 0 && string.IsNullOrWhiteSpace(config.CslolGamePath))
        {
            input = FileSkinGamePath.Resolve(null, config.GameClientPath) ?? "";
            if (input.Length == 0) return "";
        }
        string game = FileSkinGamePath.Resolve(input, null)
            ?? throw new InvalidOperationException("游戏目录无效，未更改已保存的路径。请选择英雄联盟 Game 目录。");
        if (!string.Equals(game, config.CslolGamePath, StringComparison.OrdinalIgnoreCase))
            _settings.Update(settings => settings.CslolGamePath = game);
        _path.Text = game;
        return game;
    }

    private bool TrySaveGamePath(string? selected = null)
    {
        try { SaveGamePath(selected); return true; }
        catch (Exception error) { _status.Text = error.Message; return false; }
    }

    internal Task LoadCatalogAsync() => RefreshCatalogAsync();

    private async Task<bool> RefreshCatalogAsync(bool resetSelection = false, CancellationToken remoteToken = default)
    {
        remoteToken.ThrowIfCancellationRequested();
        if (_busy || _disposing) return false;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, remoteToken);
        _catalogRequest = request;
        _catalogRefreshPending = false;
        _loaded = false;
        _busy = true;
        UpdateControls();
        _status.Text = "正在加载本地皮肤资源…";
        try
        {
            var entries = await Task.Run(() => _files.LoadCatalogAsync(request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            _preferences = _store.Load();
            if (resetSelection) _model.Clear();
            _model.SetCatalog(entries);
            if (_champion is null || !entries.Any(e => e.ChampionKey == _champion))
                _champion = entries.FirstOrDefault()?.ChampionKey;
            _loaded = true;
            RenderHeroes();
            if (!FocusDraftChampion()) FilterCards();
            RefreshSelection();
            RefreshPresets();
            _status.Text = $"本地资源 {_model.Catalog.Count:N0} 个 · 版本 {_files.CatalogPatch} · 应用后再进入游戏";
            await UpdateEnvironmentLabelAsync(request.Token);
            SyncLoadFlow();
            return true;
        }
        catch (Exception error)
        {
            _loaded = false;
            if (_disposing) return false;
            _model.SetCatalog([]);
            _champion = null;
            RenderHeroes();
            FilterCards();
            RefreshSelection();
            string message = error is OperationCanceledException ? "已取消加载资源" : "资源加载失败：" + error.Message;
            _status.Text = resetSelection ? $"回退后{message}，请刷新资源。" : message;
            return false;
        }
        finally
        {
            _catalogRequest = null;
            _busy = false;
            if (!_disposing) UpdateControls();
        }
    }

    private async Task UpdateEnvironmentLabelAsync(CancellationToken token)
    {
        try
        {
            string? game = FileSkinGamePath.Resolve(_path.Text, null);
            var snapshot = await _files.RefreshEnvironmentAsync(game ?? _path.Text, token).ConfigureAwait(true);
            if (_disposing) return;
            if (snapshot is null) { _modeLabel.Text = "环境检测不可用：当前资源服务不支持"; return; }
            string plan = _files.ModePlan?.Summary ?? "";
            _modeLabel.Text = $"环境：{snapshot.StateText} · 模式：{plan}";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (!_disposing) { _modeLabel.Text = "环境检测失败：" + error.Message; }
    }

    private void SyncLoadFlow()
    {
        if (_disposing) return;
        var report = _files.LastLoadReport;
        var result = _files.LastApplyResult;
        string snapshot = $"{report?.Sequence ?? 0}|{result?.Stage}|{result?.Ok}|{result?.Message}|{RuntimeDiagnostics.Enabled}";
        if (snapshot == _loadSnapshot) return;
        _loadSnapshot = snapshot;
        if (report is null && result is null) { _loadPanel.Visible = false; return; }
        _loadPanel.Visible = true;
        _loadFlow.SuspendLayout();
        try
        {
            foreach (Control control in _loadFlow.Controls.Cast<Control>().ToArray()) control.Dispose();
            var steps = new List<FileSkinLoadStep>();
            if (report is not null) steps.AddRange(report.Steps);
            if (result is not null)
            {
                string title = result.Ok ? "⑤ 加载结果" : $"⑤ 失败（{result.Stage}）";
                string value = result.Ok
                    ? result.Stage == "waiting" ? "换肤进程已启动，等待进入游戏" : result.Message
                    : result.Message;
                var detail = new StringBuilder();
                detail.AppendLine($"Stage={result.Stage}；Ok={result.Ok}");
                detail.AppendLine("Message=" + result.Message);
                if (result.RunoverlayPid is int pid) detail.AppendLine("PID=" + pid);
                if (!string.IsNullOrEmpty(result.OverlayPath)) detail.AppendLine("Overlay=" + result.OverlayPath);
                if (result.ResourceReview is { } review) detail.AppendLine("Review=" + review.Summary);
                steps.Add(new FileSkinLoadStep(title, value, detail.ToString().TrimEnd(), result.Ok));
            }
            foreach (var step in steps) _loadFlow.Controls.Add(BuildLoadCard(step, report));
            _loadSummary.Text = result is null ? report?.Summary ?? "等待加载"
                : (result.Ok ? "成功 · " : "失败 · ") + (report?.Summary ?? result.Message);
            bool debug = RuntimeDiagnostics.Enabled;
            _loadDebug.Visible = debug;
            _loadPanel.Height = debug ? 158 : 96;
            if (debug)
            {
                var debugText = new StringBuilder();
                if (result is not null) debugText.AppendLine($"[{result.Stage}] {(result.Ok ? "成功" : "失败")}：{result.Message}");
                if (report is not null) debugText.AppendLine(report.DebugDetail);
                debugText.AppendLine($"时间：{(report?.At ?? DateTime.Now):HH:mm:ss}");
                _loadDebug.Text = debugText.ToString().TrimEnd();
                _resourceTips.SetToolTip(_loadDebug, _loadDebug.Text);
            }
        }
        finally { _loadFlow.ResumeLayout(true); }
        UpdateLoadPage();
        ScrollLoadFlow(100000);
    }

    private Control BuildLoadCard(FileSkinLoadStep step, FileSkinLoadReport? report)
    {
        var palette = UiTheme.Palette;
        var card = new Panel
        {
            Width = 224, Height = 58, Margin = new Padding(0, 0, 8, 0), Padding = new Padding(8, 3, 8, 3),
            BackColor = step.Ok ? palette.SurfaceMuted : Color.FromArgb(253, 236, 234), Cursor = Cursors.Hand
        };
        var title = new Label { Dock = DockStyle.Top, Height = 18, Text = step.Title, Font = new Font(UiMetrics.FontFamily, 8, FontStyle.Bold), AutoEllipsis = true };
        var value = new Label { Dock = DockStyle.Fill, Text = step.Value, Font = new Font(UiMetrics.FontFamily, 8), AutoEllipsis = true };
        void Show()
        {
            if (RuntimeDiagnostics.Enabled)
            {
                _loadDebug.Visible = true;
                _loadPanel.Height = 158;
                _loadDebug.Text = step.Title + "：" + step.Value + "\n" + step.Detail + (report is null ? "" : "\n---\n" + report.DebugDetail);
                _resourceTips.SetToolTip(_loadDebug, _loadDebug.Text);
            }
            else _loadSummary.Text = step.Title + "：" + step.Value;
        }
        card.Click += (_, _) => Show();
        title.Click += (_, _) => Show();
        value.Click += (_, _) => Show();
        card.Controls.Add(value);
        card.Controls.Add(title);
        return card;
    }

    private void ScrollLoadFlow(int delta)
    {
        int current = -_loadFlow.AutoScrollPosition.X;
        int max = Math.Max(0, _loadFlow.DisplayRectangle.Width - _loadFlow.ClientSize.Width);
        int target = Math.Clamp(current + delta, 0, max);
        _loadFlow.AutoScrollPosition = new Point(target, 0);
        UpdateLoadPage();
    }

    private void UpdateLoadPage()
    {
        int visible = Math.Max(1, _loadFlow.ClientSize.Width);
        int total = Math.Max(1, _loadFlow.DisplayRectangle.Width);
        int pages = Math.Max(1, (int)Math.Ceiling(total / (double)visible));
        int current = -_loadFlow.AutoScrollPosition.X;
        int page = Math.Min(pages, Math.Max(1, current / visible + 1));
        _loadPage.Text = $"{page} / {pages}";
        _loadPrev.Enabled = current > 0;
        _loadNext.Enabled = page < pages;
    }

    private void RenderHeroes()
    {
        if (_disposing) return;
        _heroSearchDelay.Stop();
        _heroesRequest?.Cancel(); _heroesRequest?.Dispose(); _heroesRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _heroes.SuspendLayout();
        try
        {
            foreach (Control control in _heroes.Controls.Cast<Control>().ToArray()) control.Dispose();
            _heroTiles.Clear();
            var query = _heroQuery.Text.Trim();
            foreach (var entry in _model.Catalog.DistinctBy(e => e.ChampionKey))
            {
                var tile = new FileSkinArtTile
                {
                    Name = "FileHero_" + entry.ChampionKey,
                    Compact = true,
                    Width = 56,
                    Height = 84,
                    Margin = new Padding(2),
                    Font = HeroFont,
                    Caption = _names.Champion(entry.ChampionKey),
                    AccessibleName = _names.Champion(entry.ChampionKey),
                    Selected = entry.ChampionKey == _champion,
                    Visible = MatchesHero(entry.ChampionKey, query)
                };
                tile.SelectedByUser += () => { _champion = entry.ChampionKey; _query.PlaceholderText = $"在{_names.Champion(_champion)}的皮肤中搜索…"; HighlightHeroes(); FilterCards(); };
                tile.ApplyTheme(UiTheme.Palette); _heroTiles[tile] = entry.ChampionKey; _heroes.Controls.Add(tile);
                _ = LoadArtAsync(tile, entry, true, _heroesRequest.Token);
            }
        }
        finally { _heroes.ResumeLayout(true); }
        ResizeHeroes();
    }

    private void FilterHeroes()
    {
        if (_disposing) return;
        var query = _heroQuery.Text.Trim();
        // Keep controls and decoded artwork alive while typing; only their visibility changes.
        _heroes.SuspendLayout();
        try
        {
            _heroes.AutoScrollPosition = Point.Empty;
            foreach (var pair in _heroTiles)
                pair.Key.Visible = MatchesHero(pair.Value, query);
        }
        finally { _heroes.ResumeLayout(true); }
    }

    private bool MatchesHero(string key, string query) => _championSearch.Matches(key, _names.Champion(key), query,
        HeroPositions[Math.Clamp(_heroLane.SelectedIndex, 0, HeroPositions.Length - 1)]);

    private void HighlightHeroes()
    { foreach (var pair in _heroTiles) { pair.Key.Selected = pair.Value == _champion; pair.Key.Invalidate(); } }

    private void FilterCards()
    {
        _page = 0;
        _filtered = _model.Filter(_champion, e => _names.Matches(e, _query.Text), _preferences.Favorites,
            _filter.SelectedIndex == 2, _filter.SelectedIndex == 3, _filter.SelectedIndex != 0);
        RenderCards();
    }

    private void RenderCards()
    {
        _cards.AutoScrollPosition = Point.Empty;
        _cardsRequest?.Cancel(); _cardsRequest?.Dispose(); _cardsRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        foreach (Control control in _cards.Controls.Cast<Control>().ToArray()) control.Dispose(); _skinTiles.Clear();
        int pages = Math.Max(1, (_filtered.Count + PageSize - 1) / PageSize); _page = Math.Clamp(_page, 0, pages - 1);
        _count.Text = $"{(_champion is null ? "全部英雄" : _names.Champion(_champion))}  ·  {_filtered.Count} 个皮肤  ·  每个英雄可选一款";
        foreach (var entry in _filtered.Skip(_page * PageSize).Take(PageSize))
        {
            string name = _names.Display(entry);
            string champion = _names.Champion(entry.ChampionKey);
            string suffix = " " + champion;
            var tile = new FileSkinArtTile
            {
                Name = "FileSkinCard_" + (entry.ChromaId ?? entry.SkinId.ToString()),
                Width = 184,
                Height = 200,
                Margin = new Padding(6),
                Caption = _champion != null && name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name,
                Badge = champion,
                Quality = FileSkinQualities.Get(entry),
                Selected = _model.IsSelected(entry),
                Favorite = _preferences.Favorites.Contains(entry.FileName),
                AccessibleName = name,
                Tag = entry
            };
            UpdateTileOwnership(tile, entry);
            tile.SelectedByUser += () =>
            {
                if (!IsIdle || !_loaded) return; _model.Toggle(entry); RefreshSelection(); if (_filter.SelectedIndex == 3) FilterCards();
                else foreach (var pair in _skinTiles) { pair.Key.Selected = _model.IsSelected(pair.Value); pair.Key.Invalidate(); }
            };
            tile.FavoriteByUser += () =>
            {
                if (!IsIdle || !_loaded) return;
                var favorites = new HashSet<string>(_preferences.Favorites, StringComparer.OrdinalIgnoreCase);
                if (!favorites.Add(entry.FileName)) favorites.Remove(entry.FileName);
                if (!TrySavePreferences(_preferences with { Favorites = favorites })) return;
                tile.Favorite = favorites.Contains(entry.FileName);
                tile.Invalidate();
                if (_filter.SelectedIndex == 2) FilterCards();
            };
            tile.ApplyTheme(UiTheme.Palette); _cards.Controls.Add(tile); _skinTiles[tile] = entry;
            QueueCardArtwork(tile, entry, _cardsRequest.Token);
        }
        if (_filtered.Count == 0) _cards.Controls.Add(new AntdUI.Label { Text = "没有匹配的皮肤，试试其他关键词或筛选。", AutoSize = true, TextMultiLine = true });
        _pageLabel.Text = $"{_page + 1} / {pages}"; _previous.Enabled = _page > 0; _next.Enabled = _page + 1 < pages;
        ResizeCards();
    }

    private static bool IsOwned(CslolSkinEntry entry)
    {
        // 形态的复合标识不是库存 ID，不能借用母皮肤的拥有状态。
        int id = entry.SkinId;
        if (entry.ChromaId is not null && !int.TryParse(entry.ChromaId, out id)) return false;
        int champion = entry.ChampionId > 0 ? entry.ChampionId : entry.SkinId / 1000;
        return champion > 0 && id / 1000 == champion && id % 1000 > 0 && SkinOwnershipBadges.IsOwned(id);
    }

    private void UpdateTileOwnership(FileSkinArtTile tile, CslolSkinEntry entry)
    {
        tile.Owned = IsOwned(entry);
        string suffix = tile.Owned ? " · " + UiLanguage.T("已拥有") : "";
        tile.AccessibleDescription = SkinQualityStyle.Label(tile.Quality) + suffix;
        _resourceTips.SetToolTip(tile, tile.AccessibleName + suffix);
        tile.Invalidate();
    }

    private string SelectionChipText(CslolSkinEntry entry) =>
        _names.Display(entry) + (IsOwned(entry) ? " · " + UiLanguage.T("已拥有") : "") + " ×";

    private void RefreshOwnershipBadges()
    {
        if (_disposing) return;
        foreach (var (tile, entry) in _skinTiles) UpdateTileOwnership(tile, entry);
        foreach (var chip in _tray.Controls.OfType<AntdUI.Button>())
            if (chip.Tag is CslolSkinEntry entry) chip.Text = SelectionChipText(entry);
    }

    private void ResizeCards()
    {
        int available = GridWidth(_cards);
        int columns = Math.Clamp(available / Scale(208), 1, 4);
        _cards.SuspendLayout();
        try
        {
            foreach (var tile in _skinTiles.Keys)
            {
                int width = Math.Max(1, available / columns - tile.Margin.Horizontal);
                tile.Size = new Size(width, (int)Math.Ceiling(width * 9d / 16) + Scale(48));
            }
        }
        finally { _cards.ResumeLayout(true); }
    }

    private void ResizeSidebar() => _body.ColumnStyles[0].Width = Math.Clamp((int)(ClientSize.Width * .19), Scale(190), Scale(300));

    private void ResizeHeroes()
    {
        int column = GridWidth(_heroes) / 4;
        _heroes.SuspendLayout();
        try
        {
            foreach (var tile in _heroTiles.Keys)
                tile.Width = Math.Clamp(column - tile.Margin.Horizontal, 20, Scale(56));
        }
        finally { _heroes.ResumeLayout(true); }
    }

    private int Scale(int size) => size * DeviceDpi / 96;

    // Keep one scrollbar's space available whether the current page actually needs it.
    private static int GridWidth(ScrollableControl grid) =>
        grid.Width - grid.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;

    internal void ConfigurePosterPrefetch(bool highPerformance)
    {
        if (_disposing || _prefetchArt == highPerformance) return;
        _prefetchArt = highPerformance;
        if (_cardsRequest == null) return;
        if (highPerformance)
        {
            foreach (var tile in _skinTiles.Keys) tile.RequestArtwork();
            return;
        }
        // 节能模式只为实际滚入视口的卡片读取大图，已显示的图片继续复用。
        _cardsRequest.Cancel();
        _cardsRequest.Dispose();
        _cardsRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        foreach (var (tile, entry) in _skinTiles)
            if (!tile.HasArtwork) QueueCardArtwork(tile, entry, _cardsRequest.Token);
    }

    private void QueueCardArtwork(FileSkinArtTile tile, CslolSkinEntry entry, CancellationToken token)
    {
        tile.DeferArtwork(() => _ = LoadArtAsync(tile, entry, false, token));
        if (_prefetchArt) tile.RequestArtwork();
    }

    private async Task LoadArtAsync(FileSkinArtTile tile, CslolSkinEntry entry, bool hero, CancellationToken token)
    {
        try
        {
            if (!hero) await Task.Yield(); // 先完成卡片绘制，再读磁盘或网络。
            if (_disposing || tile.IsDisposed || token.IsCancellationRequested) return;
            var asset = hero ? await _artwork.GetChampionAsync(entry, token) : await _artwork.GetSkinAsync(entry, token);
            if (tile.IsDisposed || _disposing || token.IsCancellationRequested || asset is not { IsEmpty: false }) return;
            using var stream = new MemoryStream(asset.Content); using var image = Image.FromStream(stream); tile.SetArtwork(new Bitmap(image));
        }
        catch (OperationCanceledException) { }
        catch { /* Keep the named placeholder usable without artwork/network. */ }
    }

    private void RefreshSelection()
    {
        _tray.SuspendLayout();
        try
        {
            foreach (Control control in _tray.Controls.Cast<Control>().ToArray()) control.Dispose();
            foreach (var entry in _model.Selected)
            {
                var chip = new AntdUI.Button { Tag = entry, Text = SelectionChipText(entry), AutoSizeMode = AntdUI.TAutoSize.Auto, Height = Scale(32), Margin = new Padding(0, 0, Scale(8), 0) };
                chip.Click += (_, _) => { if (!IsIdle || !_loaded) return; _model.Toggle(entry); RefreshSelection(); FilterCards(); }; _tray.Controls.Add(chip);
            }
            _tray.Visible = _model.Selected.Count > 0;
        }
        finally { _tray.ResumeLayout(true); }
        bool showSlot = _model.Selected.Count == 1 && _model.Selected[0].LocalDefinitionSlot is not null;
        string? champion = showSlot ? _model.Selected[0].ChampionKey : null;
        if (!string.Equals(_slotChampion, champion, StringComparison.OrdinalIgnoreCase))
        {
            _slotChampion = champion;
            _sourceSlot.Text = "";
        }
        _sourceSlotRow.Visible = showSlot;
        _selection.Text = $"已选择 {_model.Selected.Count} 个英雄";
        _apply.Text = showSlot ? "应用到原皮 skin0" : $"应用 {_model.Selected.Count} 个皮肤";
        _resizeFooter?.Invoke();
        UpdateControls();
    }

    private void SavePreset()
    {
        if (!IsIdle || !_loaded) return;
        string name = _presetName.Text.Trim();
        if (name.Length == 0 || name.Length > 40) { _status.Text = "请输入 1–40 字的预设名称"; return; }
        var presets = new Dictionary<string, string[]>(_preferences.Presets, StringComparer.OrdinalIgnoreCase)
        {
            [name] = _model.Selected.Select(e => e.FileName).ToArray()
        };
        if (!TrySavePreferences(_preferences with { Presets = presets })) return;
        RefreshPresets();
        _status.Text = $"已保存预设：{name}";
    }

    private void RefreshPresets()
    { _presets.Items.Clear(); foreach (string key in _preferences.Presets.Keys) _presets.Items.Add(key); _presets.SelectedIndex = -1; }

    private bool TrySavePreferences(FileSkinPreferences candidate)
    {
        try
        {
            _store.Save(candidate);
            _preferences = candidate;
            return true;
        }
        catch (Exception error)
        {
            _status.Text = "保存失败：" + error.Message;
            return false;
        }
    }

    private async Task<bool> ApplyAsync(int? sourceSlot, CancellationToken remoteToken = default)
    {
        remoteToken.ThrowIfCancellationRequested();
        if (!IsIdle || !_loaded || _model.Selected.Count == 0 || _gameRunning()) return false;
        var picks = _model.Selected;
        if (sourceSlot is int current && (picks.Count != 1 || !picks[0].CanApplyForSlot(current))) return false;
        bool MissingLockedChampion() => LockedChampionId > 0 &&
            !picks.Any(p => (p.ChampionId > 0 ? p.ChampionId : p.SkinId / 1000) == LockedChampionId);
        if (MissingLockedChampion())
        {
            _status.Text = "所选皮肤不包含本局已锁定的英雄，请重新选择或切换预设。";
            RuntimeDiagnostics.Report("游戏外换肤", "手动选择不符", $"已锁定英雄 {LockedChampionId}，未应用其他英雄的预设。");
            return false;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, remoteToken);
        _applyRequest = request;
        _busy = true;
        UpdateControls();
        int? effectiveSlot = sourceSlot;
        string? slotNotice = null;
        try
        {
            if (!_engines.IsEnabled(SkinEngineMode.File)) throw new InvalidOperationException("请先开启游戏外换肤开关");
            if (sourceSlot is null && picks.Count == 1 && _readConfirmedSlot is not null && (LockedChampionId > 0 || DraftChampionId > 0))
            {
                var pick = picks[0];
                int championId = pick.ChampionId > 0 ? pick.ChampionId : pick.SkinId / 1000;
                int chromaId = int.TryParse(pick.ChromaId, out int parsedChroma) ? parsedChroma : 0;
                int? requestedSlot = FileSkinSlotSelection.RequestedSlot(championId, pick.SkinId, chromaId);
                if (championId > 0 && requestedSlot is int requested)
                {
                    try
                    {
                        int? confirmed = await _readConfirmedSlot(championId, request.Token).ConfigureAwait(true);
                        if (confirmed is int slot)
                        {
                            var route = FileSkinSlotSelection.Choose(slot, requested, pick);
                            if (route == FileSkinSlotRoute.Native)
                            {
                                if (_files.IsRunning) await StopRunningAsync();
                                if (!_disposing) _status.Text = $"客户端已原生选中 {pick.DisplayName}（skin{slot}），无需文件覆盖。";
                                RuntimeDiagnostics.Report("游戏外换肤", "槽位路由", $"Native skin{slot}，跳过覆盖");
                                return true;
                            }
                            if (route == FileSkinSlotRoute.Remapped)
                            {
                                effectiveSlot = slot;
                                slotNotice = $"检测到客户端正在使用已拥有皮肤 skin{slot}，将 {pick.DisplayName} 应用到 skin{slot}。";
                                RuntimeDiagnostics.Report("游戏外换肤", "槽位路由", $"Remapped skin{slot} <- {pick.DisplayName}");
                            }
                            else if (route == FileSkinSlotRoute.Unsupported)
                            {
                                _status.Text = $"客户端当前使用 skin{slot}，目标 {pick.DisplayName} 无法适配到该槽位；请切回原皮或手动指定槽位。";
                                RuntimeDiagnostics.Report("游戏外换肤", "槽位路由", $"Unsupported requested={requested} confirmed={slot}");
                                return false;
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or InvalidOperationException)
                    {
                        RuntimeDiagnostics.Report("游戏外换肤", "槽位读取失败", error.Message);
                    }
                }
            }
            string game = SaveGamePath();
            if (RuntimeDiagnostics.Enabled)
                RuntimeDiagnostics.Report("游戏外换肤", "手动请求",
                    $"客户端 skin{effectiveSlot ?? 0}，目标 " + string.Join("、", picks.Select(e => $"{e.ChampionKey} {e.SkinId}")));
            // 游戏会拒绝某些增量改写后的 WAD；只挂载 mod-tools 完整生成的覆盖层。
            var result = effectiveSlot is int source
                ? await _files.ApplyForSlotAsync(game, picks[0], source, request.Token)
                : await _files.ApplyAsync(game, picks, cancellationToken: request.Token);
            // 已完成的手动应用由“停止运行”显式停止，不能把已经启动的进程提示成已取消。
            if (result.Stage == "cancelled") request.Token.ThrowIfCancellationRequested();
            RuntimeDiagnostics.Report("游戏外换肤", "手动结果", result.Ok
                ? $"{result.Stage}，PID {result.RunoverlayPid}，已启动，尚未确认局内效果"
                : $"应用失败（{result.Stage}）");
            if (_disposing || _switching || !_loaded) return false;
            if (result.Ok && result.RunoverlayPid.HasValue && !_files.IsRunning)
            {
                _status.Text = "换肤进程已退出，请查看运行诊断。";
                return false;
            }
            if (result.Ok && MissingLockedChampion())
            {
                _status.Text = "准备期间已更换英雄，当前预设没有本局英雄。请重新选择后应用。";
                return false;
            }
            _status.Text = result.Ok
                ? (slotNotice ?? "") + (result.ResourceReview is { } review ? $"手动 skin{review.Slot} 已准备，{review.Summary}"
                    : "已启动手动换肤进程，等待进入游戏，尚未确认局内效果。")
                : $"应用失败（{result.Stage}）：{_names.TranslateStatus(result.Message, picks)}";
            return result.Ok;
        }
        catch (OperationCanceledException) { if (!_disposing && !_switching) _status.Text = "已取消应用"; }
        catch (Exception error)
        {
            if (_disposing) return false;
            _status.Text = "应用失败：" + error.Message;
            if (RuntimeDiagnostics.Enabled)
            {
                _loadPanel.Visible = true;
                _loadDebug.Visible = true;
                _loadPanel.Height = 158;
                _loadDebug.Text = $"应用异常：{error.GetType().Name}: {error.Message}\n{error.StackTrace}";
                _resourceTips.SetToolTip(_loadDebug, _loadDebug.Text);
            }
        }
        finally { _applyRequest = null; _busy = false; if (!_disposing) { SyncLoadFlow(); UpdateControls(); } }
        return false;
    }

    private bool CanMaintainResources()
    {
        if (!IsIdle) return false;
        if (!_gameRunning() && !_files.IsRunning) return true;
        _status.Text = "请先退出对局并停止游戏外换肤，再管理资源。";
        return false;
    }

    private void UpdateControls()
    {
        if (_disposing) return;
        bool running = _gameRunning();
        bool overlay = _files.IsRunning;
        bool editable = _loaded && IsIdle;
        _apply.Enabled = editable && !running && _engines.IsEnabled(SkinEngineMode.File) && _model.Selected.Count > 0 && _files.IsAvailable;
        _enabled.Enabled = !_switching;
        var request = _catalogRequest ?? _applyRequest;
        _stop.Text = _catalogRequest != null ? "取消加载" : _applyRequest != null ? "取消应用" : "停止运行";
        _stop.Enabled = !_switching && (request != null ? !request.IsCancellationRequested : overlay);
        _clear.Enabled = _save.Enabled = _presets.Enabled = _tray.Enabled = editable;
        _heroes.Enabled = _cards.Enabled = _filter.Enabled = _heroLane.Enabled = editable;
        _path.Enabled = IsIdle;
        _sourceSlot.Enabled = editable && !running;
        _clearCache.Enabled = IsIdle && !running && !overlay;
        foreach (var action in _resourceActions) action.Enabled = _clearCache.Enabled;
        UpdateSlotButton();

        string? notice = !running ? null : !CslolSkinService.HasGameWindow()
            ? "检测到游戏进程，但尚无游戏窗口。若持续无法进入，请停止运行，退出游戏后重试。"
            : overlay ? "已检测到游戏窗口 · 文件换肤进程运行中，新的选择需下局应用。" : "游戏已启动，当前没有运行中的文件换肤进程，退出对局后才能应用。";
        if (notice != null && notice != _gameNotice && editable) _status.Text = notice;
        if (editable || notice == null) _gameNotice = notice;
    }

    private void UpdateSlotButton() => _applySlot.Enabled = _apply.Enabled && _model.Selected.Count == 1 &&
        int.TryParse(_sourceSlot.Text, out int source) && _model.Selected[0].CanApplyForSlot(source);

    private void SyncEnabled()
    {
        _syncingEnabled = true; try { _enabled.Checked = _engines.IsEnabled(SkinEngineMode.File); } finally { _syncingEnabled = false; }
    }

    private void EngineChanged()
    {
        if (_disposing || IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(EngineChanged); } catch (InvalidOperationException) { } return; }
        SyncEnabled(); UpdateControls();
    }

    private async Task StopRunningAsync()
    {
        if (_switching || _disposing) return;
        _switching = true;
        UpdateControls();
        try
        {
            var result = await _files.StopAsync();
            if (!_disposing) _status.Text = result.Ok && !_files.IsRunning
                ? "已停止本次换肤，模式开关保持不变。" : "尚未停止，请重试。" + result.Message;
        }
        catch (Exception error) { if (!_disposing) _status.Text = "停止失败：" + error.Message; }
        finally { _switching = false; if (!_disposing) UpdateControls(); }
    }

    private async Task ToggleEnabledAsync(bool enabled)
    {
        if (_switching) return;
        try { await SetManagementEnabledAsync(enabled, _lifetime.Token); }
        catch (Exception error) { if (!_disposing) _status.Text = error.Message; }
    }

    internal async Task SetManagementEnabledAsync(bool enabled, CancellationToken token)
    {
        if (_switching) throw new InvalidOperationException("正在切换游戏外换肤，请稍后再试。");
        _switching = true; if (!enabled) _applyRequest?.Cancel(); UpdateControls();
        try
        {
            if (enabled) SaveGamePath();
            await _engines.SetEnabledAsync(SkinEngineMode.File, enabled, token);
            if (!_disposing) _status.Text = enabled ? "游戏外换肤已启用，其他换肤功能已关闭。" : "游戏外换肤已关闭，覆盖进程已停止。";
        }
        finally { _switching = false; if (!_disposing) { SyncEnabled(); UpdateControls(); } }
    }

    private void Progress(string text)
    {
        if (_disposing || !IsHandleCreated) return;
        var request = _applyRequest ?? _catalogRequest;
        try
        {
            BeginInvoke(() =>
            {
                if (_disposing || request != (_applyRequest ?? _catalogRequest) || request?.IsCancellationRequested == true) return;
                _status.Text = _names.TranslateStatus(text, _model.Selected);
            });
        }
        catch (InvalidOperationException) { }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        AntdContentTheme.Apply(this, palette); BackColor = palette.Surface;
        void ThemePanels(Control control)
        {
            foreach (Control child in control.Controls)
            {
                if (child is Panel or TableLayoutPanel or FlowLayoutPanel) child.BackColor = palette.SurfaceRaised;
                if (child is AntdUI.Label) child.BackColor = palette.SurfaceRaised;
                ThemePanels(child);
            }
        }
        ThemePanels(this);
        _body.BackColor = _cards.BackColor = palette.SurfaceMuted; _heroes.BackColor = palette.SurfaceRaised;
        _count.BackColor = palette.SurfaceMuted;
        _status.ForeColor = palette.TextSecondary;
        foreach (var tile in _skinTiles.Keys.Concat(_heroTiles.Keys)) tile.ApplyTheme(palette);
    }

    /// <summary>调用共用工具增量生成全部英雄的皮肤包（逻辑在 <see cref="SkinPackTooling"/>）。</summary>
    private CancellationTokenSource? _packTask;
    private async Task GenerateSkinPacksAsync(bool force = false, string? champion = null)
    {
        if (!CanMaintainResources()) return;
        using var task = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _packTask = task;
        UpdateControls();
        _status.Text = "正在扫描本机游戏版本及关联资源…";
        try
        {
            string game = SaveGamePath();
            _taskStart = DateTime.UtcNow;
            _taskEta = "计算中…";
            int code = await SkinPackTooling.GenerateAsync(line =>
            {
                if (_disposing) return;
                try { BeginInvoke(() => { if (!_disposing && _packTask == task && !_busy) _status.Text = "生成皮肤包：" + line + (_taskEta.Length == 0 ? "" : " · " + _taskEta); }); }
                catch (InvalidOperationException) { }
            }, (current, total) =>
            {
                if (_disposing) return;
                try
                {
                    BeginInvoke(() =>
                    {
                        if (_disposing || _packTask != task || _busy) return;
                        _taskProgress.Value = total > 0 ? (float)current / total : 0f;
                        _taskEta = FormatEta(_taskStart, current, total);
                        _status.Text = $"生成皮肤包 {current}/{total} · {_taskEta}";
                    });
                }
                catch (InvalidOperationException) { }
            }, task.Token, force: force, champion: champion, game: game).ConfigureAwait(true);
            if (_disposing || !await RefreshCatalogAsync()) return;
            var rows = System.Text.Json.JsonSerializer.Deserialize<PackAudit.Result[]>(
                await File.ReadAllTextAsync(Path.Combine(SkinPackTooling.LocalPacksDirectory, "report.json"), task.Token))!;
            if (_disposing || !_loaded) return;
            string Count(string kind) => $"{rows.Count(x => x.Kind == kind && x.State == "offline")}/{rows.Count(x => x.Kind == kind && x.State != "native")}";
            _status.Text = code == 0
                ? $"离线通过（待实测） · 皮肤 {Count("skin")} · 炫彩 {Count("chroma")} · 形态 {Count("form")} · 隔离 {rows.Count(x => x.State == "isolated")}"
                : "存在失败项，请查看验证报告";
        }
        catch (OperationCanceledException) { if (!_disposing) _status.Text = "皮肤包生成已取消"; }
        catch (Exception error) { if (!_disposing) _status.Text = "生成失败：" + error.Message; }
        finally { _packTask = null; if (!_disposing) UpdateControls(); }
    }

    /// <summary>清理旧流程残骸、实验备份与索引镜像；基座与皮肤包保留。</summary>
    private async Task CleanupHistoryAsync()
    {
        if (!CanMaintainResources()) return;
        _busy = true;
        UpdateControls();
        _taskProgress.Value = 0;
        _status.Text = "正在清理历史文件…";
        try
        {
            IProgress<(int, int)> progress = new Progress<(int Current, int Total)>(p =>
            {
                if (_disposing || !_busy || _catalogRequest != null || _applyRequest != null) return;
                _taskProgress.Value = p.Total > 0 ? (float)p.Current / p.Total : 0f;
                _status.Text = $"清理历史垃圾 {p.Current}/{p.Total}";
            });
            var result = await Task.Run(() => SkinPackTooling.CleanupHistoryDetailed(_files,
                (current, total) => progress.Report((current, total))));
            if (!_disposing)
            {
                _taskProgress.Value = result.Succeeded ? 1 : 0;
                _status.Text = result.Message;
            }
        }
        catch (Exception error) { if (!_disposing) _status.Text = "清理失败：" + error.Message; }
        finally { _busy = false; if (!_disposing) UpdateControls(); }
    }

    private static string FormatEta(DateTime started, int current, int total)
    {
        if (current <= 0 || total <= 0) return "预计剩余 —";
        double per = (DateTime.UtcNow - started).TotalSeconds / current;
        var remain = TimeSpan.FromSeconds(Math.Max(0, per * (total - current)));
        string text = remain.TotalHours >= 1 ? remain.ToString(@"h\:mm\:ss") : remain.ToString(@"m\:ss");
        return "预计剩余 " + text;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposing)
        {
            _disposing = true; _files.StatusChanged -= Progress; _engines.Changed -= EngineChanged; _watch.Dispose(); _heroSearchDelay.Dispose(); _resourceTips.Dispose(); _lifetime.Cancel();
            _cardsRequest?.Cancel(); _cardsRequest?.Dispose(); _applyRequest?.Cancel(); _lifetime.Dispose();
            _heroesRequest?.Cancel(); _heroesRequest?.Dispose();
        }
        base.Dispose(disposing);
    }
}
