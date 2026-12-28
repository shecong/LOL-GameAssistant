using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class FileSkinDownloadUiTests
{
    [Fact]
    public void ImportActionsStayInsideSectionAfterResizeAndReopen() => MatchListScrollingTests.OnUiThread(() =>
    {
        string previous = UiTheme.Mode;
        try
        {
            UiTheme.SetMode("Dark");
            using var host = new Form { ClientSize = new(1150, 660), ShowInTaskbar = false, Opacity = 0 };
            var page = new FileSkinDownloadControl(new PendingFiles());
            host.Controls.Add(page);
            host.Show();
            UiTheme.Apply(page);
            var section = Find<TableLayoutPanel>(page, "FileSkinDownloadSection");
            var import = Find<AntdUI.Button>(page, "FileSkinImportResources");
            var update = Find<AntdUI.Label>(page, "FileSkinResourceUpdate");
            var status = Find<AntdUI.Label>(page, "FileSkinStatus");
            string? output = Environment.GetEnvironmentVariable("IMPORT_SHOTS");
            foreach (int width in new[] { 1150, 420, 680, 1143, 510, 1150 })
            {
                page.Visible = false;
                host.ClientSize = new Size(width, 660);
                page.Visible = true;
                status.Text = width == 420 ? "等待更新" : "";
                update.Text = width == 680 ? new string('测', 240) : "可更新：26.1212.223 → 26.1205.2 · 游戏 16.23.1";
                System.Windows.Forms.Application.DoEvents();
                if (!string.IsNullOrEmpty(output))
                {
                    using var bitmap = new Bitmap(page.Width, page.Height);
                    page.DrawToBitmap(bitmap, page.ClientRectangle);
                    bitmap.Save(Path.Combine(output, $"import-{width}.png"));
                }
                Assert.True(import.Visible && import.Enabled);
                foreach (Control button in import.Parent!.Controls)
                {
                    var bounds = section.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
                    Assert.True(import.Parent.ClientRectangle.Contains(button.Bounds) &&
                        section.ClientRectangle.Contains(bounds) && bounds.Top >= update.Bottom,
                        $"{width}: {button.Name} {bounds}, section={section.ClientSize}, update={update.Bounds}, row={import.Parent.Bounds}");
                }
            }
        }
        finally { UiTheme.SetMode(previous); }
    });

    [Fact]
    public void GenerationDetailsSeparateSkinsAndChromasAndShowOutputDirectory() => MatchListScrollingTests.OnUiThread(() =>
    {
        string previous = UiTheme.Mode;
        try
        {
            UiTheme.SetMode("Dark");
            using var page = new FileSkinDownloadControl(new PendingFiles());
            using var host = new Form { ClientSize = new(1250, 1000), ShowInTaskbar = false };
            host.Controls.Add(page);
            host.Show();
            UiTheme.Apply(page);
            var progress = new SkinPackGenerationProgress
            {
                Stage = "running", Champion = "Ahri", OutputDirectory = SkinPackTooling.LocalPacksDirectory,
                ChampionsCompleted = 143, ChampionsTotal = 170,
                SkinTotal = 2000, SkinGenerated = 450, SkinExisting = 1100, SkinSkipped = 10, SkinFailed = 2,
                ChromaTotal = 6000, ChromaGenerated = 850, ChromaExisting = 3500, ChromaSkipped = 25, ChromaFailed = 5
            };
            page.ShowGenerationProgress(progress);
            System.Windows.Forms.Application.DoEvents();
            string skins = Find<AntdUI.Label>(page, "FileSkinGenerationSkinSummary").Text!;
            string chromas = Find<AntdUI.Label>(page, "FileSkinGenerationChromaSummary").Text!;
            Assert.Contains(1550.ToString("N0"), skins);
            Assert.Contains(4350.ToString("N0"), chromas);
            Assert.Contains("新生成 450", skins);
            Assert.Contains("新生成 850", chromas);
            Assert.Contains("失败 2", skins);
            Assert.Contains("失败 5", chromas);
            Assert.Equal(progress.OutputDirectory, Find<AntdUI.Input>(page, "FileSkinPackLocationValue").Text);
            Assert.True(Find<AntdUI.Button>(page, "FileSkinPackLocationCopy").Enabled);
            Assert.Equal((float)5942 / 8000, Find<AntdUI.Progress>(page, "FileSkinTaskProgress").Value);
            using var bitmap = new Bitmap(host.Width, host.Height);
            host.DrawToBitmap(bitmap, new Rectangle(Point.Empty, host.Size));
            bitmap.Save(Path.Combine(AppContext.BaseDirectory, "file-skin-generation-details.png"));
        }
        finally { UiTheme.SetMode(previous); }
    });

    [Fact]
    public void GenerationProtocolRejectsInvalidCountsAndAcceptsIndependentOutcomes()
    {
        var value = SkinPackGenerationProgress.Parse(SkinPackGenerationProgress.Prefix +
            "{\"stage\":\"completed\",\"skinTotal\":5,\"skinGenerated\":1,\"skinExisting\":2,\"skinSkipped\":1,\"skinFailed\":1,\"chromaTotal\":2,\"chromaExisting\":2}");
        Assert.NotNull(value);
        Assert.Equal(7, value.Processed);
        Assert.Equal(5, value.SkinsProcessed);
        Assert.Equal(2, value.ChromasProcessed);
        Assert.Null(SkinPackGenerationProgress.Parse("[1/170] Ahri"));
        Assert.Null(SkinPackGenerationProgress.Parse(SkinPackGenerationProgress.Prefix + "{broken"));
        Assert.Null(SkinPackGenerationProgress.Parse(SkinPackGenerationProgress.Prefix + "{\"skinGenerated\":-1}"));
        Assert.Null(SkinPackGenerationProgress.Parse(SkinPackGenerationProgress.Prefix + "{\"skinTotal\":1,\"skinExisting\":2}"));
    }

    [Theory]
    [InlineData("Dark", 1510, 815)]
    [InlineData("Light", 1100, 820)]
    public void DownloadShowsTotalsAndPercentAndCanCancelAndRestart(string theme, int width, int height) => MatchListScrollingTests.OnUiThread(() =>
            {
                string previous = UiTheme.Mode;
                try
                {
                    UiTheme.SetMode(theme);
                    var files = new PendingFiles();
                    var updates = Service<IUpdateReleaseService>((_, _) => Task.FromResult<UpdateRelease?>(null));
                    using var page = new DownloadCenterForm(updates, files,
                        Service<IPenguLocalLoaderService>((_, _) => throw new InvalidOperationException()),
                        Service<IPenguPluginService>((_, _) => throw new InvalidOperationException()),
                        Service<IClientFeatureService>((_, _) => throw new InvalidOperationException()), () => { });
                    using var host = new Form { FormBorderStyle = FormBorderStyle.None, ClientSize = new(width, height), ShowInTaskbar = false };
                    host.Controls.Add(page);
                    host.Show();
                    UiTheme.Apply(page);
                    Find<AntdUI.Button>(page, "DownloadCategoryFileSkins").PerformClick();
                    var sidebar = Find<AntdUI.Panel>(page, "DownloadCategories");
                    var details = Find<AntdUI.Panel>(page, "DownloadDetails");
                    Assert.True(sidebar.Right < details.Left);
                    var download = Find<AntdUI.Button>(page, "FileSkinDownloadResources");
                    PumpUntil(() => download.Enabled);
                    var import = Find<AntdUI.Button>(page, "FileSkinImportResources");
                    void VerifyActions()
                    {
                        var section = Find<TableLayoutPanel>(page, "FileSkinDownloadSection");
                        Assert.True(import.Visible);
                        Assert.True(section.ClientRectangle.Contains(import.Parent!.Bounds));
                        Assert.True(import.Parent.ClientRectangle.Contains(import.Bounds));
                        var center = import.PointToScreen(new Point(import.Width / 2, import.Height / 2));
                        Assert.True(details.ClientRectangle.Contains(details.PointToClient(center)));
                    }
                    VerifyActions();
                    Assert.False(Find<AntdUI.Progress>(page, "FileSkinResourceProgressBar").Visible);
                    Assert.False(Find<AntdUI.Progress>(page, "FileSkinTaskProgress").Visible);
                    download.PerformClick();
                    var label = Find<AntdUI.Label>(page, "FileSkinResourceProgressText");
                    var bar = Find<AntdUI.Progress>(page, "FileSkinResourceProgressBar");
                    PumpUntil(() => label.Text?.Contains("12.5 / 200.0 MB") == true);
                    Assert.Contains("%", label.Text);
                    Assert.Equal(0.0625f, bar.Value);
                    var downloadSection = Find<TableLayoutPanel>(page, "FileSkinDownloadSection");
                    Assert.True(downloadSection.Height < 300, "Hidden status rows should not leave a large empty card.");
                    Assert.Equal("取消下载", download.Text); Assert.True(download.Enabled);
                    Assert.False(Find<AntdUI.Button>(page, "FileSkinImportResources").Enabled);
                    Assert.False(Find<AntdUI.Select>(page, "FileSkinResourceSource").Enabled);
                    Assert.True(label.Visible); Assert.True(label.Parent!.ClientRectangle.Contains(label.Bounds));
                    Assert.True(page.ClientRectangle.Contains(page.PointToClient(bar.PointToScreen(new Point(bar.Width / 2, bar.Height / 2)))));
                    Find<AntdUI.Button>(page, "DownloadCategoryApp").PerformClick();
                    Assert.False(download.Visible);
                    Find<AntdUI.Button>(page, "DownloadCategoryFileSkins").PerformClick();
                    Assert.Equal("取消下载", download.Text);
                    VerifyActions();
                    using (var bitmap = new Bitmap(host.Width, host.Height))
                    {
                        host.DrawToBitmap(bitmap, new Rectangle(Point.Empty, host.Size));
                        bitmap.Save(Path.Combine(AppContext.BaseDirectory, "file-skin-progress-" + theme + ".png"));
                    }
                    download.PerformClick();
                    PumpUntil(() => files.Cancelled == 1 && download.Text == "下载资源");
                    string cancelled = Find<AntdUI.Label>(page, "FileSkinStatus").Text ?? "";
                    Assert.Contains("已取消", cancelled); Assert.Contains("断点", cancelled);
                    files.LastProgress!.Report(new(200 * 1048576L, 200 * 1048576L));
                    System.Windows.Forms.Application.DoEvents();
                    Assert.Equal(cancelled, Find<AntdUI.Label>(page, "FileSkinStatus").Text);
                    Assert.Equal(0.0625f, bar.Value);
                    download.PerformClick();
                    PumpUntil(() => files.Downloads == 2 && download.Text == "取消下载");
                    download.PerformClick();
                    PumpUntil(() => files.Cancelled == 2 && download.Text == "下载资源");

                    host.ClientSize = new Size(780, 530);
                    System.Windows.Forms.Application.DoEvents();
                    Assert.True(sidebar.Right < details.Left);
                    Assert.True(download.Visible);
                    VerifyActions();
                    Assert.True(import.Enabled);
                    Assert.True(details.ClientRectangle.Contains(details.PointToClient(download.PointToScreen(
                        new Point(download.Width / 2, download.Height / 2)))));
                    foreach (string name in new[] { "FileSkinDownloadResources", "FileSkinImportResources", "FileSkinCheckResourceUpdates", "FileSkinGeneratePacks", "FileSkinCleanupHistory", "FileSkinUninstall" })
                    {
                        var button = Find<AntdUI.Button>(page, name);
                        Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds), $"{name} should wrap inside its section.");
                    }
                }
                finally { UiTheme.SetMode(previous); }
            });

    [Fact]
    public void DraftFollowsLoadSwapAndReopenButDoesNotOverrideManualSearch() => MatchListScrollingTests.OnUiThread(() =>
    {
        var files = new PendingFiles { Catalog = [new PendingFiles().Catalog[0],
            new() { ChampionKey = "Vayne", ChampionId = 67, SkinId = 67011, SkinNum = 11, SkinName = "Vayne", FileName = "skin/67011" }] };
        using var page = new FileSkinBrowserForm(files,
            Service<ISkinEngineCoordinator>((method, _) => method.ReturnType == typeof(bool) ? false : null),
            Service<IApplicationSettingsStore>((method, _) => method.Name == "Load" ? new AssistantSettings() : null),
            new Preferences(), new Artwork(), () => false) { DraftChampionId = 67 };
        using var host = new Form { ClientSize = new(1510, 815), ShowInTaskbar = false };
        host.Controls.Add(page);
        host.Show();
        PumpUntil(() => page.Controls.Find("FileSkinCard_67011", true).Length == 1);
        Assert.True(Find<FileSkinArtTile>(page, "FileHero_Vayne").Selected);
        var search = Find<AntdUI.Input>(page, "FileSkinSearch");
        search.Text = "manual";
        page.DraftChampionId = 67;
        Assert.Equal("manual", search.Text);
        page.DraftChampionId = 1;
        Assert.True(Find<FileSkinArtTile>(page, "FileHero_Annie").Selected);
        Assert.Equal("", search.Text);
        page.Hide();
        page.DraftChampionId = 67;
        page.Show();
        Assert.True(Find<FileSkinArtTile>(page, "FileHero_Vayne").Selected);
        page.DraftChampionId = 0;
        Assert.True(Find<FileSkinArtTile>(page, "FileHero_Vayne").Selected);
    });

    [Fact]
    public void MovingDownloadsOutOfTheSkinBrowserKeepsGalleryLayoutResponsive() => MatchListScrollingTests.OnUiThread(() =>
    {
        var files = new PendingFiles();
        using var page = new FileSkinBrowserForm(files,
            Service<ISkinEngineCoordinator>((method, _) => method.ReturnType == typeof(bool) ? false : null),
            Service<IApplicationSettingsStore>((method, _) => method.Name == "Load" ? new AssistantSettings() : null),
            new Preferences(), new Artwork(), () => false);
        using var host = new Form { ClientSize = new(1510, 815), ShowInTaskbar = false };
        host.Controls.Add(page);
        host.Show();
        var cards = Find<FlowLayoutPanel>(page, "FileSkinCards");
        PumpUntil(() => cards.Controls.Count == files.Catalog.Count);
        var sidebar = Find<Panel>(page, "FileSkinSidebar");
        Assert.Contains(Find<AntdUI.Input>(page, "FileSkinSearch"), sidebar.Controls.Find("FileSkinSearch", true));
        Assert.Empty(page.Controls.Find("FileSkinDownloadResources", true));
        var gallery = Find<Panel>(page, "FileSkinGallery");
        Rectangle galleryBounds = gallery.Bounds;
        var tools = Find<TableLayoutPanel>(page, "FileSkinResourceTools");
        Assert.False(tools.Visible);
        Find<AntdUI.Button>(page, "FileSkinResourceToggle").PerformClick();
        Assert.True(tools.Visible);
        Assert.Equal(galleryBounds, gallery.Bounds);
        Assert.True(cards.Top < 50);
        var firstRow = cards.Controls.OfType<FileSkinArtTile>().Where(tile => tile.Top == cards.Controls[0].Top).ToArray();
        Assert.Equal(4, firstRow.Length);
        var tile = Find<FileSkinArtTile>(page, "FileSkinCard_1001");
        Assert.Equal(SkinQuality.Standard, tile.Quality);
        Assert.Equal(SkinQualityStyle.Label(tile.Quality), tile.AccessibleDescription);
        Assert.All(firstRow, tile => Assert.True(tile.ArtworkBounds.Height > 100 && tile.ArtworkBounds.Width >= 260));

        host.ClientSize = new Size(780, 530);
        System.Windows.Forms.Application.DoEvents();
        var narrowRow = cards.Controls.OfType<FileSkinArtTile>().Where(tile => tile.Top == cards.Controls[0].Top).ToArray();
        Assert.Equal(2, narrowRow.Length);
        Assert.All(narrowRow, tile => Assert.True(tile.Right <= cards.ClientSize.Width));
        Assert.True(sidebar.VerticalScroll.Visible);
    });

    [Theory]
    [InlineData(960, 240)]
    [InlineData(240, 960)]
    public void SkinArtworkKeepsAllFourEdgesVisible(int width, int height) => MatchListScrollingTests.OnUiThread(() =>
            {
                using var tile = new FileSkinArtTile { Size = new(200, 220), Caption = "完整原画", Badge = "安妮" };
                tile.SetArtwork(EdgeImage(width, height));
                using var bitmap = new Bitmap(tile.Width, tile.Height); tile.DrawToBitmap(bitmap, tile.ClientRectangle);
                var colors = EdgeColors().Select(c => c.ToArgb()).ToHashSet();
                var artwork = tile.ArtworkBounds;
                for (int y = artwork.Top; y < artwork.Bottom; y++)
                    for (int x = artwork.Left; x < artwork.Right; x++) colors.Remove(bitmap.GetPixel(x, y).ToArgb());
                Assert.Empty(colors);
            });

    private static T Find<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();

    private static Color[] EdgeColors() => [Color.FromArgb(250, 5, 150), Color.FromArgb(5, 250, 150), Color.FromArgb(150, 5, 250), Color.FromArgb(250, 150, 5)];

    private static Bitmap EdgeImage(int width, int height)
    {
        var image = new Bitmap(width, height); using var g = Graphics.FromImage(image); g.Clear(Color.FromArgb(50, 70, 100));
        var colors = EdgeColors();
        using var left = new SolidBrush(colors[0]); using var right = new SolidBrush(colors[1]);
        using var top = new SolidBrush(colors[2]); using var bottom = new SolidBrush(colors[3]);
        g.FillRectangle(left, 0, 0, width / 4, height); g.FillRectangle(right, width * 3 / 4, 0, width / 4, height);
        g.FillRectangle(top, width / 4, 0, width / 2, height / 4);
        g.FillRectangle(bottom, width / 4, height * 3 / 4, width / 2, height / 4);
        return image;
    }

    private sealed class Artwork : IFileSkinArtworkService
    {
        public Task<GameAsset?> GetChampionAsync(CslolSkinEntry entry, CancellationToken token) => Task.FromResult<GameAsset?>(null);

        public Task<GameAsset?> GetSkinAsync(CslolSkinEntry entry, CancellationToken token)
        {
            string? folder = Environment.GetEnvironmentVariable("FILE_SKIN_CAPTURE_ART");
            if (folder != null && File.Exists(Path.Combine(folder, entry.SkinId + ".jpg")))
                return Task.FromResult<GameAsset?>(new(File.ReadAllBytes(Path.Combine(folder, entry.SkinId + ".jpg"))));
            using var image = EdgeImage(960, 540); using var stream = new MemoryStream(); image.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            return Task.FromResult<GameAsset?>(new(stream.ToArray()));
        }
    }

    private sealed class Preferences : IFileSkinPreferencesStore
    {
        public FileSkinPreferences Load() => new();

        public void Save(FileSkinPreferences value)
        { }
    }

    private sealed class PendingFiles : ICslolSkinService, IFileSkinResourceInstaller
    {
        public bool IsAvailable => true;
        public bool IsRunning => false;
        public int Downloads, Cancelled;
        public IProgress<FileSkinResourceDownloadProgress>? LastProgress;

        public event Action<string>? StatusChanged;

        public IReadOnlyList<CslolSkinEntry> Catalog { get; init; } = new[] { 1001, 1002, 1003, 1008, 1010, 1011 }.Select(id => new CslolSkinEntry
        { ChampionKey = "Annie", ChampionId = 1, SkinId = id, SkinNum = id % 1000, SkinName = "Annie Skin " + id, FileName = "skin/" + id }).ToArray();

        public Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogAsync(CancellationToken token = default) => Task.FromResult(Catalog);

        public Task<CslolApplyResult> ApplyAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries, bool ignoreConflict = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CslolApplyResult> StopAsync() => Task.FromResult(new CslolApplyResult { Ok = true });

        public Task ImportResourcesAsync(string archive, CancellationToken token = default) => throw new NotSupportedException();

        public Task<FileSkinResourceUpdate?> CheckForUpdatesAsync(CancellationToken token = default) => Task.FromResult<FileSkinResourceUpdate?>(
            new(new("26.1116.1", "", new string('a', 64), ["https://server.test/resource.zip"], 200 * 1048576L), "26.1109", true, true, "已检查在线资源版本"));

        public async Task DownloadResourcesAsync(CancellationToken token = default, bool preferGitHub = false, IProgress<FileSkinResourceDownloadProgress>? progress = null)
        {
            Downloads++; LastProgress = progress; progress?.Report(new(13107200, 200 * 1048576L));
            StatusChanged?.Invoke("正在下载资源");
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { Cancelled++; throw; }
        }
    }
}
