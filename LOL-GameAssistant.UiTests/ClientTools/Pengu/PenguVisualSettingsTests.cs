using LOL_GameAssistant.Infrastructure.Pengu;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class PenguVisualSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sc-visual-settings", Guid.NewGuid().ToString("N"));

    private PenguVisualSettingsService Service() => new(() => _root);

    [Fact]
    public void PersistsAllControlsAcrossInstancesAndChangesRevision()
    {
        Assert.True(Service().Read().Enabled);
        Assert.True(Service().Read().UnlockLockedSkins);
        var saved = Service().Save(new() { ShowBadges = false, ShowPlayerStats = false, ShowCounters = false, UnlockLockedSkins = false, HideNavigation = true, TierMode = "aram", WallpaperUrl = "https://images.example/test.png" });
        Assert.Equal(saved, Service().Read());
        Assert.NotEqual(saved.Revision, Service().Save(saved with { Enabled = false }).Revision);
        Assert.False(Service().Read().Enabled);
    }

    [Fact]
    public void WritesUnlockSwitchUnderTheKeyThePluginReads()
    {
        Service().Save(new() { UnlockLockedSkins = false });
        string json = File.ReadAllText(Path.Combine(_root, PenguPluginService.PluginId, "settings.json"));
        Assert.Contains("\"unlockLockedSkins\": false", json);
        Assert.False(Service().Read().UnlockLockedSkins);
    }

    [Theory]
    [InlineData("file:///C:/secret.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://unsplash.com/photos/vernazza-coastal-village-in-italy-cYrMQA7a3Wc")]
    public void InvalidLinksLeaveSavedSettingsUnchanged(string url)
    {
        var saved = Service().Save(new());
        Assert.Throws<InvalidOperationException>(() => Service().Save(saved with { WallpaperUrl = url }));
        Assert.Equal(saved, Service().Read());
    }

    [Fact]
    public void CopiesLocalImageAndRetainsItAfterSourceRemoved()
    {
        Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "source.bmp");
        using (var image = new Bitmap(16, 12))
        using (var output = File.Create(source))
        {
            using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.CornflowerBlue);
            image.Save(output, System.Drawing.Imaging.ImageFormat.Bmp);
        }
        var settings = Service().ImportWallpaper(source, new());
        Service().Save(settings);
        File.Delete(source);
        var restored = Service().Read();
        Assert.Equal(settings.WallpaperUrl, restored.WallpaperUrl);
        Assert.StartsWith("https://plugins/lol-game-assistant-visuals/wallpaper-", restored.WallpaperUrl);
        Assert.EndsWith(".png", restored.WallpaperUrl);
        string asset = Path.Combine(_root, PenguPluginService.PluginId, new Uri(restored.WallpaperUrl).Segments.Last());
        // 临时目录加上内容哈希可能超过 GDI+ 的文件名长度限制，和壁纸加载器一样从流解码。
        using var stream = File.OpenRead(asset);
        using var result = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        Assert.Equal(System.Drawing.Imaging.ImageFormat.Png.Guid, result.RawFormat.Guid);
        Assert.Equal(new Size(16, 12), result.Size);
        Assert.Equal(Color.CornflowerBlue.ToArgb(), Assert.IsType<Bitmap>(result).GetPixel(8, 6).ToArgb());
    }

    public void Dispose()
    { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
