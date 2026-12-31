using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.GameData;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class OcrResourceRegressionTests
{
    [Fact]
    public async Task NoManifestKeepsModelsAndDoesNotDownload()
    {
        using var fixture = new Models();
        File.Delete(fixture.Manifest);
        Assert.False(UpdatePackageService.HasOcrManifest(fixture.Root));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Repair());
        Assert.Empty(fixture.Handler.Requests);
        fixture.AssertIntact();
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("wrong-version")]
    [InlineData("incomplete")]
    public async Task UnusableManifestsCannotOfferModelRepair(string mode)
    {
        using var fixture = new Models();
        Assert.True(UpdatePackageService.HasOcrManifest(fixture.Root));
        string manifest = File.ReadAllText(fixture.Manifest);
        File.WriteAllText(fixture.Manifest, mode switch
        {
            "wrong-version" => manifest.Replace($"/{OcrModelFiles.Version}/", "/0.0.1/"),
            "incomplete" => manifest[..manifest.IndexOf('\n')],
            _ => "bad"
        });
        Assert.False(UpdatePackageService.HasOcrManifest(fixture.Root));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Repair());
        Assert.Empty(fixture.Handler.Requests);
        fixture.AssertIntact();
    }

    [Theory]
    [InlineData("applying")]
    [InlineData("starting")]
    [InlineData("recovery_failed")]
    [InlineData("invalid")]
    [InlineData(null)]
    public async Task InterruptedUpdateWithoutMarkerBlocksRepair(string? state)
    {
        using var fixture = new Models();
        string orphan = Path.Combine(fixture.UpdateRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(orphan);
        if (state != null) File.WriteAllText(Path.Combine(orphan, "state.txt"), state);
        else File.WriteAllText(Path.Combine(orphan, "rollback.tsv"), "transaction");
        File.Delete(fixture.Detector);
        await Assert.ThrowsAsync<IOException>(() => fixture.Repair());
        Assert.Empty(fixture.Handler.Requests);
        Assert.False(File.Exists(fixture.Detector));
        Assert.NotEmpty(Directory.GetFiles(orphan));
    }

    [Fact]
    public async Task ActiveMarkerAppearingDuringDownloadPreventsCommit()
    {
        using var fixture = new Models();
        File.WriteAllText(fixture.Detector, "broken");
        var marker = Path.Combine(fixture.UpdateRoot, UpdateRecovery.Marker);
        string token = Guid.NewGuid().ToString("N");
        fixture.Handler.BeforePackage = () => File.WriteAllText(marker, token);
        await Assert.ThrowsAsync<IOException>(() => fixture.Repair());
        Assert.Equal(token, File.ReadAllText(marker));
        Assert.Equal("broken", File.ReadAllText(fixture.Detector));
    }

    [Fact]
    public async Task ManifestChangeDuringDownloadPreventsCommit()
    {
        using var fixture = new Models();
        File.WriteAllText(fixture.Detector, "broken");
        fixture.Handler.BeforePackage = () => File.WriteAllText(fixture.Manifest,
            File.ReadAllText(fixture.Manifest).Replace(Models.Digest("det.onnx"u8.ToArray()), new string('1', 64)));
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Repair());
        Assert.Equal("broken", File.ReadAllText(fixture.Detector));
    }

    [Fact]
    public async Task DirectoryLockPreventsWritesUntilReleased()
    {
        using var fixture = new Models();
        Directory.CreateDirectory(fixture.UpdateRoot);
        File.Delete(fixture.Detector);
        using (UpdateRecovery.Lock(fixture.UpdateRoot))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => fixture.Repair());
            Assert.False(File.Exists(fixture.Detector));
        }
        Assert.True(await fixture.Repair());
        fixture.AssertIntact();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaterLockedFileDoesNotLeavePartialRepair(bool missing)
    {
        using var fixture = new Models();
        if (missing) File.Delete(fixture.Detector);
        else File.WriteAllText(fixture.Detector, "original");
        File.WriteAllText(fixture.Recognition, "broken");
        using (File.Open(fixture.Recognition, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? failure = await Record.ExceptionAsync(() => fixture.Repair());
            Assert.True(failure is IOException or UnauthorizedAccessException);
            if (missing) Assert.False(File.Exists(fixture.Detector));
            else Assert.Equal("original", File.ReadAllText(fixture.Detector));
            Assert.Equal("broken", File.ReadAllText(fixture.Recognition));
        }
        Assert.True(await fixture.Repair());
        fixture.AssertIntact();
    }

    [Theory]
    [InlineData("安装版")]
    [InlineData("便携版")]
    public async Task OnlyCurrentVersionRootCanBeRepaired(string channel)
    {
        using var fixture = new Models(channel);
        using var other = new Models("另一份");
        if (channel == "安装版")
            File.WriteAllText(Path.Combine(fixture.Root, "update-source.json"), """{"serverBaseUrl":"https://updates.example.invalid/assistant/"}""");
        File.WriteAllText(other.Detector, "other");
        string old = Path.Combine(fixture.Root, "Resources", "OCR", "0.0.1", "det.onnx");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllText(old, "old");
        File.Delete(fixture.Detector);
        Assert.True(await fixture.Repair());
        fixture.AssertIntact();
        Assert.Equal("old", File.ReadAllText(old));
        Assert.Equal("other", File.ReadAllText(other.Detector));
        Assert.False(await fixture.Repair());
        Assert.Equal(2, fixture.Handler.Requests.Count);
        Assert.All(fixture.Handler.Requests, uri => Assert.Equal(channel == "安装版" ? "updates.example.invalid" : "github.com", uri.Host));
    }

    private sealed class Models : IDisposable
    {
        private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "sc-ocr-" + Guid.NewGuid().ToString("N"));
        private readonly HttpClient _client;
        public string Root { get; }
        public string Manifest => Path.Combine(Root, "update-files.txt");
        public string UpdateRoot => Path.Combine(Root, ".update");
        public string DirectoryPath => Path.Combine(Root, "Resources", "OCR", OcrModelFiles.Version);
        public string Detector => Path.Combine(DirectoryPath, "det.onnx");
        public string Recognition => Path.Combine(DirectoryPath, "rec.onnx");
        public ModelHandler Handler { get; }

        public Models(string channel = "安装版")
        {
            Root = Path.Combine(_sandbox, channel + " 目录");
            Directory.CreateDirectory(DirectoryPath);
            using var buffer = new MemoryStream();
            var list = new StringBuilder();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                foreach (string name in OcrModelFiles.FileNames)
                {
                    string relative = $"Resources/OCR/{OcrModelFiles.Version}/{name}";
                    byte[] data = Encoding.UTF8.GetBytes(name);
                    File.WriteAllBytes(Path.Combine(Root, relative), data);
                    list.Append(Digest(data)).Append('\t').Append(relative).Append('\n');
                    using var output = archive.CreateEntry(relative).Open();
                    output.Write(data);
                }
            }
            File.WriteAllText(Manifest, list.ToString());
            byte[] package = buffer.ToArray();
            string platform = UpdatePlatform.Current;
            var manifest = new UpdateManifest(1, AppVersion.Current.ToString(3), platform,
                UpdatePlatform.Package(platform), 4096, new string('a', 64), "sc助手.exe")
            {
                Ocr = new($"LOL-GameAssistant-{platform}-ocr-{OcrModelFiles.Version}.zip",
                    package.Length, Digest(package), OcrModelFiles.Version)
            };
            Handler = new ModelHandler(manifest, package);
            _client = new HttpClient(Handler);
        }

        public static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
        public Task<bool> Repair() => new UpdatePackageService(_client, Root).RepairOcrModelsAsync(null, default);
        public void AssertIntact()
        {
            foreach (string name in OcrModelFiles.FileNames)
                Assert.Equal(name, File.ReadAllText(Path.Combine(DirectoryPath, name)));
        }
        public void Dispose()
        {
            _client.Dispose();
            Directory.Delete(_sandbox, true);
        }
    }

    private sealed class ModelHandler(UpdateManifest manifest, byte[] package) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public Action? BeforePackage { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(JsonSerializer.Serialize(manifest)) });
            Assert.EndsWith(manifest.Ocr!.Package, request.RequestUri.AbsolutePath);
            BeforePackage?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(package) });
        }
    }
}
