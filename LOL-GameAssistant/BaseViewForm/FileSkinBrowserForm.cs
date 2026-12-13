using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;
using System.Diagnostics;
using System.Text;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Out-of-game resource browser. It has no native hero catalog, hotkeys, or in-game overlay state.</summary>
public sealed class FileSkinBrowserForm : UserControl, IThemeAware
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
    private readonly FileSkinBrowserModel _model = new();
    private readonly CslolSkinNames _names = new();
    private readonly CslolChampionSearch _championSearch = new();
    private static readonly string[] HeroPositions = ["", "TOP", "MIDDLE", "JUNGLE", "BOTTOM", "SUPPORT"];
    private FileSkinPreferences _preferences = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _cardsRequest, _heroesRequest, _applyRequest;
    private readonly AntdUI.Input _path = new() { Name = "FileSkinGamePath", Dock = DockStyle.Fill, PlaceholderText = "选择英雄联盟 Game 目录" };
    private readonly AntdUI.Input _heroQuery = new() { Name = "FileSkinHeroSearch", Dock = DockStyle.Top, Height = 44, PlaceholderText = "英雄 · 中文 / 拼音 / 首字母 / 英文" };
    private readonly AntdUI.Select _heroLane = new() { Name = "FileSkinHeroLane", Dock = DockStyle.Top, Height = 38, List = true };
    private readonly AntdUI.Input _query = new() { Name = "FileSkinSearch", Dock = DockStyle.Fill, PlaceholderText = "在当前英雄中搜索皮肤…" };
    private readonly AntdUI.Select _filter = new() { Name = "FileSkinFilter", Width = 140, Height = 42, List = true };
    private readonly AntdUI.Label _status = new() { Name = "FileSkinStatus", Dock = DockStyle.Top, Height = 27, Text = "加载本地皮肤资源…", TextMultiLine = false, AutoEllipsis = true };
    private readonly AntdUI.Label _count = new() { Name = "FileSkinCount", Dock = DockStyle.Top, Height = 30 };
    private readonly FlowLayoutPanel _heroes = new() { Name = "FileSkinHeroes", Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(6) };
    private readonly FlowLayoutPanel _cards = new() { Name = "FileSkinCards", Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12, 4, 4, 12) };
    private readonly FlowLayoutPanel _tray = new() { Name = "FileSkinSelectionTray", Dock = DockStyle.Top, Height = 40, AutoScroll = true, WrapContents = false };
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

    internal void InvalidateCatalog() => _catalogRefreshPending = true;

    public FileSkinBrowserForm(ICslolSkinService files, ISkinEngineCoordinator engines, IApplicationSettingsStore settings,
        IFileSkinPreferencesStore preferences, IFileSkinArtworkService artwork, Func<bool>? gameRunning = null)
    {
        _files = files; _engines = engines; _settings = settings; _store = preferences; _artwork = artwork;
        _gameRunning = gameRunning ?? CslolSkinService.IsGameRunning;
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
    _clearCache.Click += (_, _) => {
        try { _files.ClearOverlayCache(); var cache = _files.GetOverlayCacheInfo(); _status.Text = $"已清理换肤缓存，当前占用 {cache.Bytes / 1048576d:F0} MB"; }
        catch (Exception error) { _status.Text = "清理缓存失败：" + error.Message; }
    };
        _stop.Click += async (_, _) => await ToggleEnabledAsync(false);
        _enabled.CheckedChanged += async (_, _) => { if (!_syncingEnabled) await ToggleEnabledAsync(_enabled.Checked); };
        _engines.Changed += EngineChanged;
        _save.Click += (_, _) => SavePreset();
        _presets.SelectedIndexChanged += (_, _) =>
        {
            if (_presets.SelectedIndex < 0) return;
            var key = _presets.Items[_presets.SelectedIndex]?.ToString() ?? "";
            if (_preferences.Presets.TryGetValue(key, out var picks)) { _model.Restore(picks); RefreshSelection(); FilterCards(); }
        };
        _files.StatusChanged += Progress;
        Load += async (_, _) => await LoadCatalogAsync();
        _watch.Tick += async (_, _) =>
        {
            SyncEnabled();
            UpdateControls();
            if (_catalogRefreshPending && !_busy) await LoadCatalogAsync();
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
        gallery.Controls.AddRange([_cards, pagination, _count]);
        _body.Controls.Add(sidebar, 0, 0); _body.Controls.Add(gallery, 1, 0);

        var footer = new Panel { Name = "FileSkinFooter", Dock = DockStyle.Bottom, Height = 72, Padding = new Padding(12, 3, 12, 3) };
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        actions.ColumnStyles.Add(new(SizeType.Percent, 100)); actions.ColumnStyles.Add(new(SizeType.Absolute, 320));
        var choices = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
        var run = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
        choices.Controls.AddRange([_selection, _clear, _presetName, _save, _presets]); run.Controls.AddRange([_apply, _stop, _clearCache]);
        actions.Controls.Add(choices, 0, 0); actions.Controls.Add(run, 1, 0);
        _tray.Height = 37;
        _tray.Visible = false;
        _sourceSlotRow.Controls.AddRange([_sourceSlot, _applySlot]);
        footer.Controls.AddRange([actions, _sourceSlotRow, _tray]);
        void ResizeFooter() => footer.Height = Scale(72 + (_tray.Visible ? 37 : 0) + (_sourceSlotRow.Visible ? 42 : 0));
        _tray.VisibleChanged += (_, _) => ResizeFooter();
        _sourceSlotRow.VisibleChanged += (_, _) => ResizeFooter();
        DpiChangedAfterParent += (_, _) => ResizeFooter();
        Controls.AddRange([_body, footer]);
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
            if (_busy) return; using var dialog = new FolderBrowserDialog { Description = "选择英雄联盟 Game 目录" };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK) _path.Text = CslolSkinService.ResolveGameDirectory(dialog.SelectedPath) ?? dialog.SelectedPath;
        };
        reload.Click += async (_, _) => await LoadCatalogAsync();
        var config = _settings.Load(); _path.Text = CslolSkinService.ResolveGameDirectory(config.CslolGamePath) ?? CslolSkinService.ResolveGameDirectory(config.GameClientPath) ?? config.CslolGamePath;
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
        generate.Click += async (_, _) => await GenerateSkinPacksAsync(generate);
        var cancel = new AntdUI.Button { Text = "取消生成" };
        cancel.Click += (_, _) => _packTask?.Cancel();
        AddRow(nextRow++, 36, generate, cancel);
        var verify = new AntdUI.Button { Text = "重新验证全部" };
        verify.Click += async (_, _) => await GenerateSkinPacksAsync(verify, force: true);
        var retry = new AntdUI.Button { Text = "重试失败项" };
        retry.Click += async (_, _) => await GenerateSkinPacksAsync(retry);
        AddRow(nextRow++, 36, verify, retry);
        var rebuild = new AntdUI.Button { Text = "重建所选英雄" };
        rebuild.Click += async (_, _) =>
        {
            if (_champion == null) { _status.Text = "请先选择一个英雄"; return; }
            await GenerateSkinPacksAsync(rebuild, champion: _champion);
        };
        var restore = new AntdUI.Button { Text = "恢复上一版本" };
        restore.Click += async (_, _) =>
        {
            try
            {
                PackAudit.Rollback();
                await LoadCatalogAsync();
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
        AddRow(nextRow++, 36, cleanup);
        AddRow(nextRow++, 14, _taskProgress);
        header.Controls.AddRange([tools, _resourceToggle]);
        header.Controls.AddRange([_status, toggleRow, title]);
        return header;
    }

    private int _draftChampionId;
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

    internal async Task LoadCatalogAsync()
    {
        if (_busy || _disposing) return;
        _catalogRefreshPending = false;
        _busy = true; UpdateControls();
        try
        {
            _model.SetCatalog(await Task.Run(() => _files.LoadCatalogAsync(_lifetime.Token)));
            if (_disposing) return;
            _preferences = _store.Load(); _loaded = true;
            _champion ??= _model.Catalog.FirstOrDefault()?.ChampionKey;
            RenderHeroes(); if (!FocusDraftChampion()) FilterCards(); RefreshSelection(); RefreshPresets();
            _status.Text = $"本地资源 {_model.Catalog.Count:N0} 个 · 版本 {_files.CatalogPatch} · 应用后再进入游戏";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposing) _status.Text = "资源加载失败：" + error.Message; }
        finally { _busy = false; if (!_disposing) UpdateControls(); }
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
            tile.AccessibleDescription = SkinQualityStyle.Label(tile.Quality);
            _resourceTips.SetToolTip(tile, name);
            tile.SelectedByUser += () =>
            {
                if (_busy) return; _model.Toggle(entry); RefreshSelection(); if (_filter.SelectedIndex == 3) FilterCards();
                else foreach (var pair in _skinTiles) { pair.Key.Selected = _model.IsSelected(pair.Value); pair.Key.Invalidate(); }
            };
            tile.FavoriteByUser += () =>
            {
                if (_busy) return; if (!_preferences.Favorites.Add(entry.FileName)) _preferences.Favorites.Remove(entry.FileName);
                tile.Favorite = _preferences.Favorites.Contains(entry.FileName); tile.Invalidate(); SavePreferences(); if (_filter.SelectedIndex == 2) FilterCards();
            };
            tile.ApplyTheme(UiTheme.Palette); _cards.Controls.Add(tile); _skinTiles[tile] = entry;
            _ = LoadArtAsync(tile, entry, false, _cardsRequest.Token);
        }
        if (_filtered.Count == 0) _cards.Controls.Add(new AntdUI.Label { Text = "没有匹配的皮肤，试试其他关键词或筛选。", AutoSize = true, TextMultiLine = true });
        _pageLabel.Text = $"{_page + 1} / {pages}"; _previous.Enabled = _page > 0; _next.Enabled = _page + 1 < pages;
        ResizeCards();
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

    private async Task LoadArtAsync(FileSkinArtTile tile, CslolSkinEntry entry, bool hero, CancellationToken token)
    {
        try
        {
            var asset = hero ? await _artwork.GetChampionAsync(entry, token) : await _artwork.GetSkinAsync(entry, token);
            if (tile.IsDisposed || _disposing || token.IsCancellationRequested || asset is not { IsEmpty: false }) return;
            using var stream = new MemoryStream(asset.Content); using var image = Image.FromStream(stream); tile.SetArtwork(new Bitmap(image));
        }
        catch (OperationCanceledException) { }
        catch { /* Keep the named placeholder usable without artwork/network. */ }
    }

    private void RefreshSelection()
    {
        foreach (Control control in _tray.Controls.Cast<Control>().ToArray()) control.Dispose();
        foreach (var entry in _model.Selected)
        {
            var chip = new AntdUI.Button { Text = _names.Display(entry) + " ×", AutoSizeMode = AntdUI.TAutoSize.Auto, Height = 32, Margin = new Padding(0, 0, 8, 0) };
            chip.Click += (_, _) => { if (_busy) return; _model.Toggle(entry); RefreshSelection(); FilterCards(); }; _tray.Controls.Add(chip);
        }
        _tray.Visible = _model.Selected.Count > 0;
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
        UpdateControls();
    }

    private void SavePreset()
    {
        string name = _presetName.Text.Trim();
        if (name.Length == 0 || name.Length > 40) { _status.Text = "请输入 1–40 字的预设名称"; return; }
        _preferences.Presets[name] = _model.Selected.Select(e => e.FileName).ToArray(); SavePreferences(); RefreshPresets(); _status.Text = $"已保存预设：{name}";
    }

    private void RefreshPresets()
    { _presets.Items.Clear(); foreach (string key in _preferences.Presets.Keys) _presets.Items.Add(key); _presets.SelectedIndex = -1; }

    private void SavePreferences()
    { try { _store.Save(_preferences); } catch (Exception error) { _status.Text = "保存失败：" + error.Message; } }

    private async Task ApplyAsync(int? sourceSlot)
    {
        if (_busy || !_loaded || _model.Selected.Count == 0) return;
        var picks = _model.Selected;
        if (sourceSlot is int current && (picks.Count != 1 || !picks[0].CanApplyForSlot(current))) return;
        _busy = true; UpdateControls();
        _applyRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            if (!_engines.IsEnabled(SkinEngineMode.File)) throw new InvalidOperationException("请先开启游戏外换肤开关");
            var config = _settings.Update(settings => settings.CslolGamePath = _path.Text.Trim());
            string? transition = sourceSlot is int slot ? $"{picks[0].ChampionKey} skin{slot} → skin{picks[0].LocalDefinitionSlot}" : null;
            if (transition is not null)
                RuntimeDiagnostics.Report("游戏外换肤", "手动覆盖位置", $"请求 {transition}");
            // 游戏会拒绝某些增量改写后的 WAD；只挂载 mod-tools 完整生成的覆盖层。
            var result = sourceSlot is int source
                ? await _files.ApplyForSlotAsync(config.CslolGamePath, picks[0], source, _applyRequest.Token)
                : await _files.ApplyAsync(config.CslolGamePath, picks, cancellationToken: _applyRequest.Token);
            if (transition is not null)
                RuntimeDiagnostics.Report("游戏外换肤", "手动覆盖位置", $"{transition}：{result.Stage}（{(result.Ok ? "覆盖进程已启动" : result.Message)}）");
            if (!_disposing) _status.Text = result.Ok
                ? result.ResourceReview is { } review ? $"skin{review.Slot} 已准备：{review.Summary}"
                    : sourceSlot.HasValue ? $"skin{sourceSlot} 覆盖层已准备，自动选肤不会替换本次挂载。" : "已准备完成，请进入游戏。"
                : $"应用失败（{result.Stage}）：{_names.TranslateStatus(result.Message, picks)}";
        }
        catch (OperationCanceledException) { if (!_disposing) _status.Text = "已取消"; }
        catch (Exception error) { if (!_disposing) _status.Text = error.Message; }
        finally { _applyRequest.Dispose(); _applyRequest = null; _busy = false; if (!_disposing) UpdateControls(); }
    }

    private void UpdateControls()
    {
        if (_disposing) return;
        bool running = _gameRunning();
        _apply.Enabled = _engines.IsEnabled(SkinEngineMode.File) && _loaded && !_busy && !_switching && !running && _files.IsAvailable && _model.Selected.Count > 0;
        _enabled.Enabled = !_switching;
        _stop.Enabled = _busy || _files.IsRunning; _clear.Enabled = _save.Enabled = _presets.Enabled = !_busy;
        _heroes.Enabled = _cards.Enabled = _path.Enabled = _filter.Enabled = _heroLane.Enabled = !_busy;
        _sourceSlot.Enabled = !_busy && !running;
        UpdateSlotButton();
        if (running && !_busy) _status.Text = !CslolSkinService.HasGameWindow()
            ? "检测到游戏进程，但尚无游戏窗口。若持续无法进入，请点击停止 / 取消，退出游戏后重试。"
            : _files.IsRunning ? "已检测到游戏窗口 · 文件换肤进程运行中，新的选择需下局应用。" : "已检测到游戏窗口：可以浏览和选择，退出对局后才能应用。";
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
            await _engines.SetEnabledAsync(SkinEngineMode.File, enabled, token);
            if (!_disposing) _status.Text = enabled ? "游戏外换肤已启用，其他换肤功能已关闭。" : "游戏外换肤已关闭，覆盖进程已停止。";
        }
        finally { _switching = false; if (!_disposing) { SyncEnabled(); UpdateControls(); } }
    }

    private void Progress(string text)
    {
        if (_disposing || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
        {
            if (!_disposing)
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
    private async Task GenerateSkinPacksAsync(AntdUI.Button button, bool force = false, string? champion = null)
    {
        if (_packTask != null) { _status.Text = "已有生成任务"; return; }
        using var task = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _packTask = task;
        button.Enabled = false;
        _status.Text = "正在扫描本机游戏版本及关联资源…";
        try
        {
            _taskStart = DateTime.UtcNow;
            _taskEta = "计算中…";
            int code = await SkinPackTooling.GenerateAsync(line =>
            {
                if (_disposing) return;
                try { BeginInvoke(() => { if (!_disposing) _status.Text = "生成皮肤包：" + line + (_taskEta.Length == 0 ? "" : " · " + _taskEta); }); }
                catch (InvalidOperationException) { }
            }, (current, total) =>
            {
                if (_disposing) return;
                try
                {
                    BeginInvoke(() =>
                    {
                        if (_disposing) return;
                        _taskProgress.Value = total > 0 ? (float)current / total : 0f;
                        _taskEta = FormatEta(_taskStart, current, total);
                        _status.Text = $"生成皮肤包 {current}/{total} · {_taskEta}";
                    });
                }
                catch (InvalidOperationException) { }
            }, task.Token, force: force, champion: champion, game: _path.Text.Trim()).ConfigureAwait(true);
            if (_disposing) return;
            await LoadCatalogAsync();
            var rows = System.Text.Json.JsonSerializer.Deserialize<PackAudit.Result[]>(
                await File.ReadAllTextAsync(Path.Combine(SkinPackTooling.LocalPacksDirectory, "report.json"), task.Token))!;
            string Count(string kind) => $"{rows.Count(x => x.Kind == kind && x.State == "offline")}/{rows.Count(x => x.Kind == kind && x.State != "native")}";
            _status.Text = code == 0
                ? $"离线通过（待实测） · 皮肤 {Count("skin")} · 炫彩 {Count("chroma")} · 形态 {Count("form")} · 隔离 {rows.Count(x => x.State == "isolated")}"
                : "存在失败项，请查看验证报告";
        }
        catch (OperationCanceledException) { _status.Text = "皮肤包生成已取消"; }
        catch (Exception error) { _status.Text = "生成失败：" + error.Message; }
        finally { _packTask = null; if (!_disposing) button.Enabled = true; }
    }

    /// <summary>清理旧流程残骸、实验备份与索引镜像；基座与皮肤包保留。</summary>
    private async Task CleanupHistoryAsync()
    {
        _taskProgress.Value = 0;
        try
        {
            _taskStart = DateTime.UtcNow;
            (int removed, long freed) = await Task.Run(() => SkinPackTooling.CleanupHistory(null, (current, total) =>
            {
                if (_disposing) return;
                try
                {
                    BeginInvoke(() =>
                    {
                        if (_disposing) return;
                        _taskProgress.Value = total > 0 ? (float)current / total : 0f;
                        _status.Text = $"清理历史垃圾 {current}/{total}";
                    });
                }
                catch (InvalidOperationException) { }
            })).ConfigureAwait(true);
            _status.Text = removed == 0 ? "没有需要清理的历史文件" : $"已清理 {removed} 项，释放 {freed / 1048576d:F0} MB";
        }
        catch (Exception error) { _status.Text = "清理失败：" + error.Message; }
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
