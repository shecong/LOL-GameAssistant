using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Infrastructure.Pengu;
using System.Text.Json;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class PenguReleaseInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sc-gitee-tests", Guid.NewGuid().ToString("N"));

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static PenguGiteeRelease Release(byte[] zip, string version = "1.2.3")
    {
        string tag = "visuals-v" + version;
        return new(tag, PenguGiteeReleases.AssetUrl(tag, $"PenguLoader-sc-assistant-headless-v{version}-win-x64.zip"),
            $"{PenguGiteeReleases.ReleasePage}/tag/{tag}", Hash(zip));
    }

    private static PenguGiteeRelease PluginRelease(byte[] zip, string version = "1.3.0")
    {
        string tag = "visuals-v" + version;
        return new(tag, PenguGiteeReleases.AssetUrl(tag, $"lol-game-assistant-visuals-v{version}.zip"),
            $"{PenguGiteeReleases.ReleasePage}/tag/{tag}", Hash(zip));
    }

    private static PenguGiteeRelease WithPlugin(PenguGiteeRelease loader, PenguGiteeRelease plugin) => loader with
    {
        PluginVersion = plugin.Tag["visuals-v".Length..],
        PluginDownloadUrl = plugin.DownloadUrl,
        PluginArchiveSha256 = plugin.ArchiveSha256
    };

    private static void AddPlugin(ZipArchive zip, string prefix, string version, bool omitReadme = false)
    {
        void Add(string file, string contents)
        {
            using var writer = new StreamWriter(zip.CreateEntry($"{prefix}lol-game-assistant-visuals/{file}").Open());
            writer.Write(contents);
        }
        Add("index.js", $"const ROOT_ID = 'lol-game-assistant-visual-root'; // v{version}");
        Add("pengu.yml", $"id: lol-game-assistant-visuals\nversion: {version}");
        if (!omitReadme) Add("README.md", "Plugin fixture");
    }

    private static byte[] PluginPackage(string version = "1.3.0", bool omitReadme = false)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            AddPlugin(zip, "", version, omitReadme);
        return output.ToArray();
    }

    private static byte[] Package(bool traversal = false, bool includePlugin = true)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            foreach (var (name, text) in new[] {
                ("PenguLoader/bin/core.dll", "MZfixture"),
                ("PenguLoader/loader/src-tauri/tauri.conf.json", "{\"package\":{\"version\":\"1.2.0\"}}") })
            { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
            if (includePlugin) AddPlugin(zip, "PenguLoader/extensions/", "1.2.3");
            if (traversal) { using var writer = new StreamWriter(zip.CreateEntry("../escaped.txt").Open()); writer.Write("invalid"); }
        }
        return output.ToArray();
    }

    [Fact]
    public async Task DownloadsVersionedGiteePackageAndReusesItWithoutLosingSettings()
    {
        byte[] zip = Package();
        var handler = new Handler(zip);
        using var http = new HttpClient(handler);
        var installer = new PenguReleaseInstaller(_root, http);
        var release = Release(zip);
        string directory = await installer.InstallAsync(release);
        Assert.Equal(release.DownloadUrl, handler.Url);
        Assert.Equal(release.Tag, Directory.GetParent(directory)!.Name);
        Assert.Equal("MZfixture", File.ReadAllText(Path.Combine(directory, "bin", "core.dll")));
        Assert.Equal(Path.Combine(directory, "extensions", PenguPluginService.PluginId),
            PenguReleaseInstaller.GetPluginDirectory(directory, _root));
        string settings = Path.Combine(directory, "bin", "config");
        File.WriteAllText(settings, "user config");
        Assert.Equal(directory, await installer.InstallAsync(release));
        Assert.Equal("user config", File.ReadAllText(settings));
        Assert.Equal(1, handler.Calls);
        File.WriteAllText(Path.Combine(directory, "bin", "core.dll"), "damaged");
        await Assert.ThrowsAsync<IOException>(() => installer.InstallAsync(Release(zip)));
    }

    [Fact]
    public async Task InstallsPluginAndLoaderSeparatelyAndValidatesCachedPluginBeforeReuse()
    {
        byte[] loader = Package(includePlugin: false);
        byte[] plugin = PluginPackage();
        var release = WithPlugin(Release(loader), PluginRelease(plugin));
        var handler = new Handler(loader, plugin);
        using var http = new HttpClient(handler);
        var installer = new PenguReleaseInstaller(_root, http);

        string directory = await installer.InstallAsync(release);

        Assert.Equal(2, handler.Calls);
        Assert.Equal(release.PluginDownloadUrl, handler.Url);
        Assert.Equal(release.Tag, Directory.GetParent(directory)!.Name);
        string source = PenguReleaseInstaller.GetPluginDirectory(directory, _root);
        Assert.Equal("1.3.0", PenguPluginService.ValidateSource(source));
        Assert.Equal(directory, await installer.InstallAsync(release, currentLoader: directory));
        Assert.Equal(2, handler.Calls);

        File.AppendAllText(Path.Combine(source, "index.js"), "// tampered");
        Assert.Throws<InvalidDataException>(() => PenguReleaseInstaller.GetPluginDirectory(directory, _root));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(release, currentLoader: directory));
    }

    [Fact]
    public async Task UpgradesCombinedReleaseWithOnlyTheStandalonePluginDownload()
    {
        byte[] loader = Package();
        byte[] plugin = PluginPackage();
        var release = Release(loader);
        var handler = new Handler(loader, plugin);
        using var http = new HttpClient(handler);
        var installer = new PenguReleaseInstaller(_root, http);
        string directory = await installer.InstallAsync(release);
        string settings = Path.Combine(directory, "bin", "config");
        File.WriteAllText(settings, "user config");
        string legacy = PenguReleaseInstaller.GetPluginDirectory(directory, _root);
        var update = WithPlugin(release, PluginRelease(plugin));

        Assert.Equal(directory, await installer.InstallAsync(update, currentLoader: directory));

        Assert.Equal(2, handler.Calls);
        Assert.Equal(update.PluginDownloadUrl, handler.Url);
        Assert.Equal("user config", File.ReadAllText(settings));
        Assert.Equal("1.2.3", PenguPluginService.ValidateSource(legacy));
        string source = PenguReleaseInstaller.GetPluginDirectory(directory, _root);
        Assert.Equal("1.3.0", PenguPluginService.ValidateSource(source));
    }

    [Theory]
    [InlineData("1.3.0", false, true)]
    [InlineData("1.3.0", true, false)]
    [InlineData("1.3.1", false, false)]
    [InlineData("invalid", false, false)]
    public async Task InvalidPluginUpdatePreservesPreviousRelease(string manifestVersion, bool omitReadme, bool wrongHash)
    {
        byte[] loader = Package();
        byte[] plugin = PluginPackage(manifestVersion, omitReadme);
        var release = Release(loader);
        var update = WithPlugin(release, PluginRelease(plugin));
        if (wrongHash) update = update with { PluginArchiveSha256 = Hash(loader) };
        using var http = new HttpClient(new Handler(loader, plugin));
        var installer = new PenguReleaseInstaller(_root, http);
        string directory = await installer.InstallAsync(release);
        string legacy = PenguReleaseInstaller.GetPluginDirectory(directory, _root);

        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(update, currentLoader: directory));

        Assert.Equal(legacy, PenguReleaseInstaller.GetPluginDirectory(directory, _root));
        Assert.Equal("1.2.3", PenguPluginService.ValidateSource(legacy));
    }

    [Fact]
    public async Task RejectsChangedDownloadBeforeExtractingAnything()
    {
        using var http = new HttpClient(new Handler(Encoding.UTF8.GetBytes("<html>login</html>")));
        var installer = new PenguReleaseInstaller(_root, http);
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Release(Package())));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task RejectsTraversalAndCleansStagingDirectory()
    {
        byte[] zip = Package(traversal: true);
        using var http = new HttpClient(new Handler(zip));
        await Assert.ThrowsAsync<IOException>(() => new PenguReleaseInstaller(_root, http).InstallAsync(Release(zip)));
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task SelectsHighestCompatibleStableReleaseAndReadsItsPublishedHash()
    {
        byte[] zip = Package();
        var old = Release(zip, "0.4.5");
        var next = Release(zip, "0.8.1");
        var preview = Release(zip, "2.0.0");
        using var handler = new ReleaseHandler(old, next, preview);
        using var http = new HttpClient(handler);
        var actual = await PenguGiteeReleases.GetLatestAsync(http, default);
        Assert.Equal(next.Tag, actual.Tag);
        Assert.Equal(next.DownloadUrl, actual.DownloadUrl);
        Assert.Equal(next.ArchiveSha256.ToLowerInvariant(), actual.ArchiveSha256);
        Assert.Null(actual.PluginDownloadUrl);
        Assert.Equal(PenguGiteeReleases.AssetUrl(next.Tag, "SHA256SUMS.txt"), handler.CheckedUrl);
        handler.Stable = Release(zip, "0.9.0");
        Assert.Equal("visuals-v0.9.0", (await PenguGiteeReleases.GetLatestAsync(http, default)).Tag);
        handler.InvalidHash = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => PenguGiteeReleases.GetLatestAsync(http, default));
    }

    [Fact]
    public async Task DiscoversNewPluginWithoutChangingTheLatestLoaderRelease()
    {
        byte[] loader = Package();
        var stable = Release(loader);
        var plugin = PluginRelease(PluginPackage());
        using var handler = new ReleaseHandler(Release(loader, "1.0.0"), stable, Release(loader, "2.0.0")) { Plugin = plugin };
        using var http = new HttpClient(handler);

        var actual = await PenguGiteeReleases.GetLatestAsync(http, default);

        Assert.Equal(stable.Tag, actual.Tag);
        Assert.Equal(stable.DownloadUrl, actual.DownloadUrl);
        Assert.Equal(stable.ArchiveSha256.ToLowerInvariant(), actual.ArchiveSha256);
        Assert.Equal(plugin.ReleasePageUrl, actual.ReleasePageUrl);
        Assert.Equal("1.3.0", actual.PluginVersion);
        Assert.Equal(plugin.DownloadUrl, actual.PluginDownloadUrl);
        Assert.Equal(plugin.ArchiveSha256.ToLowerInvariant(), actual.PluginArchiveSha256);
        Assert.True(PenguGiteeReleases.IsUpdateAvailable(stable.Tag, "1.2.3", actual));
        Assert.False(PenguGiteeReleases.IsUpdateAvailable(stable.Tag, "1.3.0", actual));
        handler.Plugin = plugin with { ArchiveSha256 = "invalid" };
        await Assert.ThrowsAsync<InvalidDataException>(() => PenguGiteeReleases.GetLatestAsync(http, default));
    }

    private sealed class ReleaseHandler(PenguGiteeRelease old, PenguGiteeRelease next, PenguGiteeRelease preview) : HttpMessageHandler
    {
        public PenguGiteeRelease Stable = next;
        public PenguGiteeRelease? Plugin;
        public string? CheckedUrl;
        public bool InvalidHash;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.AbsoluteUri;
            string body;
            if (url.Contains("/api/v5/"))
            {
                var entries = new List<object> { Entry(old), Entry(preview, prerelease: true), Entry(Stable),
                    Entry(Release(Package(), "3.0.0"), invalidUrl: true) };
                if (Plugin != null) entries.Add(Entry(Plugin));
                body = JsonSerializer.Serialize(entries);
            }
            else
            {
                CheckedUrl = url;
                var asset = Plugin != null && url == PenguGiteeReleases.AssetUrl(Plugin.Tag, "SHA256SUMS.txt") ? Plugin : Stable;
                body = InvalidHash ? "invalid" : $"{asset.ArchiveSha256}  {Path.GetFileName(asset.DownloadUrl)}";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }

        private static object Entry(PenguGiteeRelease release, bool prerelease = false, bool invalidUrl = false) => new
        {
            tag_name = release.Tag,
            prerelease,
            assets = new[]
            {
                new { name = Path.GetFileName(release.DownloadUrl), browser_download_url = invalidUrl ? "https://example.test/file.zip" : release.DownloadUrl },
                new { name = "SHA256SUMS.txt", browser_download_url = PenguGiteeReleases.AssetUrl(release.Tag, "SHA256SUMS.txt") }
            }
        };
    }

    [Theory]
    [InlineData("[app]\nlow_spec_mode = 1\n[client]\nplugins_dir = unrelated")]
    [InlineData("[app]\nplugins_dir = old\nlow_spec_mode = 1\n[client]\nplugins_dir = unrelated")]
    public void SwitchingCorePreservesUserOptionsAndExistingPluginDirectory(string config)
    {
        Directory.CreateDirectory(_root);
        string file = Path.Combine(_root, "config");
        string plugins = Path.Combine(_root, "existing plugins");
        PenguLocalLoaderService.PreserveConfiguration(file, config, plugins);
        string actual = File.ReadAllText(file);
        Assert.Contains("low_spec_mode = 1", actual);
        Assert.Contains("plugins_dir = " + plugins, actual);
        Assert.Contains("[client]" + Environment.NewLine + "plugins_dir = unrelated", actual);
        Assert.DoesNotContain("plugins_dir = old", actual);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private sealed class Handler(byte[] bytes, byte[]? plugin = null) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Url = request.RequestUri!.ToString();
            byte[] payload = plugin != null && Url.Contains("/lol-game-assistant-visuals-v", StringComparison.Ordinal) ? plugin : bytes;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
        }
    }
}
