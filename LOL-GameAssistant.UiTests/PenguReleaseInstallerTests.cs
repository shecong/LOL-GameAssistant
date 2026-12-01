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

    private static byte[] Package(bool traversal = false)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            foreach (var (name, text) in new[] {
                ("PenguLoader/bin/core.dll", "MZfixture"),
                ("PenguLoader/loader/src-tauri/tauri.conf.json", "{\"package\":{\"version\":\"1.2.0\"}}"),
                ("PenguLoader/extensions/lol-game-assistant-visuals/index.js", "// fixture") })
            { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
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
        string settings = Path.Combine(directory, "bin", "config");
        File.WriteAllText(settings, "user config");
        Assert.Equal(directory, await installer.InstallAsync(release));
        Assert.Equal("user config", File.ReadAllText(settings));
        Assert.Equal(1, handler.Calls);
        File.WriteAllText(Path.Combine(directory, "bin", "core.dll"), "damaged");
        await Assert.ThrowsAsync<IOException>(() => installer.InstallAsync(Release(zip)));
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
        Assert.Equal(PenguGiteeReleases.AssetUrl(next.Tag, "SHA256SUMS.txt"), handler.CheckedUrl);
        handler.Stable = Release(zip, "0.9.0");
        Assert.Equal("visuals-v0.9.0", (await PenguGiteeReleases.GetLatestAsync(http, default)).Tag);
        handler.InvalidHash = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => PenguGiteeReleases.GetLatestAsync(http, default));
    }

    private sealed class ReleaseHandler(PenguGiteeRelease old, PenguGiteeRelease next, PenguGiteeRelease preview) : HttpMessageHandler
    {
        public PenguGiteeRelease Stable = next;
        public string? CheckedUrl;
        public bool InvalidHash;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.AbsoluteUri;
            string body;
            if (url.Contains("/api/v5/"))
            {
                body = JsonSerializer.Serialize(new[] { Entry(old), Entry(preview, prerelease: true), Entry(Stable),
                    Entry(Release(Package(), "3.0.0"), invalidUrl: true) });
            }
            else
            {
                CheckedUrl = url;
                body = InvalidHash ? "invalid" : $"{Stable.ArchiveSha256}  {Path.GetFileName(Stable.DownloadUrl)}";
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

    private sealed class Handler(byte[] bytes) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Url = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
}