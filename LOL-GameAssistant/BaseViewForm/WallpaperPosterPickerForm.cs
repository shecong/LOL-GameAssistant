using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class WallpaperPosterPickerForm : BorderlessAntdWindow, IThemeAware
{
    private readonly IChampionSkinResourceService _skins;
    private readonly IGameAssetService _assets;
    private readonly IReadOnlyList<ChampionReference> _catalog;
    private readonly UiRequestScope _requests = new();
    private readonly Dictionary<ChampionReference, FileSkinArtTile> _tiles = [];
    private readonly UiToolTip _toolTip = new() { AutoPopDelay = 16000, InitialDelay = 320, ReshowDelay = 120, ShowAlways = true };
    private readonly CslolChampionSearch _championSearch = new();
    private readonly AntdUI.Input _search = new() { Dock = DockStyle.Fill, PlaceholderText = "搜索英雄" };
    private readonly AntdUI.Select _laneFilter = new()
    {
        Name = "WallpaperChampionLaneFilter", Dock = DockStyle.Fill, List = true, DropDownArrow = true
    };
    private readonly FlowLayoutPanel _champions = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(4), TabStop = false
    };
    private readonly AntdUI.Label _championHeading = new() { Dock = DockStyle.Fill, Text = "英雄" };
    private readonly AntdUI.Label _posterHeading = new() { Dock = DockStyle.Fill, Text = "皮肤海报" };
    private readonly AntdUI.Select _posters = new() { Dock = DockStyle.Fill, List = true, DropDownArrow = true, Enabled = false };
    private readonly AntdUI.Avatar _preview = new() { Dock = DockStyle.Fill, ImageFit = AntdUI.TFit.Contain };
    private readonly AntdUI.Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly AntdUI.Button _apply = new() { Text = "应用背景", Width = 140, Height = 38, Type = AntdUI.TTypeMini.Primary, Enabled = false };
    private ChampionReference? _selectedChampion;
    private bool _updatingChoices;
    private ChampionReference[] _filteredChampions = [];

    internal Image? Poster => _preview.Image;
    internal string PosterName { get; private set; } = "";

    internal WallpaperPosterPickerForm(IChampionCatalog champions, IChampionSkinResourceService skins, IGameAssetService assets)
    {
        _skins = skins;
        _assets = assets;
        _catalog = champions.GetAll()
            .Where(champion => champion.Id > 0 && !string.IsNullOrWhiteSpace(champion.DisplayName))
            .DistinctBy(champion => champion.Id)
            .ToArray();
        Text = "选择 LOL 海报";
        ClientSize = new Size(840, 520);
        MinimumSize = new Size(570, 410);
        StartPosition = FormStartPosition.CenterParent;
        WindowLayout.ConfigureDpi(this);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(14, 8, 14, 10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        _champions.AccessibleName = _championHeading.Text;
        _posters.AccessibleName = "皮肤海报";
        _champions.Margin = _championHeading.Margin = new Padding(3, 3, 12, 3);
        var filters = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = _champions.Margin
        };
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        filters.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _search.Margin = new Padding(0, 0, 5, 0);
        _laneFilter.Margin = Padding.Empty;
        _laneFilter.AccessibleName = UiLanguage.IsEnglish ? "Filter champions by lane" : "英雄分路筛选";
        foreach (var (key, zh, en) in new[]
        {
            ("", "全部分路", "All lanes"), ("TOP", "上单", "Top"), ("JUNGLE", "打野", "Jungle"),
            ("MIDDLE", "中单", "Mid"), ("BOTTOM", "下路", "Bot"), ("SUPPORT", "辅助", "Support")
        })
            _laneFilter.Items.Add(new AntdUI.SelectItem(UiLanguage.IsEnglish ? en : zh, key));
        _laneFilter.SelectedIndex = 0;
        filters.Controls.Add(_search, 0, 0);
        filters.Controls.Add(_laneFilter, 1, 0);
        layout.Controls.Add(_championHeading, 0, 0);
        layout.Controls.Add(_posterHeading, 1, 0);
        layout.Controls.Add(filters, 0, 1);
        layout.Controls.Add(_posters, 1, 1);
        layout.Controls.Add(_champions, 0, 2);
        layout.SetRowSpan(_champions, 3);
        layout.Controls.Add(_preview, 1, 2);
        layout.Controls.Add(_status, 1, 3);
        _apply.Anchor = AnchorStyles.Right;
        layout.Controls.Add(_apply, 1, 4);
        Controls.Add(layout);
        AntdWindowChrome.AddHeader(this, useWallpaper: false);

        BuildChampionTiles();
        FilterChampions();
        _search.TextChanged += (_, _) => FilterChampions();
        _laneFilter.SelectedIndexChanged += (_, _) => FilterChampions();
        _search.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || _filteredChampions.Length == 0) return;
            e.SuppressKeyPress = true;
            var first = _filteredChampions[0];
            _tiles[first].Focus();
            if (_filteredChampions.Length == 1) await SelectChampionAsync(first);
        };
        Shown += async (_, _) => await LoadChampionIconsAsync();
        _posters.SelectedIndexChanged += async (_, _) => { if (!_updatingChoices) await LoadPosterAsync(); };
        _apply.Click += (_, _) => { if (Poster != null) DialogResult = DialogResult.OK; };
        FormClosed += (_, _) => _requests.Dispose();
        Disposed += (_, _) =>
        {
            _requests.Dispose();
            _toolTip.Dispose();
            _preview.Image?.Dispose();
        };
        UiTheme.Apply(this);
        UiLanguage.Refresh(this);
    }

    private void BuildChampionTiles()
    {
        _champions.SuspendLayout();
        try
        {
            foreach (var champion in _catalog)
            {
                var tile = new FileSkinArtTile
                {
                    Compact = true, Size = new Size(77, 81), Margin = new Padding(2),
                    Caption = champion.DisplayName, AccessibleName = champion.DisplayName
                };
                tile.SelectedByUser += async () => await SelectChampionAsync(champion);
                _toolTip.SetToolTip(tile, champion.DisplayName);
                _tiles.Add(champion, tile);
                _champions.Controls.Add(tile);
            }
        }
        finally { _champions.ResumeLayout(); }
    }

    private void FilterChampions()
    {
        string filter = _search.Text.Trim();
        string lane = _laneFilter.SelectedValue as string ?? "";
        _filteredChampions = _catalog.Where(champion =>
            champion.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase) &&
            _championSearch.MatchesPosition(champion.Id, lane)).ToArray();
        var matches = _filteredChampions.ToHashSet();
        _champions.SuspendLayout();
        try
        {
            _champions.AutoScrollPosition = Point.Empty;
            foreach (var (champion, tile) in _tiles) tile.Visible = matches.Contains(champion);
        }
        finally { _champions.ResumeLayout(); }
        if (_selectedChampion != null && matches.Contains(_selectedChampion))
            _champions.ScrollControlIntoView(_tiles[_selectedChampion]);
        else
            ResetSelection();
    }

    private async Task SelectChampionAsync(ChampionReference champion)
    {
        if (_selectedChampion == champion && _posters.Enabled) return;
        SetSelectedChampion(champion);
        await LoadCatalogAsync(champion);
    }

    private void SetSelectedChampion(ChampionReference? champion)
    {
        if (_selectedChampion is { } previous)
        {
            _tiles[previous].Selected = false;
            _tiles[previous].Invalidate();
        }
        _selectedChampion = champion;
        if (champion != null)
        {
            _tiles[champion].Selected = true;
            _tiles[champion].Invalidate();
        }
    }

    private Task LoadChampionIconsAsync()
    {
        CancellationToken token = _requests.Token;
        int next = 0;
        return Task.WhenAll(Enumerable.Range(0, Math.Min(4, _catalog.Count)).Select(_ => LoadNextAsync()));

        async Task LoadNextAsync()
        {
            // Workers resume on the UI thread, where both the list and its images are owned.
            while (!token.IsCancellationRequested && next < _catalog.Count)
            {
                ChampionReference champion = _catalog[next++];
                try
                {
                    var asset = await _assets.GetChampionIconAsync(champion.Id, token).WaitAsync(TimeSpan.FromSeconds(5), token);
                    if (token.IsCancellationRequested || IsDisposed) return;
                    if (asset is null || asset.IsEmpty) continue;
                    using var stream = new MemoryStream(asset.Content, writable: false);
                    using var image = Image.FromStream(stream);
                    _tiles[champion].SetArtwork(new Bitmap(image, new Size(64, 64)));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception) { /* Icons are optional; the placeholder remains selectable. */ }
            }
        }
    }

    private void ClearPosters()
    {
        _updatingChoices = true;
        _posters.SelectedIndex = -1;
        _posters.Items.Clear();
        _posters.Enabled = false;
        _updatingChoices = false;
        SetPreview(null);
    }

    private void ResetSelection()
    {
        SetSelectedChampion(null);
        _requests.Cancel();
        ClearPosters();
        _status.Text = UiLanguage.T(_filteredChampions.Length == 0 ? "未找到英雄" : "请选择英雄。读取海报需要连接 LOL 客户端。");
    }

    private async Task LoadCatalogAsync(ChampionReference champion)
    {
        using var request = _requests.Begin();
        ClearPosters();
        _status.Text = UiLanguage.T("正在读取皮肤海报…");
        try
        {
            string? model = await _skins.GetModelAsync(champion.Id, request.Token);
            var skins = model == null ? [] : await _skins.GetCatalogAsync(model, request.Token);
            if (!request.IsCurrent) return;
            foreach (var skin in skins.Where(skin => !skin.IsChroma && skin.SplashPaths.Count > 0))
            {
                string name = skin.SkinNumber == 0 ? UiLanguage.T("默认原画") : skin.Name;
                _posters.Items.Add(new AntdUI.SelectItem(name, new PosterChoice(skin, name)));
            }
            _posters.Enabled = _posters.Items.Count > 0;
            if (_posters.Enabled) _posters.SelectedIndex = 0;
            else _status.Text = UiLanguage.T("没有读取到海报，请确认 LOL 客户端已连接。");
        }
        catch (OperationCanceledException) when (!request.IsCurrent) { }
        catch (Exception error) { ShowLoadError(request, error); }
    }

    private async Task LoadPosterAsync()
    {
        using var request = _requests.Begin();
        SetPreview(null);
        if (_posters.SelectedValue is not PosterChoice choice || _selectedChampion is not { } champion) return;
        _status.Text = UiLanguage.T("正在加载海报…");
        try
        {
            var asset = await _skins.GetPosterAsync(choice.Skin with { PosterPaths = choice.Skin.SplashPaths }, request.Token);
            if (!request.IsCurrent) return;
            if (asset is null || asset.IsEmpty)
            {
                _status.Text = UiLanguage.T("暂时无法获取这张海报。");
                return;
            }
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(asset.Content, writable: false);
                return WallpaperFiles.Decode(stream);
            }, request.Token);
            if (!request.IsCurrent) { bitmap.Dispose(); return; }
            PosterName = champion.DisplayName + " · " + choice.Name;
            SetPreview(bitmap);
            _status.Text = PosterName;
        }
        catch (OperationCanceledException) when (!request.IsCurrent) { }
        catch (Exception error) { ShowLoadError(request, error); }
    }

    private void ShowLoadError(UiRequestScope.Request request, Exception error)
    {
        if (!request.IsCurrent) return;
        RuntimeDiagnostics.WriteException(error);
        _status.Text = UiLanguage.T("暂时无法获取这张海报。");
    }

    private void SetPreview(Image? image)
    {
        var old = _preview.Image;
        _preview.Image = image;
        old?.Dispose();
        if (image == null) PosterName = "";
        _apply.Enabled = image != null;
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        _preview.BackColor = palette.SurfaceMuted;
        _champions.BackColor = palette.SurfaceRaised;
        _posters.BackColor = palette.SurfaceRaised;
        _champions.ForeColor = palette.TextPrimary;
        _posters.ForeColor = palette.TextPrimary;
        _status.ForeColor = palette.TextSecondary;
        _championHeading.ForeColor = _posterHeading.ForeColor = palette.TextPrimary;
    }

    private sealed record PosterChoice(ChampionSkinResource Skin, string Name);
}
