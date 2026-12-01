using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class WallpaperPosterPickerForm : BorderlessAntdWindow, IThemeAware
{
    private readonly IChampionSkinResourceService _skins;
    private readonly IReadOnlyList<ChampionReference> _catalog;
    private readonly UiRequestScope _requests = new();
    private readonly AntdUI.Input _search = new() { Dock = DockStyle.Fill, PlaceholderText = "搜索英雄" };
    private readonly AntdUI.Select _champions = new() { Dock = DockStyle.Fill, List = true, DropDownArrow = true };
    private readonly AntdUI.Select _posters = new() { Dock = DockStyle.Fill, List = true, DropDownArrow = true, Enabled = false };
    private readonly AntdUI.Avatar _preview = new() { Dock = DockStyle.Fill, ImageFit = AntdUI.TFit.Contain };
    private readonly AntdUI.Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly AntdUI.Button _apply = new() { Text = "应用背景", Width = 140, Height = 38, Type = AntdUI.TTypeMini.Primary, Enabled = false };
    private bool _updatingChoices;

    internal Image? Poster => _preview.Image;
    internal string PosterName { get; private set; } = "";

    internal WallpaperPosterPickerForm(IChampionCatalog champions, IChampionSkinResourceService skins)
    {
        _skins = skins;
        _catalog = champions.GetAll()
            .Where(champion => champion.Id > 0 && !string.IsNullOrWhiteSpace(champion.DisplayName))
            .ToArray();
        Text = "选择 LOL 海报";
        ClientSize = new Size(760, 520);
        MinimumSize = new Size(570, 410);
        StartPosition = FormStartPosition.CenterParent;
        WindowLayout.ConfigureDpi(this);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(14, 8, 14, 10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        _champions.AccessibleName = "英雄";
        _posters.AccessibleName = "皮肤海报";
        layout.Controls.Add(_search, 0, 0);
        layout.SetColumnSpan(_search, 2);
        layout.Controls.Add(_champions, 0, 1);
        layout.Controls.Add(_posters, 1, 1);
        layout.Controls.Add(_preview, 0, 2);
        layout.SetColumnSpan(_preview, 2);
        layout.Controls.Add(_status, 0, 3);
        layout.SetColumnSpan(_status, 2);
        _apply.Anchor = AnchorStyles.Right;
        layout.Controls.Add(_apply, 1, 4);
        Controls.Add(layout);
        AntdWindowChrome.AddHeader(this, useWallpaper: false);

        PopulateChampions();
        _search.TextChanged += (_, _) => PopulateChampions();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || _champions.Items.Count == 0) return;
            e.SuppressKeyPress = true;
            if (_champions.Items.Count == 1) _champions.SelectedIndex = 0;
            else { _champions.Focus(); _champions.Expand = true; }
        };
        _champions.SelectedIndexChanged += async (_, _) => { if (!_updatingChoices) await LoadCatalogAsync(); };
        _posters.SelectedIndexChanged += async (_, _) => { if (!_updatingChoices) await LoadPosterAsync(); };
        _apply.Click += (_, _) => { if (Poster != null) DialogResult = DialogResult.OK; };
        FormClosed += (_, _) => _requests.Cancel();
        Disposed += (_, _) =>
        {
            _requests.Dispose();
            _preview.Image?.Dispose();
        };
        UiTheme.Apply(this);
        UiLanguage.Refresh(this);
    }

    private void PopulateChampions()
    {
        _requests.Cancel();
        _updatingChoices = true;
        try
        {
            string filter = _search.Text.Trim();
            _champions.SelectedIndex = -1;
            _champions.Items.Clear();
            foreach (var champion in _catalog.Where(champion => champion.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)))
                _champions.Items.Add(new AntdUI.SelectItem(champion.DisplayName, champion));
            _posters.SelectedIndex = -1;
            _posters.Items.Clear();
            _posters.Enabled = false;
        }
        finally { _updatingChoices = false; }
        SetPreview(null);
        _status.Text = UiLanguage.T(_champions.Items.Count == 0 ? "未找到英雄" : "请选择英雄。读取海报需要连接 LOL 客户端。");
    }

    private async Task LoadCatalogAsync()
    {
        using var request = _requests.Begin();
        _updatingChoices = true;
        _posters.SelectedIndex = -1;
        _posters.Items.Clear();
        _posters.Enabled = false;
        _updatingChoices = false;
        SetPreview(null);
        if (_champions.SelectedValue is not ChampionReference champion) return;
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
        if (_posters.SelectedValue is not PosterChoice choice || _champions.SelectedValue is not ChampionReference champion) return;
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
        _apply.Enabled = image != null;
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        _preview.BackColor = palette.SurfaceMuted;
        _champions.BackColor = _posters.BackColor = palette.SurfaceRaised;
        _champions.ForeColor = _posters.ForeColor = palette.TextPrimary;
        _status.ForeColor = palette.TextPrimary;
    }

    private sealed record PosterChoice(ChampionSkinResource Skin, string Name);
}
