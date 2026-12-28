using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class WallpaperTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sc-wallpaper-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SavedWallpaperSurvivesSourceRemovalAndInvalidCacheFallsBack()
    {
        Directory.CreateDirectory(_directory);
        string settingsPath = Path.Combine(_directory, "settings.json");
        string sourcePath = Path.Combine(_directory, "source.png");
        var files = new WallpaperFiles(settingsPath);
        using (var source = new Bitmap(2700, 100))
            source.Save(sourcePath, System.Drawing.Imaging.ImageFormat.Png);

        string id;
        using (var stream = File.OpenRead(sourcePath))
        using (var normalized = WallpaperFiles.Decode(stream))
        {
            Assert.Equal(2560, normalized.Width);
            id = files.Save(normalized);
        }
        File.Delete(sourcePath);

        new LegacyApplicationSettingsStore(settingsPath).Update(settings =>
        {
            settings.WallpaperId = id;
            settings.WallpaperEnabled = true;
            settings.WallpaperName = "source.png";
            settings.WallpaperStrength = 50;
        });
        var restored = new LegacyApplicationSettingsStore(settingsPath).Load();
        Assert.True(restored.WallpaperEnabled);
        Assert.Equal("source.png", restored.WallpaperName);
        Assert.Equal(50, restored.WallpaperStrength);
        using (var bitmap = new WallpaperFiles(settingsPath).Load(restored.WallpaperId))
            Assert.Equal(2560, bitmap?.Width);

        string cacheFile = Directory.GetFiles(_directory, "*.png", SearchOption.AllDirectories).Single();
        File.WriteAllText(cacheFile, "invalid");
        Assert.Null(files.Load(id));
        files.Remove(id);
        Assert.False(File.Exists(cacheFile));
    }

    [Fact]
    public void WallpaperDrawsThroughTabbedLayoutsAndCards() => MatchListScrollingTests.OnUiThread(() =>
    {
        string previousMode = UiTheme.Mode;
        try
        {
            UiTheme.SetMode("Light");
            var files = new WallpaperFiles(Path.Combine(_directory, "settings.json"));
            using var poster = new Bitmap(280, 160);
            using (var graphics = Graphics.FromImage(poster))
            {
                graphics.Clear(Color.Blue);
                graphics.FillRectangle(Brushes.Red, 0, 0, 140, 160);
            }
            var settings = new AssistantSettings { WallpaperEnabled = true, WallpaperId = files.Save(poster), WallpaperStrength = 60 };
            using var window = new AntdUI.Window { ClientSize = new Size(340, 260), ShowInTaskbar = false };
            using var painter = new WallpaperPainter(files);
            var tabs = new AntdUI.Tabs { Dock = DockStyle.Fill };
            var first = new AntdUI.TabPage { Text = "First" };
            var second = new AntdUI.TabPage { Text = "Second" };
            window.Controls.Add(tabs);
            tabs.Pages.Add(first);
            tabs.Pages.Add(second);
            painter.Attach(window);
            painter.Apply(settings);
            var page = new UserControl { Dock = DockStyle.Fill, BackColor = Color.White };
            var viewport = new AntdUI.Panel { Dock = DockStyle.Fill, AutoScroll = true, Radius = 0, Padding = new Padding(12) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.White };
            page.Controls.Add(viewport);
            viewport.Controls.Add(layout);
            var card = new AntdUI.Panel { Back = Color.Lime, BorderWidth = 1, Size = new Size(60, 30) };
            layout.Controls.Add(card);
            second.Controls.Add(page);
            window.Show();
            tabs.SelectedIndex = 1;
            System.Windows.Forms.Application.DoEvents();

            Color left = Sample(layout, 30, 100);
            Color right = Sample(layout, layout.Width - 30, 100);
            Assert.True(left.R > left.B, left.ToString());
            Assert.True(right.B > right.R, right.ToString());
            Color leftViewport = Sample(viewport, 5, 100);
            Assert.True(leftViewport.R > leftViewport.B, leftViewport.ToString());
            Color cardBackdrop = Sample(card, 10, 10);
            Assert.True(cardBackdrop.R > cardBackdrop.B && cardBackdrop.R > cardBackdrop.G, cardBackdrop.ToString());

            UiTheme.SetMode("Dark");
            Assert.True(Sample(layout, 30, 100).G < left.G);
            settings.WallpaperEnabled = false;
            painter.Apply(settings);
            Assert.Equal(Color.White.ToArgb(), Sample(layout, 30, 100).ToArgb());
            Assert.Equal(Color.Lime, card.Back);
        }
        finally { UiTheme.SetMode(previousMode); }
    });

    [Fact]
    public void InputsNavigationAndButtonsShowWallpaperAndRestoreTheirTheme() => MatchListScrollingTests.OnUiThread(() =>
    {
        string previousMode = UiTheme.Mode;
        try
        {
            UiTheme.SetMode("Light");
            var files = new WallpaperFiles(Path.Combine(_directory, "settings.json"));
            using var poster = new Bitmap(80, 80);
            using (var graphics = Graphics.FromImage(poster)) graphics.Clear(Color.Purple);
            var settings = new AssistantSettings { WallpaperEnabled = true, WallpaperId = files.Save(poster), WallpaperStrength = 100 };
            using var window = new Form { ClientSize = new Size(280, 235), ShowInTaskbar = false };
            using var painter = new WallpaperPainter(files);
            var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown };
            var input = new AntdUI.Select { List = true, Width = 220, Height = 42, BackColor = Color.White };
            var button = new AntdUI.Button { Text = "Choose", Width = 220, Height = 42 };
            var navigation = new AntdUI.Segmented { Width = 220, Height = 42 };
            navigation.Items.Add(new AntdUI.SegmentedItem { Text = "Appearance" });
            navigation.SelectIndex = 0;
            var label = new AntdUI.Label { Text = "Wallpaper", Width = 220, Height = 42 };
            controls.Controls.AddRange([input, button, navigation, label]);
            window.Controls.Add(controls);
            UiTheme.Apply(window);
            painter.Attach(window);
            painter.Apply(settings);
            window.Show();

            foreach (var control in new Control[] { input, button, navigation, label })
                Assert.Equal(Color.Purple.ToArgb(), Sample(control, 180, 20).ToArgb());
            Assert.True(button.Ghost);

            UiTheme.SetMode("Dark");
            UiTheme.Apply(window);
            Assert.Equal(Color.Transparent, input.BackColor);
            Assert.Equal(Color.Transparent, navigation.BackActive);
            settings.WallpaperEnabled = false;
            painter.Apply(settings);
            Assert.Equal(UiTheme.Palette.SurfaceRaised, input.BackColor);
            Assert.False(button.Ghost);
            Assert.Null(navigation.BackActive);
        }
        finally { UiTheme.SetMode(previousMode); }
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void CustomHeadersSkinTilesAndTableSelectionShowWallpaper(string theme) => MatchListScrollingTests.OnUiThread(() =>
    {
        string previousMode = UiTheme.Mode;
        try
        {
            UiTheme.SetMode(theme);
            var files = new WallpaperFiles(Path.Combine(_directory, "settings.json"));
            using var poster = new Bitmap(80, 80);
            using (var graphics = Graphics.FromImage(poster)) graphics.Clear(Color.Purple);
            var settings = new AssistantSettings { WallpaperEnabled = true, WallpaperId = files.Save(poster), WallpaperStrength = 100 };
            using var window = new Form { ClientSize = new Size(590, 300), ShowInTaskbar = false };
            using var painter = new WallpaperPainter(files);
            var header = new MatchHistoryListHeader { Bounds = new(10, 10, 550, 32) };
            var hero = new FileSkinArtTile { Compact = true, Bounds = new(15, 55, 64, 78), Caption = "Hero" };
            var skin = new FileSkinArtTile { Bounds = new(85, 55, 190, 202), Caption = "Skin", Badge = "Hero" };
            var artwork = new Bitmap(30, 80);
            using (var graphics = Graphics.FromImage(artwork)) graphics.Clear(Color.Lime);
            skin.SetArtwork(artwork);
            var table = new AntdUI.Table
            {
                Bounds = new(290, 55, 260, 205), RowSelectedBg = Color.White, AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill
            };
            table.Columns.Add(new AntdUI.Column("Name", "Name"));
            table.DataSource = new[] { new { Name = "Selected entry" } };
            window.Controls.AddRange([header, hero, skin, table]);
            UiTheme.Apply(window);
            painter.Attach(window);
            painter.Apply(settings);
            window.Show();
            table.SelectedIndexs = [1];
            System.Windows.Forms.Application.DoEvents();

            Assert.Equal(Color.Purple.ToArgb(), Sample(header, 100, 6).ToArgb());
            Assert.Equal(Color.Purple.ToArgb(), Sample(hero, 6, 36).ToArgb());
            Assert.Equal(Color.Purple.ToArgb(), Sample(skin, 16, 86).ToArgb());
            Assert.Equal(Color.Lime.ToArgb(), Sample(skin, 95, 86).ToArgb());
            Assert.Equal(Color.Purple.ToArgb(), Sample(skin, 30, 22).ToArgb());
            Assert.Equal(Color.Purple.ToArgb(), Sample(table, 190, 15).ToArgb());
            using var tableBitmap = new Bitmap(table.Width, table.Height);
            table.DrawToBitmap(tableBitmap, new Rectangle(Point.Empty, tableBitmap.Size));
            Assert.Contains(Enumerable.Range(24, 52), y => tableBitmap.GetPixel(190, y).G is > 5 and < 45);
            Assert.Equal(new[] { 1 }, table.SelectedIndexs);

            using var track = new Bitmap(16, 30);
            using (var graphics = Graphics.FromImage(track))
                Assert.True(WallpaperPainter.DrawNonClientBackdrop(table, graphics, new Rectangle(Point.Empty, track.Size), window.PointToScreen(new(550, 60))));
            Assert.Equal(Color.Purple.ToArgb(), track.GetPixel(8, 15).ToArgb());

            settings.WallpaperEnabled = false;
            painter.Apply(settings);
            Assert.Equal(Color.White, table.RowSelectedBg);
            Assert.Equal(UiTheme.Palette.SurfaceRaised.ToArgb(), Sample(header, 100, 6).ToArgb());
            Assert.Equal(UiTheme.Palette.SurfaceRaised.ToArgb(), Sample(hero, 6, 36).ToArgb());
        }
        finally { UiTheme.SetMode(previousMode); }
    });

    [Fact]
    public void AppearancePageKeepsWallpaperCaptionCompactAndFieldsTransparent() => MatchListScrollingTests.OnUiThread(() =>
    {
        string previousMode = UiTheme.Mode;
        try
        {
            UiTheme.SetMode("Light");
            var files = new WallpaperFiles(Path.Combine(_directory, "settings.json"));
            using var poster = new Bitmap(80, 80);
            using (var graphics = Graphics.FromImage(poster)) graphics.Clear(Color.Purple);
            var config = new AssistantSettings
            {
                WallpaperEnabled = true, WallpaperId = files.Save(poster), WallpaperStrength = 75, WallpaperName = "阿狸 · 默认原画"
            };
            using var settings = new SettingForm(
                SecondPhaseRegressionTests.Service<IGameClientLauncher>((_, _) => null),
                SecondPhaseRegressionTests.Service<IApplicationSettingsStore>((_, _) => config),
                SecondPhaseRegressionTests.Service<ISettingsSecretProtector>((_, _) => null),
                SecondPhaseRegressionTests.Service<IClientFeatureService>((_, _) => null));
            const BindingFlags member = BindingFlags.Instance | BindingFlags.NonPublic;
            settings.Load -= (EventHandler)typeof(SettingForm).GetMethod("SettingForm_Load", member)!.CreateDelegate(typeof(EventHandler), settings);
            typeof(SettingForm).GetField("_config", member)!.SetValue(settings, config);
            var navigation = (AntdUI.Segmented)typeof(SettingForm).GetField("_settingsSegmented", member)!.GetValue(settings)!;
            using var host = new AntdUI.Window { ClientSize = new Size(1280, 740), ShowInTaskbar = false };
            using var painter = new WallpaperPainter(files);
            painter.Attach(host);
            settings.Dock = DockStyle.Fill;
            host.Controls.Add(settings);
            host.Show();
            navigation.SelectIndex = 2;
            painter.Apply(config);
            UiTheme.Apply(host);
            System.Windows.Forms.Application.DoEvents();

            var caption = (AntdUI.Label)typeof(SettingForm).GetField("_wallpaperName", member)!.GetValue(settings)!;
            Assert.True(caption.Visible);
            Assert.InRange(caption.Height, 1, 32 * caption.DeviceDpi / 96);
            Assert.Equal(Color.Transparent, navigation.BackColor);
            var theme = (AntdUI.Select)typeof(SettingForm).GetField("_themeMode", member)!.GetValue(settings)!;
            Assert.Equal(Color.Transparent, theme.BackColor);

        }
        finally { UiTheme.SetMode(previousMode); }
    });

    [Fact]
    public void SearchingForAChampionPreviewsOnlyLandscapeArtwork() => MatchListScrollingTests.OnUiThread(() =>
    {
        var catalog = SecondPhaseRegressionTests.Service<IChampionCatalog>((_, _) =>
            new ChampionReference[] { new(0, ""), new(99, "Lux"), new(103, "Ahri") });
        using var source = new Bitmap(360, 180);
        using var bytes = new MemoryStream();
        source.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        var skins = new ChampionSkinResource[]
        {
            new(0, "Lux", ["splash.jpg", "loading.jpg"]) { SplashPaths = ["splash.jpg"] },
            new(1, "Portrait only", ["loading.jpg"]),
            new(2, "Chroma", ["chroma.jpg"], IsChroma: true) { SplashPaths = ["chroma.jpg"] },
            new(3, "Alternate", ["alt.jpg"]) { SplashPaths = ["alt.jpg"] }
        };
        var requested = new List<string>();
        var service = SecondPhaseRegressionTests.Service<IChampionSkinResourceService>((method, args) => method.Name switch
        {
            nameof(IChampionSkinResourceService.GetModelAsync) => ReadModel((int)args[0]!),
            nameof(IChampionSkinResourceService.GetCatalogAsync) => Task.FromResult<IReadOnlyList<ChampionSkinResource>>(skins),
            nameof(IChampionSkinResourceService.GetPosterAsync) => ReadPoster((ChampionSkinResource)args[0]!),
            _ => throw new InvalidOperationException(method.Name)
        });
        Task<string?> ReadModel(int championId)
        {
            Assert.Equal(99, championId);
            return Task.FromResult<string?>("Lux");
        }

        Task<GameAsset?> ReadPoster(ChampionSkinResource skin)
        {
            requested.AddRange(skin.PosterPaths);
            return Task.FromResult<GameAsset?>(new(bytes.ToArray()));
        }

        var icons = SecondPhaseRegressionTests.Service<IGameAssetService>((method, args) =>
        {
            Assert.Equal(nameof(IGameAssetService.GetChampionIconAsync), method.Name);
            return Task.FromResult<GameAsset?>((int)args[0]! == 99 ? new(bytes.ToArray()) : null);
        });

        using var picker = new WallpaperPosterPickerForm(catalog, service, icons) { ShowInTaskbar = false };
        picker.Show();
        var layout = picker.Controls.OfType<TableLayoutPanel>().Single();
        var champions = Assert.Single(layout.Controls.OfType<FlowLayoutPanel>());
        var posters = Assert.Single(layout.Controls.OfType<AntdUI.Select>());
        var preview = Assert.Single(layout.Controls.OfType<AntdUI.Avatar>());
        var apply = Assert.Single(layout.Controls.OfType<AntdUI.Button>());
        var filters = Assert.IsType<TableLayoutPanel>(layout.GetControlFromPosition(0, 1));
        var search = Assert.IsType<AntdUI.Input>(filters.GetControlFromPosition(0, 0));
        var lane = Assert.IsType<AntdUI.Select>(filters.GetControlFromPosition(1, 0));
        Assert.Equal(0, lane.SelectedIndex);
        Assert.Equal(6, lane.Items.Count);
        Assert.True(search.Right <= lane.Left);
        Assert.True(champions.AutoScroll);
        Assert.Equal(champions.Top, preview.Top);
        Assert.True(champions.Right < preview.Left && preview.Width > champions.Width);
        var tiles = champions.Controls.OfType<FileSkinArtTile>().ToArray();
        Assert.Equal(new[] { "Lux", "Ahri" }, tiles.Select(tile => tile.Caption));
        SecondPhaseRegressionTests.PumpUntil(() => tiles[0].HasArtwork);
        Assert.False(tiles[1].HasArtwork);
        Assert.False(apply.Enabled);
        lane.SelectedIndex = 3; // Mid: Lux and Ahri.
        Assert.All(tiles, tile => Assert.True(tile.Visible));
        search.Text = "lux";
        var lux = Assert.Single(tiles, tile => tile.Visible);
        typeof(FileSkinArtTile).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(lux, [new KeyEventArgs(Keys.Enter)]);
        SecondPhaseRegressionTests.PumpUntil(() => picker.Poster != null);
        Assert.Equal(2, posters.Items.Count);
        Assert.Equal("splash.jpg", Assert.Single(requested));
        Assert.Equal(new Size(360, 180), picker.Poster!.Size);
        Assert.True(apply.Enabled);
        posters.SelectedIndex = 1;
        SecondPhaseRegressionTests.PumpUntil(() => picker.Poster != null && picker.PosterName == "Lux · Alternate");
        Assert.Equal(new[] { "splash.jpg", "alt.jpg" }, requested);

        search.Text = "lu";
        Assert.True(lux.Selected);
        var currentPoster = Assert.IsAssignableFrom<Image>(picker.Poster);
        lane.SelectedIndex = 5; // Support: still contains the selected Lux.
        Assert.True(lux.Selected);
        Assert.Same(currentPoster, picker.Poster);
        lane.SelectedIndex = 2; // Jungle: the search text is retained but Lux is excluded.
        Assert.Equal("lu", search.Text);
        Assert.DoesNotContain(tiles, tile => tile.Visible || tile.Selected);
        Assert.Null(picker.Poster);
        Assert.False(apply.Enabled);
        Assert.False(posters.Enabled);
        lane.SelectedIndex = 0;
        Assert.Same(lux, Assert.Single(tiles, tile => tile.Visible));
        search.Text = "no matching champion";
        Assert.DoesNotContain(tiles, tile => tile.Visible || tile.Selected);
        Assert.Null(picker.Poster);
        Assert.False(apply.Enabled);
        Assert.False(posters.Enabled);
    });

    private static Color Sample(Control control, int x, int y)
    {
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap.GetPixel(x, y);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
