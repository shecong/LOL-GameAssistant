using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.GameData;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class UpdatePackageServiceTests
{
    [Fact]
    public async Task CompletedDownloadIsRestoredByNewServiceWithoutAnyNetworkRequests()
    {
        using var fixture = new PackageFixture();
        var first = await fixture.Service.PrepareAsync(fixture.Release, null, default);
        File.WriteAllText(first.JobPath, "stale process identity", Encoding.Unicode);
        var restored = await fixture.CreateService().TryRestoreAsync(fixture.Release, null, default);
        Assert.Equal(first, restored);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Contains("ParentPid=" + Environment.ProcessId, File.ReadAllText(first.JobPath, Encoding.Unicode));
        var reused = await fixture.CreateService().PrepareAsync(fixture.Release, null, default, useServer: true);
        Assert.Equal(first, reused);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
    }

    [Theory]
    [InlineData("package.zip")]
    [InlineData("stage/sc助手.exe")]
    [InlineData("manifest.json")]
    public async Task DamagedCacheIsRejectedAndCanBeDownloadedAgain(string damagedFile)
    {
        using var fixture = new PackageFixture();
        var first = await fixture.Service.PrepareAsync(fixture.Release, null, default);
        File.WriteAllText(Path.Combine(first.Directory, damagedFile), "damaged");
        Assert.Null(await fixture.CreateService().TryRestoreAsync(fixture.Release, null, default));
        var replacement = await fixture.CreateService().PrepareAsync(fixture.Release, null, default);
        Assert.NotEqual(first.Token, replacement.Token);
        Assert.Equal(4, fixture.Requests.Count);
    }

    [Fact]
    public async Task CacheDoesNotReuseAnotherVersionOrStartedInstallationAndHonorsCancellation()
    {
        using var fixture = new PackageFixture();
        var ready = await fixture.Service.PrepareAsync(fixture.Release, null, default);
        Assert.Null(await fixture.Service.TryRestoreAsync(fixture.Release with { Version = new Version(99, 9, 9) }, null, default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.TryRestoreAsync(fixture.Release, null, cancellation.Token));
        File.WriteAllText(Path.Combine(ready.Directory, "state.txt"), "installing");
        Assert.Null(await fixture.Service.TryRestoreAsync(fixture.Release, null, default));
        File.WriteAllText(Path.Combine(fixture.Install, ".update", "active-job.txt"), ready.Token);
        Assert.Null(await fixture.Service.TryRestoreAsync(fixture.Release, null, default));
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.PrepareAsync(fixture.Release, null, default));
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task ReopenedPromptOffersInstallForCompletedDownload()
    {
        using var fixture = new PackageFixture();
        await fixture.Service.PrepareAsync(fixture.Release, null, default);
        MatchListScrollingTests.OnUiThread(() =>
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var prompt = new UpdateAvailableForm(fixture.Release, packageService: fixture.CreateService());
                prompt.Show();
                var button = (AntdUI.Button)prompt.Controls.Find("DownloadAndInstallUpdate", true).Single();
                var timer = Stopwatch.StartNew();
                while (!button.Enabled && timer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    System.Windows.Forms.Application.DoEvents();
                    Thread.Sleep(10);
                }
                Assert.True(button.Enabled);
                Assert.Equal("重启并安装", button.Text);
                Assert.False(prompt.Controls.Find("UpdateDownloadSource", true).Single().Enabled);
                Assert.Contains("无需重复下载", prompt.Controls.Find("UpdateDownloadStatus", true).Single().Text);
                prompt.Close();
            }
        });
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("../outside.exe")]
    [InlineData("/absolute.exe")]
    [InlineData("C:/outside.exe")]
    [InlineData("a/../b.exe")]
    [InlineData("a\\b.exe")]
    [InlineData(".update/job.ini")]
    [InlineData("settings.json")]
    [InlineData("logs/file.log")]
    [InlineData("a/CON.txt")]
    [InlineData("a.exe:ads")]
    public void RejectsPathsOutsideManagedProgramFiles(string path) =>
        Assert.Throws<InvalidDataException>(() => UpdatePackageService.ValidateRelativePath(path));

    [Fact]
    public async Task DownloadsVerifiesAndPreparesTaskWithoutChangingInstalledFiles()
    {
        using var fixture = new PackageFixture();
        var progress = new List<UpdateDownloadProgress>();
        var result = await fixture.Service.PrepareAsync(fixture.Release, new InlineProgress(progress.Add), default);
        Assert.True(File.Exists(result.JobPath));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Equal("user settings", File.ReadAllText(Path.Combine(fixture.Install, "settings.json")));
        Assert.Equal(fixture.Config.Version, result.Version);
        Assert.Equal("native updater placeholder", File.ReadAllText(Path.Combine(result.Directory, "runner", "Updater.exe")));
        Assert.True(File.Exists(Path.Combine(result.Directory, "stage", "sc助手.exe")));
        Assert.False(File.Exists(Path.Combine(fixture.Install, ".update", "active-job.txt")));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.All(fixture.Requests, uri =>
        {
            Assert.Equal("github.com", uri.Host);
            Assert.Contains("/download/" + fixture.Release.TagName + "/", uri.AbsoluteUri);
            Assert.DoesNotContain("latest", uri.AbsoluteUri);
        });
        Assert.Contains(progress, value => value.Percent == 100);
        string job = File.ReadAllText(result.JobPath, Encoding.Unicode);
        Assert.Contains("ParentPid=" + Environment.ProcessId, job);
        Assert.Contains("Token=" + result.Token, job);
    }

    [Fact]
    public async Task X64GithubCanStillUseLegacyManifestAttachment()
    {
        if (UpdatePlatform.Current != "win-x64") return;
        using var fixture = new PackageFixture();
        fixture.LegacyManifestOnly = true;
        var result = await fixture.Service.PrepareAsync(fixture.Release, null, default);
        Assert.True(File.Exists(result.JobPath));
        Assert.Equal(3, fixture.Requests.Count);
        Assert.EndsWith("/update-win-x64.json", fixture.Requests[0].AbsolutePath);
        Assert.EndsWith("/update.json", fixture.Requests[1].AbsolutePath);
        Assert.EndsWith("/" + fixture.Config.Package, fixture.Requests[2].AbsolutePath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FourPublicFilesSupportGithubUpdatesAndCacheRecovery(bool normalizedName)
    {
        using var fixture = new PackageFixture(split: true);
        string arch = UpdatePlatform.Current[4..];
        string name = normalizedName ? $"sc.-{arch}-.zip" : $"sc助手-{arch}-便携版.zip";
        fixture.PublishPublicFiles(fixture.Release.TagName, name);

        var prepared = await fixture.Service.PrepareAsync(fixture.Release, null, default);

        Assert.Equal(name, Uri.UnescapeDataString(fixture.Requests[^1].Segments[^1]));
        Assert.Equal("github.com", fixture.Requests[^1].Host);
        Assert.Equal("api.github.com", fixture.Requests[^2].Host);
        Assert.EndsWith("/tags/" + fixture.Release.TagName, fixture.Requests[^2].AbsolutePath);
        Assert.Equal("det.onnx", File.ReadAllText(Path.Combine(prepared.Directory, "stage", PackageFixture.Detector)));
        int count = fixture.Requests.Count;
        Assert.Equal(prepared, await fixture.CreateService().TryRestoreAsync(fixture.Release, null, default));
        Assert.Equal(count, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("missing-digest")]
    [InlineData("wrong-tag")]
    [InlineData("ambiguous")]
    [InlineData("different-arch")]
    [InlineData("tampered")]
    public async Task GithubPublicFilesFailClosedOnInvalidData(string error)
    {
        using var fixture = new PackageFixture(split: true);
        string other = UpdatePlatform.Current == "win-x86" ? "x64" : "x86";
        string name = error == "different-arch" ? $"sc助手-{other}-便携版.zip" : UpdatePlatform.PublicPortable;
        fixture.PublishPublicFiles(error == "wrong-tag" ? "v0.0.1" : fixture.Release.TagName, name,
            omitDigest: error == "missing-digest", duplicate: error == "ambiguous");
        if (error == "tampered") fixture.Package[^1] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.PrepareAsync(fixture.Release, null, default));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        if (error != "tampered") Assert.Equal("api.github.com", fixture.Requests[^1].Host);
    }

    [Fact]
    public async Task GithubPublicFileRepairsOnlyModelsOfTheInstalledVersion()
    {
        using var fixture = new PackageFixture(split: true);
        fixture.PublishPublicFiles("v" + AppVersion.Current.ToString(3), UpdatePlatform.PublicPortable);
        using (var zip = new ZipArchive(new MemoryStream(fixture.Package), ZipArchiveMode.Read))
            zip.GetEntry("update-files.txt")!.ExtractToFile(Path.Combine(fixture.Install, "update-files.txt"));
        string installed = Path.Combine(fixture.Install, PackageFixture.Detector);
        File.Delete(installed);
        Assert.True(await fixture.Service.RepairOcrModelsAsync(null, default));
        Assert.Equal("det.onnx", File.ReadAllText(installed));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Equal("user settings", File.ReadAllText(Path.Combine(fixture.Install, "settings.json")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledUpdateDownloadsOcrOnlyWhenLocalFilesDifferFromNewManifest(bool damaged)
    {
        using var fixture = new PackageFixture(split: true);
        var service = fixture.CreateService(_ => true);
        string installed = Path.Combine(fixture.Install, PackageFixture.Detector);
        if (damaged) File.WriteAllText(installed, "bad.onnx"); // 同版本、同长度，只有内容不同。

        var ready = await service.PrepareAsync(fixture.Release, null, default);

        Assert.EndsWith("-fdd.zip", fixture.Requests[1].AbsolutePath);
        if (damaged) Assert.EndsWith("/" + fixture.Config.Ocr!.Package, fixture.Requests[2].AbsolutePath);
        string staged = Path.Combine(ready.Directory, "stage", PackageFixture.Detector);
        Assert.Equal("det.onnx", File.ReadAllText(staged));
        Assert.Equal(damaged ? "bad.onnx" : "det.onnx", File.ReadAllText(installed));
        Assert.Equal(ready, await service.TryRestoreAsync(fixture.Release, null, default));
        File.WriteAllText(staged, "bad.onnx");
        Assert.Null(await service.TryRestoreAsync(fixture.Release, null, default));
        Assert.Equal(damaged ? 3 : 2, fixture.Requests.Count);
    }

    [Fact]
    public async Task InstalledUpdateRechecksFrameworkBeforeReusingCache()
    {
        using var fixture = new PackageFixture(split: true);
        string fdd = fixture.Config.FrameworkDependent!.Package;
        var installed = fixture.CreateService(minimum => minimum == new Version(11, 0, 0));
        var ready = await installed.PrepareAsync(fixture.Release, null, default);
        Assert.EndsWith("/" + fdd, fixture.Requests[1].AbsolutePath);
        Assert.Equal(ready, await installed.TryRestoreAsync(fixture.Release, null, default));
        var missingRuntime = fixture.CreateService(_ => false);
        Assert.Null(await missingRuntime.TryRestoreAsync(fixture.Release, null, default));
        await missingRuntime.PrepareAsync(fixture.Release, null, default);
        Assert.EndsWith("/" + fixture.Config.Package, fixture.Requests[^1].AbsolutePath);
    }

    [Theory]
    [InlineData("", null, false)]
    [InlineData("1.02.3", null, false)]
    [InlineData("2.1.0", "rec.onnx", false)]
    [InlineData("2.1.0", "dict.txt", true)]
    [InlineData("2.1.0", "extra-version", false)]
    [InlineData("2.1.0", "extra-file", false)]
    public async Task FullPackageRejectsMissingOrInvalidModelDirectory(string version, string? defect, bool empty)
    {
        using var fixture = new PackageFixture(empty: empty, fullModelVersion: version, modelDefect: defect);
        Assert.Null(fixture.Config.Ocr);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.PrepareAsync(fixture.Release, null, default));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(fixture.Install, ".update")));
    }

    [Fact]
    public async Task FullPackageCanUpgradeModelsWithoutAnOcrAsset()
    {
        using var fixture = new PackageFixture(fullModelVersion: "2.1.0");
        var ready = await fixture.Service.PrepareAsync(fixture.Release, null, default);
        Assert.Null(fixture.Config.Ocr);
        Assert.Equal(ready, await fixture.Service.TryRestoreAsync(fixture.Release, null, default));
        Assert.Equal("rec.onnx", File.ReadAllText(Path.Combine(ready.Directory, "stage", "Resources/OCR/2.1.0/rec.onnx")));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task BothChannelsRejectUnfinishedJobsWithoutChangingFilesOrStartingDownloads(bool installed, bool checksumOnly)
    {
        using var fixture = new PackageFixture(split: true);
        var service = fixture.CreateService(_ => installed);
        var ready = await service.PrepareAsync(fixture.Release, null, default);
        Assert.EndsWith(installed ? "-fdd.zip" : "/" + fixture.Config.Package, fixture.Requests[1].AbsolutePath);
        string record = Path.Combine(ready.Directory, checksumOnly ? "rollback.sha256" : "rollback.tsv");
        File.WriteAllText(record, "retain");
        Assert.Null(await service.TryRestoreAsync(fixture.Release, null, default));
        await Assert.ThrowsAsync<IOException>(() => service.PrepareAsync(fixture.Release, null, default));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal("retain", File.ReadAllText(record));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Equal("user settings", File.ReadAllText(Path.Combine(fixture.Install, "settings.json")));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task OnlyAMissingInstallerVariantMayFallBackToTheFullZip(bool installed, bool missing)
    {
        using var fixture = new PackageFixture(split: true);
        var chosen = installed ? fixture.Config.FrameworkDependent!.Package : fixture.Config.Package;
        if (missing) fixture.Packages.Remove(chosen);
        else fixture.Packages[chosen][^1] ^= 1;
        var service = fixture.CreateService(_ => installed);
        if (missing && installed)
        {
            var ready = await service.PrepareAsync(fixture.Release, null, default);
            Assert.Equal(ready, await service.TryRestoreAsync(fixture.Release, null, default));
            Assert.EndsWith("/" + fixture.Config.Package, fixture.Requests[2].AbsolutePath);
            Assert.Equal("det.onnx", File.ReadAllText(Path.Combine(ready.Directory, "stage", PackageFixture.Detector)));
        }
        else if (missing)
        {
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => service.PrepareAsync(fixture.Release, null, default));
            Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
            Assert.Null(await service.TryRestoreAsync(fixture.Release, null, default));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareAsync(fixture.Release, null, default));
            Assert.Null(await service.TryRestoreAsync(fixture.Release, null, default));
        }
        Assert.EndsWith("/" + chosen, fixture.Requests[1].AbsolutePath);
        Assert.Equal(missing && installed ? 3 : 2, fixture.Requests.Count);
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Equal("user settings", File.ReadAllText(Path.Combine(fixture.Install, "settings.json")));
    }

    [Fact]
    public async Task ManualRepairChecksLocallyThenDownloadsOnlyTheInstalledVersionsModels()
    {
        using var fixture = new PackageFixture(split: true);
        string current = AppVersion.Current.ToString(3);
        fixture.Config = fixture.Config with { Version = current };
        using (var zip = new ZipArchive(new MemoryStream(fixture.Package), ZipArchiveMode.Read))
            zip.GetEntry("update-files.txt")!.ExtractToFile(Path.Combine(fixture.Install, "update-files.txt"));
        Assert.False(await fixture.Service.RepairOcrModelsAsync(null, default));
        Assert.Empty(fixture.Requests);

        string installed = Path.Combine(fixture.Install, PackageFixture.Detector);
        File.Delete(installed);
        Assert.True(await fixture.Service.RepairOcrModelsAsync(null, default));
        Assert.Equal("det.onnx", File.ReadAllText(installed));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.EndsWith($"/v{current}/{fixture.Config.Ocr!.Package}", fixture.Requests[1].AbsolutePath);
    }

    [Fact]
    public async Task InvalidOcrDownloadIsRejectedWithoutFallbackOrChangesToInstallation()
    {
        using var fixture = new PackageFixture(split: true);
        string installed = Path.Combine(fixture.Install, PackageFixture.Detector);
        File.WriteAllText(installed, "bad.onnx");
        string package = fixture.Config.Ocr!.Package;
        fixture.Packages[package][^1] ^= 1;

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => fixture.CreateService(_ => true).PrepareAsync(fixture.Release, null, default));

        Assert.Contains("SHA256", error.Message);
        Assert.Equal(3, fixture.Requests.Count);
        Assert.EndsWith("/" + package, fixture.Requests[^1].AbsolutePath);
        Assert.Equal("bad.onnx", File.ReadAllText(installed));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(fixture.Install, ".update")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PortableAlwaysDownloadsOneFullZipEvenWhenInstallerAssetsExist(bool useServer, bool damaged)
    {
        using var fixture = new PackageFixture(split: true);
        fixture.Packages.Remove(fixture.Config.Ocr!.Package);
        string installed = Path.Combine(fixture.Install, PackageFixture.Detector);
        if (damaged) File.WriteAllText(installed, "bad.onnx");
        var release = fixture.Release with { ServerManifestUrl = new Uri("https://updates.example.com/app/update.json") };
        var service = fixture.CreateService(_ => false);

        var ready = await service.PrepareAsync(release, null, default, useServer);

        Assert.All(fixture.Requests, url => Assert.Equal(useServer ? "updates.example.com" : "github.com", url.Host));
        Assert.EndsWith("/" + fixture.Config.Package, fixture.Requests[1].AbsolutePath);
        Assert.Equal(fixture.Package, File.ReadAllBytes(Path.Combine(ready.Directory, "package.zip")));
        Assert.Equal("det.onnx", File.ReadAllText(Path.Combine(ready.Directory, "stage", PackageFixture.Detector)));
        Assert.Equal(damaged ? "bad.onnx" : "det.onnx", File.ReadAllText(installed));
        Assert.Equal(ready, await service.TryRestoreAsync(release, null, default));
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task PortableOnlyServerRepairsModelsFromTheSameFullZipWithoutContactingGithub()
    {
        using var fixture = new PackageFixture();
        fixture.Config = fixture.Config with { Version = AppVersion.Current.ToString(3) };
        File.WriteAllText(Path.Combine(fixture.Install, "update-source.json"), """{"serverBaseUrl":"https://updates.example.com/app/"}""");
        using (var zip = new ZipArchive(new MemoryStream(fixture.Package), ZipArchiveMode.Read))
            zip.GetEntry("update-files.txt")!.ExtractToFile(Path.Combine(fixture.Install, "update-files.txt"));
        Assert.True(await fixture.Service.RepairOcrModelsAsync(null, default));
        Assert.Equal("det.onnx", File.ReadAllText(Path.Combine(fixture.Install, PackageFixture.Detector)));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.All(fixture.Requests, url => Assert.Equal("updates.example.com", url.Host));
        Assert.EndsWith("/" + fixture.Config.Package, fixture.Requests[1].AbsolutePath);
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public void SplitManifestRequiresMatchingPackageNamesAndOcrMetadata()
    {
        using var fixture = new PackageFixture(split: true);
        var config = fixture.Config;
        var framework = new FrameworkUpdateAsset($"LOL-GameAssistant-{config.Runtime}-fdd.zip", 10, config.Sha256, "11.0.0");
        UpdatePackageService.ValidateManifest(config with { FrameworkDependent = framework }, fixture.Release);
        Assert.Throws<InvalidDataException>(() => UpdatePackageService.ValidateManifest(config with { Ocr = null }, fixture.Release));
        Assert.Throws<InvalidDataException>(() => UpdatePackageService.ValidateManifest(
            config with { FrameworkDependent = framework with { Package = config.Package } }, fixture.Release));
    }

    [Fact]
    public async Task ServerSourceDownloadsVersionedManifestAndPackageAndVerifiesThem()
    {
        using var fixture = new PackageFixture();
        var release = fixture.Release with { ServerManifestUrl = new Uri("https://updates.example.com/app/v" + fixture.Release.Version + "/" + UpdatePlatform.Current + "/update.json") };
        var result = await fixture.Service.PrepareAsync(release, null, default, useServer: true);
        Assert.True(File.Exists(result.JobPath));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.All(fixture.Requests, uri =>
        {
            Assert.Equal("updates.example.com", uri.Host);
            Assert.StartsWith("/app/v" + fixture.Release.Version + "/" + UpdatePlatform.Current + "/", uri.AbsolutePath);
        });
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
    }

    [Fact]
    public async Task ServerSourceRejectsTamperedPackageAndAllowsRetryUsingGithub()
    {
        using var fixture = new PackageFixture();
        var release = fixture.Release with { ServerManifestUrl = new Uri("https://updates.example.com/app/v" + fixture.Release.Version + "/" + UpdatePlatform.Current + "/update.json") };
        string hash = fixture.Config.Sha256;
        fixture.Config = fixture.Config with { Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.PrepareAsync(release, null, default, useServer: true));
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.Install, ".update")));
        fixture.Config = fixture.Config with { Sha256 = hash };
        var result = await fixture.Service.PrepareAsync(release, null, default);
        Assert.True(File.Exists(result.JobPath));
        Assert.All(fixture.Requests.TakeLast(2), uri => Assert.Equal("github.com", uri.Host));
    }

    [Fact]
    public async Task WrongPackageHashLeavesInstalledApplicationUntouchedAndRemovesPartialDownload()
    {
        using var fixture = new PackageFixture();
        fixture.Config = fixture.Config with { Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.PrepareAsync(fixture.Release, null, default));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.Install, ".update")));
    }

    [Fact]
    public async Task CancellationRemovesPreparedFilesWithoutChangingCurrentVersion()
    {
        using var fixture = new PackageFixture();
        using var cancellation = new CancellationTokenSource();
        fixture.OnPackageRequest = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.PrepareAsync(fixture.Release, null, cancellation.Token));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.Install, ".update")));
    }

    [Fact]
    public async Task MissingReleaseConfigurationFailsBeforeCreatingTransaction()
    {
        using var fixture = new PackageFixture();
        fixture.ConfigStatus = HttpStatusCode.NotFound;
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Service.PrepareAsync(fixture.Release, null, default));
        Assert.False(Directory.Exists(Path.Combine(fixture.Install, ".update")));
    }

    [Fact]
    public void InvalidManifestVersionCannotBeNormalizedToMatchRelease()
    {
        using var fixture = new PackageFixture();
        string version = fixture.Config.Version;
        foreach (string invalid in new[] { "0" + version, version + " ", "+" + version })
            Assert.Throws<InvalidDataException>(() => UpdatePackageService.ValidateManifest(
                fixture.Config with { Version = invalid }, fixture.Release));
    }

    [Fact]
    public void RejectsWrongVersionPlatformAndExecutable()
    {
        using var fixture = new PackageFixture();
        foreach (var config in new[]
        {
            fixture.Config with { Version = "0.0.1" },
            fixture.Config with { Runtime = "linux-x64" },
            fixture.Config with { EntryExecutable = "other.exe" },
            fixture.Config with { Sha256 = "invalid" }
        })
            Assert.Throws<InvalidDataException>(() => UpdatePackageService.ValidateManifest(config, fixture.Release));
    }

    [Theory]
    [InlineData("../escape.exe")]
    [InlineData("settings.json")]
    [InlineData(".update/job.ini")]
    public void UnsafeZipEntryIsRejectedBeforeWritingOutsideStage(string name)
    {
        using var fixture = new PackageFixture();
        string zip = Path.Combine(fixture.Root, "unsafe.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry(name).Open())) writer.Write("unsafe");
        Assert.Throws<InvalidDataException>(() => UpdatePackageService.ExtractAndVerify(zip, Path.Combine(fixture.Root, "stage"), default));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "escape.exe")));
    }

    [Fact]
    public void TamperedOrUnlistedZipFileIsRejected()
    {
        using var fixture = new PackageFixture();
        string zip = Path.Combine(fixture.Root, "tampered.zip");
        File.WriteAllBytes(zip, fixture.Package);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("unlisted.dll").Open())) writer.Write("unexpected");
        Assert.Throws<InvalidDataException>(() => UpdatePackageService.ExtractAndVerify(zip, Path.Combine(fixture.Root, "stage"), default));
    }

    [Theory]
    [InlineData("update-source.json", false)]
    [InlineData("update-source.json", true)]
    [InlineData("Tools/SkinCore/league-skin-core-host.exe", false)]
    [InlineData("Tools/SkinCore/league-skin-core.dll", false)]
    [InlineData("Tools/SkinCore/SHA256SUMS.json", false)]
    public async Task HashValidIncompletePackageIsRejectedWithoutChangingInstallation(string relative, bool empty)
    {
        using var fixture = new PackageFixture(relative, empty);
        string installed = Path.Combine(fixture.Install, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.WriteAllText(installed, "existing dependency");

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Service.PrepareAsync(fixture.Release, null, default));

        Assert.Contains(relative, error.Message);
        Assert.Equal("existing dependency", File.ReadAllText(installed));
        Assert.Equal("existing app", File.ReadAllText(Path.Combine(fixture.Install, "sc助手.exe")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(fixture.Install, ".update")));
    }

    private sealed class InlineProgress(Action<UpdateDownloadProgress> report) : IProgress<UpdateDownloadProgress>
    {
        public void Report(UpdateDownloadProgress value) => report(value);
    }

    private sealed class PackageFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "LOL Update 下载测试 " + Guid.NewGuid().ToString("N"));
        public string Install => Path.Combine(Root, "install");
        public static readonly string Detector = $"Resources/OCR/{OcrModelFiles.Version}/det.onnx";
        public Dictionary<string, byte[]> Packages { get; } = [];
        public byte[] Package => Packages[Config.Package];
        public UpdateManifest Config { get; set; }
        public UpdateRelease Release { get; }
        public UpdatePackageService Service { get; }
        public List<Uri> Requests { get; } = [];
        public HttpStatusCode ConfigStatus { get; set; } = HttpStatusCode.OK;
        public bool LegacyManifestOnly { get; set; }
        private string? _githubFiles;
        public Action? OnPackageRequest { get; set; }
        private readonly HttpClient _client;

        public UpdatePackageService CreateService(Func<Version, bool>? canUseFramework = null) =>
            new(_client, Install, canUseFramework: canUseFramework);

        public PackageFixture(string? incompleteDependency = null, bool empty = false, bool split = false,
            string? fullModelVersion = null, string? modelDefect = null)
        {
            Directory.CreateDirectory(Install);
            File.WriteAllText(Path.Combine(Install, "sc助手.exe"), "existing app");
            File.WriteAllText(Path.Combine(Install, "Updater.exe"), "native updater placeholder");
            File.WriteAllText(Path.Combine(Install, "settings.json"), "user settings");
            // 复制真实 PE 并只修改副本的固定版本资源。测试不能假设 testhost 版本高于应用版本。
            byte[] executable = File.ReadAllBytes(Environment.ProcessPath!);
            var version = new Version(AppVersion.Current.Major + 1, 0, 0, 0);
            byte[] resourceKey = Encoding.Unicode.GetBytes("VS_VERSION_INFO\0");
            int keyOffset = executable.AsSpan().IndexOf(resourceKey);
            Assert.True(keyOffset >= 0);
            int fixedInfo = (keyOffset + resourceKey.Length + 3) & ~3;
            Assert.Equal(0xFEEF04BDu, BitConverter.ToUInt32(executable, fixedInfo));
            uint majorMinor = checked((uint)version.Major << 16);
            BitConverter.GetBytes(majorMinor).CopyTo(executable, fixedInfo + 8);
            BitConverter.GetBytes(0u).CopyTo(executable, fixedInfo + 12);
            string fixturePath = Path.Combine(Root, "future-app.exe");
            File.WriteAllBytes(fixturePath, executable);
            var info = FileVersionInfo.GetVersionInfo(fixturePath);
            Assert.Equal(version, new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart));
            Assert.True(AppVersion.IsNewer(version, AppVersion.Current));
            Release = new(version, "v" + version, "https://github.com/shecong/LOL-GameAssistant/releases/tag/v" + version, "");
            var files = new Dictionary<string, byte[]>
            {
                ["sc助手.exe"] = executable,
                ["Updater.exe"] = "new updater"u8.ToArray()
            };
            foreach (string relative in new[]
            {
                "update-source.json",
                "Tools/SkinCore/league-skin-core-host.exe",
                "Tools/SkinCore/league-skin-core.dll",
                "Tools/SkinCore/SHA256SUMS.json"
            })
            {
                if (relative == incompleteDependency && !empty) continue;
                files[relative] = relative == incompleteDependency ? [] : "fixture"u8.ToArray();
            }
            var models = new Dictionary<string, byte[]>();
            string modelVersion = fullModelVersion ?? OcrModelFiles.Version;
            if (modelVersion.Length != 0)
            {
                if (split) Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Install, Detector))!);
                foreach (string name in OcrModelFiles.FileNames)
                {
                    if (name == modelDefect && !empty) continue;
                    string relative = $"Resources/OCR/{modelVersion}/{name}";
                    models[relative] = name == modelDefect ? [] : Encoding.UTF8.GetBytes(name);
                    if (split) File.WriteAllBytes(Path.Combine(Install, relative), models[relative]);
                }
                if (modelDefect == "extra-version") models["Resources/OCR/1.0.0/rec.onnx"] = [1];
                if (modelDefect == "extra-file") models[$"Resources/OCR/{modelVersion}/det.old"] = [1];
            }
            string list = string.Concat(files.Concat(models).Select(pair =>
                Convert.ToHexString(SHA256.HashData(pair.Value)) + "\t" + pair.Key + "\n"));
            files["update-files.txt"] = Encoding.UTF8.GetBytes(list);
            string prefix = "LOL-GameAssistant-" + UpdatePlatform.Current;
            var full = Pack(prefix + ".zip", files.Concat(models));
            Config = new(1, version.ToString(), UpdatePlatform.Current, full.Package, full.Size, full.Sha256, "sc助手.exe");
            if (split)
            {
                var ocr = Pack(prefix + $"-ocr-{OcrModelFiles.Version}.zip", models);
                var framework = Pack(prefix + "-fdd.zip", files);
                Config = Config with
                {
                    FrameworkDependent = new(framework.Package, framework.Size, framework.Sha256, "11.0.0"),
                    Ocr = new(ocr.Package, ocr.Size, ocr.Sha256, OcrModelFiles.Version)
                };
            }
            var json = new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
            _client = new HttpClient(new StubHandler(request =>
            {
                Requests.Add(request.RequestUri!);
                if (request.RequestUri!.Host == "api.github.com")
                    return _githubFiles == null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_githubFiles) };
                if (LegacyManifestOnly && request.RequestUri!.AbsolutePath.EndsWith("/" + UpdatePlatform.GithubManifest))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (request.RequestUri!.AbsolutePath.EndsWith(".json"))
                    return new HttpResponseMessage(ConfigStatus) { Content = new StringContent(JsonSerializer.Serialize(Config, json)) };
                OnPackageRequest?.Invoke();
                return Packages.TryGetValue(Uri.UnescapeDataString(request.RequestUri.Segments[^1]), out var bytes)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            Service = new UpdatePackageService(_client, Install);
        }

        public void PublishPublicFiles(string tag, string name, bool omitDigest = false, bool duplicate = false)
        {
            ConfigStatus = HttpStatusCode.NotFound;
            Packages[name] = Package;
            string other = UpdatePlatform.Current == "win-x86" ? "x64" : "x86";
            var names = new List<string> { name, UpdatePlatform.PublicInstaller, $"sc助手-{other}-安装版.exe", $"sc助手-{other}-便携版.zip" };
            if (duplicate) names.Add(name);
            _githubFiles = JsonSerializer.Serialize(new
            {
                tag_name = tag,
                assets = names.Select(item => new
                {
                    name = item, state = "uploaded", size = Config.Size,
                    digest = omitDigest ? null : "sha256:" + Config.Sha256
                })
            });
        }

        private UpdateAsset Pack(string name, IEnumerable<KeyValuePair<string, byte[]>> files)
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            {
                foreach (var (relative, contents) in files)
                {
                    using var stream = zip.CreateEntry(relative).Open();
                    stream.Write(contents);
                }
            }
            var bytes = memory.ToArray();
            Packages[name] = bytes;
            return new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        }

        public void Dispose()
        { _client.Dispose(); Directory.Delete(Root, true); }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
