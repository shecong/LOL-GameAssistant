using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using Label = AntdUI.Label;
using Panel = AntdUI.Panel;
using PictureBox = AntdUI.Avatar;

namespace LOL_GameAssistant.BaseViewForm;

public sealed partial class SkinToolsForm
{
    private readonly FlowLayoutPanel _skinNavigation = new()
    {
        Name = "SkinNavigation",
        Dock = DockStyle.Top,
        Height = 64,
        Padding = new Padding(12, 8, 0, 8),
        WrapContents = true,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink
    };

    private readonly AntdUI.Button _heroSkinTab = new()
    {
        Name = "HeroSkinTab",
        Text = "游戏换肤",
        Width = 156,
        Height = 48,
        Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold),
        Margin = new Padding(0, 0, 18, 0),
        Type = AntdUI.TTypeMini.Primary,
        BorderWidth = 1,
        Radius = 8
    };

    private readonly AntdUI.Button _objectSkinTab = new()
    {
        Name = "ObjectSkinTab",
        Text = "小兵与眼位换肤",
        Width = 180,
        Height = 48,
        Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold),
        Margin = new Padding(0, 0, 18, 0),
        BorderWidth = 1,
        Radius = 8
    };

    private readonly AntdUI.Button _fileSkinTab = new()
    {
        Name = "FileSkinTab",
        Text = "游戏外换肤",
        Width = 156,
        Height = 48,
        Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold),
        Margin = new Padding(0, 0, 18, 0),
        BorderWidth = 1,
        Radius = 8
    };

    private readonly AntdUI.Button _otherSettingsTab = new()
    {
        Name = "OtherSkinSettingsTab",
        Text = "其他设置",
        Width = 140,
        Height = 48,
        Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold),
        Margin = Padding.Empty,
        BorderWidth = 1,
        Radius = 8
    };

    private readonly AntdUI.Button _foreignSkinTab = new()
    {
        Name = "ForeignSkinTab",
        Text = "外服换肤",
        Width = 156,
        Height = 48,
        Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold),
        Margin = new Padding(0, 0, 18, 0),
        BorderWidth = 1,
        Radius = 8
    };

    private readonly IChampionSkinResourceService _skinResources;
    private readonly Dictionary<int, ChampionSkinResource> _clientSkins = [];
    private readonly PictureBox _poster = new() { Name = "SkinPoster", Dock = DockStyle.Fill, ImageFit = AntdUI.TFit.Contain };
    private readonly Label _posterCaption = new() { Dock = DockStyle.Bottom, Height = 60, Text = "连接游戏后显示当前英雄皮肤海报", TextAlign = ContentAlignment.MiddleCenter };
    private CancellationTokenSource? _previewCancellation;
    private string _previewKey = "";
    private bool _prefetchPosters;
    private CancellationTokenSource? _posterPrefetch;
    private string _prefetchSession = "";
    private (string Key, Task<GameAsset?> Read)? _warmingPoster;

    internal void ConfigurePosterPrefetch(bool highPerformance)
    {
        _prefetchPosters = highPerformance;
        foreach (var browser in Controls.OfType<DeferredPageHost>().SelectMany(host => host.Controls.OfType<FileSkinBrowserForm>()))
            browser.ConfigurePosterPrefetch(highPerformance);
        if (highPerformance) StartPosterPrefetch();
        else
        {
            StopPosterPrefetch();
            if (!PosterInView) ReleaseHiddenPoster();
        }
    }

    private bool PosterInView => PageActivity.IsActive(_poster) && FindForm()?.WindowState != FormWindowState.Minimized;

    internal void NotifyPosterActivity()
    {
        if (_disposing || IsDisposed) return;
        if (PosterInView) _ = UpdatePreviewAsync(_companionPreview);
        else if (!_prefetchPosters && _previewKey.Length != 0) ReleaseHiddenPoster();
    }

    private void StopPosterPrefetch()
    {
        _prefetchSession = "";
        _warmingPoster = null;
        var request = _posterPrefetch;
        _posterPrefetch = null;
        request?.Cancel();
    }

    private void StartPosterPrefetch()
    {
        if (!_prefetchPosters || _disposing || _catalog is not { } catalog || (!_champSelect && !_inProgress)) return;
        string session = $"{catalog.Session}:{catalog.Model}";
        if (_prefetchSession == session) return;
        StopPosterPrefetch();
        _prefetchSession = session;
        _ = WarmPostersAsync(catalog, session);
    }

    private async Task WarmPostersAsync(SkinCoreReply catalog, string session)
    {
        // 只预热当前英雄的少量压缩图片。控件不在前台时不创建 Bitmap，也不改变换肤选择。
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        _posterPrefetch = request;
        var token = request.Token;
        try
        {
            await Task.Delay(200, token);
            var resources = await _skinResources.GetCatalogAsync(catalog.Model, token);
            token.ThrowIfCancellationRequested();
            int current = (_companionPreview ?? SelectedSkinEntry)?.SkinNum ?? catalog.Skin;
            var posters = resources.Where(s => !s.IsChroma || s.SkinNumber == current)
                .OrderByDescending(s => s.SkinNumber == current)
                .DistinctBy(s => s.PosterPaths.FirstOrDefault() ?? s.SkinNumber.ToString()).Take(3);
            foreach (var skin in posters)
            {
                token.ThrowIfCancellationRequested();
                string key = $"{session}:{skin.SkinNumber}";
                if (_previewKey == key) continue;
                var read = _skinResources.GetPosterAsync(skin, token);
                _warmingPoster = (key, read);
                await read;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { RuntimeDiagnostics.Report("换肤海报", "预加载未完成", error.GetType().Name); }
        finally
        {
            if (_posterPrefetch == request)
            {
                _posterPrefetch = null;
                _warmingPoster = null;
            }
        }
    }

    private async Task<GameAsset?> ReadPreviewAsync(string key, ChampionSkinResource skin, CancellationToken token)
    {
        if (_warmingPoster is { } pending && pending.Key == key)
        {
            try { return await pending.Read.WaitAsync(token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* 切档取消预取，继续前台请求。 */ }
        }
        return await _skinResources.GetPosterAsync(skin, token);
    }

    private void ReleaseHiddenPoster()
    {
        _previewCancellation?.Cancel();
        _previewKey = "";
        _poster.Image?.Dispose();
        _poster.Image = null;
    }

    private Action<int>? _selectManagementPage;

    internal void ShowManagementPage(int index) => _selectManagementPage?.Invoke(index);

    private void BuildSkinNavigation(Control heroPage)
    {
        var navigation = _skinNavigation;
        navigation.Controls.AddRange([_heroSkinTab, _fileSkinTab, _objectSkinTab, _rankBorderTab, _foreignSkinTab, _otherSettingsTab]);
        int[] preferredWidths = navigation.Controls.Cast<Control>().Select(tab => tab.Width).ToArray();
        int previousGap = -1;
        void FitNavigation(bool force = false)
        {
            int width = WindowLayout.LogicalWidth(this);
            int gap = width < 720 ? 2 : width < 1030 ? 6 : 18;
            if (!force && previousGap == gap) return;
            previousGap = gap;
            navigation.SuspendLayout();
            try
            {
                for (int i = 0; i < navigation.Controls.Count; i++)
                {
                    Control tab = navigation.Controls[i];
                    int textWidth = TextRenderer.MeasureText(tab.Text, tab.Font).Width;
                    int minimum = WindowLayout.Px(navigation, width < 720 ? 84 : width < 1030 ? 100 : preferredWidths[i]);
                    tab.Width = Math.Max(minimum, textWidth + WindowLayout.Px(navigation, width < 720 ? 12 : 24));
                    tab.Margin = new Padding(0, 0, i == navigation.Controls.Count - 1 ? 0 :
                        WindowLayout.Px(navigation, gap), 0);
                }
            }
            finally { navigation.ResumeLayout(true); }
        }
        foreach (Control tab in navigation.Controls) tab.TextChanged += (_, _) => FitNavigation(force: true);
        // 在父容器完成停靠布局后再切换间距，避免从宽窗缩窄时保留旧的第二行。
        ClientSizeChanged += (_, _) => FitNavigation();
        navigation.VisibleChanged += (_, _) => { if (navigation.Visible) FitNavigation(force: true); };
        navigation.DpiChangedAfterParent += (_, _) => FitNavigation(force: true);
        FitNavigation();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 8, 12, 12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var operations = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var objects = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12), Visible = false };
        var objectCard = CreateObjectCard();
        objectCard.Dock = DockStyle.Top;
        objectCard.Height = 520;
        objects.Controls.Add(objectCard);
        var otherSettings = CreateOtherSettingsPage();
        var rankBorders = CreateRankBorderPage();
        operations.Controls.Add(heroPage);
        operations.Controls.Add(objects);
        operations.Controls.Add(otherSettings);
        operations.Controls.Add(rankBorders);
        var preview = new Panel { Name = "SkinPosterPanel", Dock = DockStyle.Fill, Padding = new Padding(12), Margin = Padding.Empty };
        preview.Controls.Add(_poster);
        preview.Controls.Add(_posterCaption);
        layout.Controls.Add(operations, 0, 0);
        layout.Controls.Add(preview, 1, 0);
        Controls.Add(layout);
        var files = new DeferredPageHost(() => new FileSkinBrowserForm(
            LOL_GameAssistant.Bootstrap.AppCompositionRoot.CslolSkins, _skinEngines, _settings,
            LOL_GameAssistant.Bootstrap.AppCompositionRoot.FileSkinPreferences,
            LOL_GameAssistant.Bootstrap.AppCompositionRoot.FileSkinArtwork,
            readConfirmedSlot: LOL_GameAssistant.Bootstrap.AppCompositionRoot.ReadConfirmedFileSkinSlotAsync)
            { DraftChampionId = _fileDraftChampion, LockedChampionId = _fileLockedChampion })
        { Dock = DockStyle.Fill, Visible = false };
        var foreign = new DeferredPageHost(() => new ForeignSkinForm(
            LOL_GameAssistant.Bootstrap.AppCompositionRoot.ForeignSkins, _skinEngines, _settings))
        { Dock = DockStyle.Fill, Visible = false };
        Controls.Add(files);
        Controls.Add(foreign);
        Controls.Add(navigation);
        void SelectPage(int index)
        {
            layout.Visible = index < 4;
            files.Visible = index == 4;
            foreign.Visible = index == 5;
            heroPage.Visible = index == 0;
            objects.Visible = index == 1;
            otherSettings.Visible = index == 2;
            rankBorders.Visible = index == 3;
            var tabs = new[] { _heroSkinTab, _objectSkinTab, _otherSettingsTab, _rankBorderTab, _fileSkinTab, _foreignSkinTab };
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].Type = i == index ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
                tabs[i].ForeColor = i == index ? Color.White : ForeColor;
            }
        }
        _selectManagementPage = SelectPage;
        SelectPage(0);
        _heroSkinTab.Click += (_, _) => SelectPage(0);
        _fileSkinTab.Click += (_, _) => SelectPage(4);
        _objectSkinTab.Click += (_, _) => SelectPage(1);
        _otherSettingsTab.Click += (_, _) => SelectPage(2);
        _rankBorderTab.Click += (_, _) => SelectPage(3);
        _foreignSkinTab.Click += (_, _) => SelectPage(5);
        bool? showingPreview = null;
        void FitPreview()
        {
            bool wide = WindowLayout.LogicalWidth(layout) >= 900;
            if (showingPreview == wide) return;
            showingPreview = wide;
            layout.SuspendLayout();
            try
            {
                preview.Visible = wide;
                layout.ColumnStyles[0].Width = wide ? 55 : 100;
                layout.ColumnStyles[1].Width = wide ? 45 : 0;
            }
            finally { layout.ResumeLayout(true); }
        }
        layout.ClientSizeChanged += (_, _) => FitPreview();
        layout.DpiChangedAfterParent += (_, _) => FitPreview();
        FitPreview();
        _poster.VisibleChanged += (_, _) => NotifyPosterActivity();
        _pageSurfaces.AddRange([layout, operations, objects, otherSettings, preview]);
    }

    internal void InvalidateFileSkinCatalog()
    {
        foreach (var browser in Controls.OfType<DeferredPageHost>().SelectMany(host => host.Controls.OfType<FileSkinBrowserForm>()))
            browser.InvalidateCatalog();
    }

    private string GetSkinDisplayName(SkinEntry entry)
    {
        if (!_clientSkins.TryGetValue(entry.SkinNum, out var skin)) return entry.Name + (string.IsNullOrWhiteSpace(entry.GearName) ? "" : $" · {entry.GearName}");
        string? variant = entry.GearName;
        if (string.IsNullOrWhiteSpace(variant) && !string.Equals(entry.Model, _catalog?.Model, StringComparison.OrdinalIgnoreCase)) variant = entry.Name;
        return skin.Name + (string.IsNullOrWhiteSpace(variant) || skin.Name.Contains(variant, StringComparison.OrdinalIgnoreCase) ? "" : $" · {variant}");
    }

    private SkinQuality GetSkinQuality(SkinEntry entry) => entry.SkinNum == 0 ? SkinQuality.Base
        : _clientSkins.GetValueOrDefault(entry.SkinNum)?.Quality ?? SkinQuality.Unknown;

    private string GetSkinQualityPrefix(SkinEntry entry)
    {
        string quality = SkinQualityStyle.Label(GetSkinQuality(entry));
        if (_clientSkins.GetValueOrDefault(entry.SkinNum)?.IsChroma == true) quality += " · " + UiLanguage.T("炫彩");
        return $"【{quality}】";
    }

    private string GetSkinOptionText(SkinEntry entry) => GetSkinQualityPrefix(entry) + GetSkinListName(entry);

    private void UpdateSkinQualityColors(ThemePalette palette)
    {
        for (int i = 0; i < _entries.Items.Count && i < _filtered.Count; i++)
            if (_entries.Items[i] is AntdUI.SelectItem item)
            {
                item.Fore = SkinQualityStyle.Foreground(GetSkinQuality(_filtered[i]), palette);
                item.ForeSub = palette.TextPrimary;
            }
        _entries.ForeColor = palette.TextPrimary;
        var selected = _entries.SelectedIndex >= 0 && _entries.SelectedIndex < _filtered.Count ? _filtered[_entries.SelectedIndex] : null;
        _entries.PrefixText = selected == null ? null : GetSkinQualityPrefix(selected);
        _entries.PrefixFore = selected == null ? palette.TextPrimary : SkinQualityStyle.Foreground(GetSkinQuality(selected), palette);
        _entries.Text = selected == null ? "" : ChoiceLabel(selected);
        _entries.Invalidate();
        _skinVariants.ForeColor = palette.TextPrimary;
        if (SelectedSkinEntry is { } variant) _skinVariants.Text = ChoiceLabel(variant, variant: true);
    }

    private async Task UpdatePreviewAsync(SkinEntry? previewOnly = null)
    {
        if (_disposing || _catalog == null) return;
        var selected = previewOnly ?? SelectedSkinEntry;
        int skin = selected?.SkinNum ?? _catalog.Skin;
        string model = _catalog.Model;
        var catalog = _catalog;
        string key = $"{catalog.Session}:{model}:{skin}";
        if (_previewKey == key) return;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();
        var token = _previewCancellation.Token;
        _previewKey = key;
        _poster.Image?.Dispose();
        _poster.Image = null;
        _posterCaption.Text = $"{(selected == null ? _clientSkins.GetValueOrDefault(skin)?.Name ?? model : GetSkinDisplayName(selected))} · 正在加载海报…";
        try
        {
            var resources = await _skinResources.GetCatalogAsync(model, token);
            if (token.IsCancellationRequested || IsDisposed || _catalog?.Session != catalog.Session) return;
            _clientSkins.Clear();
            foreach (var resource in resources) _clientSkins[resource.SkinNumber] = resource;
            FilterEntries();
            // During champion select this is a pending choice, not the game's active skin.
            if (previewOnly == null) SelectSkinInControls(_champSelect && !_inProgress ? selected : CurrentSkinEntry());
            if (!PosterInView) { _previewKey = ""; return; }
            var matching = _clientSkins.GetValueOrDefault(skin);
            var asset = matching == null ? null : await ReadPreviewAsync(key, matching, token);
            if (token.IsCancellationRequested || IsDisposed) return;
            if (!PosterInView) { _previewKey = ""; return; }
            if (asset is not { IsEmpty: false })
            {
                _previewKey = "";
                _posterCaption.Text = $"{(selected == null ? _clientSkins.GetValueOrDefault(skin)?.Name ?? model : GetSkinDisplayName(selected))} · 暂无此皮肤海报";
                return;
            }
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(asset.Content);
                using var source = Image.FromStream(stream);
                return new Bitmap(source);
            }, token);
            if (token.IsCancellationRequested || IsDisposed) { bitmap.Dispose(); return; }
            _poster.Image = bitmap;
            _posterCaption.Text = $"{(selected == null ? _clientSkins.GetValueOrDefault(skin)?.Name ?? model : GetSkinDisplayName(selected))} · 皮肤海报";
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!IsDisposed && !token.IsCancellationRequested)
            {
                _previewKey = "";
                _posterCaption.Text = "海报暂不可用，可重新读取英雄重试";
            }
        }
    }
}
