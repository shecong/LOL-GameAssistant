using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

/// <summary>下载、校验并准备更新。应用升级交由本机自带的原生更新器处理。</summary>
internal sealed partial class UpdatePackageService
{
    internal const string ManifestFile = "update-files.txt";
    internal const long MaximumPackageSize = 4L * 1024 * 1024 * 1024;
    private static readonly string[] RequiredRuntimeFiles =
    [
        "update-source.json",
        "Tools/SkinCore/league-skin-core-host.exe",
        "Tools/SkinCore/league-skin-core.dll",
        "Tools/SkinCore/SHA256SUMS.json"
    ];
    private static readonly HttpClient SharedClient = CreateClient();
    private readonly HttpClient _client;
    private readonly string _installDirectory;
    private readonly TimeSpan _prepareTimeout;
    private readonly Func<Version, bool> _canUseFramework;
    private static readonly SemaphoreSlim Operation = new(1, 1);

    // 下载中心与独立更新弹窗分别持有服务实例，不能并发启动升级和模型修复。
    internal static IDisposable BeginOperation()
    {
        if (!Operation.Wait(0)) throw new IOException("助手更新或 OCR 修复进行中，请稍后重试。");
        return new OperationLease();
    }

    private sealed class OperationLease : IDisposable
    {
        public void Dispose() => Operation.Release();
    }

    public UpdatePackageService() : this(SharedClient, LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot)
    {
    }

    internal UpdatePackageService(HttpClient client, string installDirectory, TimeSpan? prepareTimeout = null,
        Func<Version, bool>? canUseFramework = null)
    {
        _client = client;
        _installDirectory = Path.GetFullPath(installDirectory);
        _prepareTimeout = prepareTimeout ?? TimeSpan.FromMinutes(30);
        _canUseFramework = canUseFramework ?? (minimum => InstalledUpdateChannel.CanUseFramework(_installDirectory, minimum));
    }

    internal static Uri AssetUrl(UpdateRelease release, string asset, bool useServer = false)
    {
        bool publicFile = !useServer && (asset == UpdatePlatform.PublicPortable || asset == UpdatePlatform.PublicInstaller);
        if (!publicFile && (asset.Length is < 1 or > 128 || asset.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '-' and not '_')))
            throw new InvalidDataException("更新附件名称无效。");
        if (useServer)
        {
            var manifest = release.ServerManifestUrl ?? throw new InvalidDataException("尚未配置服务器下载地址。");
            ServerUpdateReleaseService.ValidateServerUrl(manifest, release.AllowHttpServer);
            return new Uri(manifest, asset);
        }
        return new Uri("https://github.com/shecong/LOL-GameAssistant/releases/download/"
            + Uri.EscapeDataString(release.TagName) + "/" + Uri.EscapeDataString(asset));
    }

    public async Task<PreparedUpdate> PrepareAsync(UpdateRelease release,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken, bool useServer = false)
    {
        using var operation = BeginOperation();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_prepareTimeout);
        try { return await PrepareCoreAsync(release, progress, deadline.Token, useServer).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("更新准备超时，请检查网络后重试。", ex);
        }
    }

    private async Task<PreparedUpdate> PrepareCoreAsync(UpdateRelease release,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken, bool useServer)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string updater = Path.Combine(_installDirectory, "Updater.exe");
        if (!File.Exists(updater)) throw new FileNotFoundException("当前运行包未包含 Updater.exe，请先从服务器、GitHub 或 QQ 群下载一次完整包。", updater);
        RejectReparsePoints(_installDirectory);
        string updateRoot = Path.Combine(_installDirectory, ".update");
        RejectReparsePoints(updateRoot);
        UpdateRecovery.EnsureIdle(_installDirectory);

        var cached = await TryRestoreCoreAsync(release, progress, cancellationToken).ConfigureAwait(false);
        if (cached != null) return cached;

        progress?.Report(new(0, 0, "正在读取更新配置"));
        var config = await ReadManifestAsync(release, useServer, cancellationToken).ConfigureAwait(false);
        var asset = SelectPackage(config);
        try
        {
            return await PreparePackageAsync(release, config, asset, updateRoot, progress, cancellationToken, useServer).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (asset is FrameworkUpdateAsset && ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // 发布镜像未同步可选附件时仍能升级。下载校验失败不能降级为其他包。
            progress?.Report(new(0, 0, "精简包尚未同步，改用完整包"));
            return await PreparePackageAsync(release, config, config, updateRoot, progress, cancellationToken, useServer).ConfigureAwait(false);
        }
    }

    private async Task<UpdateManifest> ReadManifestAsync(UpdateRelease release, bool useServer,
        CancellationToken cancellationToken, bool requireNewer = true)
    {
        using var configResponse = await GetManifestAsync(release, useServer, cancellationToken).ConfigureAwait(false);
        // 优先使用分架构清单。仅当清单不存在时，兼容只提供中文附件的发行。
        if (!useServer && configResponse.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            var manifest = await ReadGithubPortableAsync(release, cancellationToken).ConfigureAwait(false);
            ValidateManifest(manifest, release, requireNewer, allowPublicPackage: true);
            return manifest;
        }
        if (configResponse.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new HttpRequestException("该下载源尚未提供此架构和版本的自动更新配置，请切换下载源或到 QQ 群获取完整包。", null, configResponse.StatusCode);
        configResponse.EnsureSuccessStatusCode();
        byte[] configBytes = await ReadLimitedAsync(configResponse.Content, 64 * 1024, cancellationToken).ConfigureAwait(false);
        var config = JsonSerializer.Deserialize<UpdateManifest>(configBytes, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("更新配置为空。");
        ValidateManifest(config, release, requireNewer);
        return config;
    }

    private UpdateAsset SelectPackage(UpdateManifest config)
    {
        if (config.FrameworkDependent is { } framework && framework.Size < config.Size &&
            _canUseFramework(Version.Parse(framework.MinDesktopRuntime)))
            return framework;
        // 便携版的首次下载、自动更新和缓存恢复始终使用同一个完整 ZIP。
        return config;
    }

    private async Task<PreparedUpdate> PreparePackageAsync(UpdateRelease release, UpdateManifest config, UpdateAsset asset,
        string updateRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken, bool useServer)
    {
        string token = Guid.NewGuid().ToString("N");
        string transaction = Path.Combine(updateRoot, token);
        Directory.CreateDirectory(transaction);
        try
        {
            string zip = Path.Combine(transaction, "package.zip");
            string label = asset is FrameworkUpdateAsset ? "正在下载安装版更新" : "正在下载完整包";
            await DownloadAsync(AssetUrl(release, asset.Package, useServer), zip, asset, progress, cancellationToken, label).ConfigureAwait(false);
            string stage = Path.Combine(transaction, "stage");
            progress?.Report(new(asset.Size, asset.Size, "正在解压并验证文件"));
            await Task.Run(() => Extract(zip, stage, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (asset is FrameworkUpdateAsset)
                await CompleteOcrStageAsync(config.Ocr!, release, useServer, stage, progress, cancellationToken).ConfigureAwait(false);
            await Task.Run(() => VerifyStage(stage, cancellationToken, config.Ocr), cancellationToken).ConfigureAwait(false);
            ValidateStagedExecutable(stage, config);
            var prepared = await WriteJobAsync(transaction, config, cancellationToken).ConfigureAwait(false);
            // 缓存只保留实际选中的变体。恢复时仍重新确认安装目录和运行时。
            var cached = asset is FrameworkUpdateAsset ? config : config with { FrameworkDependent = null, Ocr = null };
            await File.WriteAllBytesAsync(Path.Combine(transaction, "manifest.json"),
                JsonSerializer.SerializeToUtf8Bytes(cached), cancellationToken).ConfigureAwait(false);
            return prepared;
        }
        catch
        {
            // 此目录尚未交给更新器，且不包含任何已安装文件。
            try { Directory.Delete(transaction, recursive: true); } catch { }
            throw;
        }
    }

    public async Task<PreparedUpdate?> TryRestoreAsync(UpdateRelease release,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Operation.Wait(0)) return null;
        using var operation = new OperationLease();
        // 打开下载页时只探测缓存。待恢复的事务不能充当缓存，实际安装和下载仍应明确报错。
        try { return await TryRestoreCoreAsync(release, progress, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<PreparedUpdate?> TryRestoreCoreAsync(UpdateRelease release,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.Combine(_installDirectory, ".update");
        RejectReparsePoints(root);
        if (!Directory.Exists(root) || File.Exists(Path.Combine(root, UpdateRecovery.Marker))) return null;
        UpdateRecovery.EnsureIdle(_installDirectory);
        foreach (string transaction in Directory.EnumerateDirectories(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(transaction), "N", out _)) continue;
            try
            {
                RejectReparsePoints(transaction);
                // Started transactions belong to native updater recovery, never to the download cache.
                if (File.Exists(Path.Combine(transaction, "state.txt")) || UpdateRecovery.HasJournal(transaction) ||
                    Directory.Exists(Path.Combine(transaction, "backup"))) continue;
                string metadata = Path.Combine(transaction, "manifest.json");
                RejectReparsePoints(metadata);
                if (!File.Exists(metadata) || new FileInfo(metadata).Length > 64 * 1024) continue;
                var config = JsonSerializer.Deserialize<UpdateManifest>(await File.ReadAllBytesAsync(metadata, cancellationToken).ConfigureAwait(false),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (config == null) continue;
                ValidateManifest(config, release, allowPublicPackage: true);
                var asset = SelectPackage(config);
                if (config.FrameworkDependent != null && asset is not FrameworkUpdateAsset) continue;
                progress?.Report(new(0, asset.Size, "正在校验已下载的更新包"));
                string zip = Path.Combine(transaction, "package.zip");
                RejectReparsePoints(zip);
                if (new FileInfo(zip).Length != asset.Size) continue;
                await using (var stream = File.OpenRead(zip))
                    if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false), Convert.FromHexString(asset.Sha256))) continue;
                string stage = Path.Combine(transaction, "stage");
                await Task.Run(() => VerifyStage(stage, cancellationToken, config.Ocr, zip), cancellationToken).ConfigureAwait(false);
                ValidateStagedExecutable(stage, config);
                var prepared = await WriteJobAsync(transaction, config, cancellationToken).ConfigureAwait(false);
                progress?.Report(new(asset.Size, asset.Size, "已恢复下载完成的更新包"));
                return prepared;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException)
            {
                // Missing, stale or damaged caches fall back to a fresh download; installed files stay untouched.
            }
        }
        return null;
    }

    private static void ValidateStagedExecutable(string stage, UpdateManifest config)
    {
        string entry = Path.Combine(stage, config.EntryExecutable);
        UpdatePlatform.ValidateExecutable(entry);
        var binaryVersion = FileVersionInfo.GetVersionInfo(entry);
        var actualVersion = new Version(binaryVersion.FileMajorPart, binaryVersion.FileMinorPart,
            Math.Max(0, binaryVersion.FileBuildPart), Math.Max(0, binaryVersion.FilePrivatePart));
        if (AppVersion.Normalize(actualVersion) != AppVersion.Normalize(Version.Parse(config.Version)))
            throw new InvalidDataException("更新包中的主程序版本与发布配置不一致。");
    }

    private async Task<PreparedUpdate> WriteJobAsync(string transaction, UpdateManifest config, CancellationToken ct)
    {
        using var lease = UpdateRecovery.Lock(Path.Combine(_installDirectory, ".update"));
        UpdateRecovery.EnsureIdle(_installDirectory);
        if (File.Exists(Path.Combine(transaction, "state.txt")) || UpdateRecovery.HasJournal(transaction))
            throw new IOException("更新任务已经进入安装阶段，不能覆盖其恢复信息。");
        string token = Path.GetFileName(transaction);
        string runner = Path.Combine(transaction, "runner", "Updater.exe");
        RejectReparsePoints(runner);
        string updater = Path.Combine(_installDirectory, "Updater.exe");
        RejectReparsePoints(updater);
        Directory.CreateDirectory(Path.GetDirectoryName(runner)!);
        File.Copy(updater, runner, overwrite: true);
        string manifestHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(transaction, "stage", ManifestFile), ct).ConfigureAwait(false)));
        using var parent = Process.GetCurrentProcess();
        string job = Path.Combine(transaction, "job.ini");
        RejectReparsePoints(job);
        // Refresh process identity when reusing a download after restarting the application.
        string text = $"[update]\r\nSchema=1\r\nToken={token}\r\nEntry={config.EntryExecutable}\r\nVersion={config.Version}\r\nParentPid={parent.Id}\r\nParentStart={parent.StartTime.ToUniversalTime().ToFileTimeUtc()}\r\nManifestSha256={manifestHash}\r\nState=ready\r\n";
        await File.WriteAllTextAsync(job, text, Encoding.Unicode, ct).ConfigureAwait(false);
        return new(transaction, job, token, config.Version);
    }

    internal static void ValidateManifest(UpdateManifest config, UpdateRelease release, bool requireNewer = true,
        bool allowPublicPackage = false)
    {
        if (config.SchemaVersion != 1 || config.Runtime != UpdatePlatform.Current ||
            !AppVersion.TryParseRelease(config.Version, out var version) ||
            AppVersion.Normalize(version) != AppVersion.Normalize(release.Version) ||
            (requireNewer && !AppVersion.IsNewer(version, AppVersion.Current)) ||
            config.EntryExecutable != "sc助手.exe")
            throw new InvalidDataException("更新配置与目标版本或平台不匹配。");
        if (allowPublicPackage && UpdatePlatform.MatchesPublicFile(config.Package, installer: false))
        {
            if (config.Ocr != null || config.FrameworkDependent != null)
                throw new InvalidDataException("GitHub 完整便携包不能同时声明更新分包。");
            ValidateAssetMetadata(config);
            return;
        }
        ValidateAsset(config, UpdatePlatform.Package(config.Runtime));
        if (config.Ocr is { } ocr)
        {
            if (!IsThreePartVersion(ocr.Version)) throw new InvalidDataException("OCR 模型版本无效。");
            ValidateAsset(ocr, $"LOL-GameAssistant-{config.Runtime}-ocr-{ocr.Version}.zip");
        }
        else if (config.FrameworkDependent != null)
            throw new InvalidDataException("精简包缺少 OCR 模型配置。");
        if (config.FrameworkDependent is { } framework)
        {
            if (!IsThreePartVersion(framework.MinDesktopRuntime)) throw new InvalidDataException("桌面运行时版本无效。");
            ValidateAsset(framework, $"LOL-GameAssistant-{config.Runtime}-fdd.zip");
        }
    }

    private static bool IsThreePartVersion(string text) => Version.TryParse(text, out var parsed) &&
        parsed.Build >= 0 && parsed.Revision == -1 && parsed.ToString() == text;

    private static void ValidateAsset(UpdateAsset asset, string expectedName)
    {
        if (asset.Package != expectedName)
            throw new InvalidDataException("更新配置与目标版本或平台不匹配。");
        ValidateAssetMetadata(asset);
    }

    private static void ValidateAssetMetadata(UpdateAsset asset)
    {
        if (asset.Size <= 0 || asset.Size > MaximumPackageSize)
            throw new InvalidDataException("更新包大小无效。");
        if (asset.Sha256 is not { Length: 64 } || !asset.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("更新包缺少有效的 SHA256。");
    }

    private async Task<HttpResponseMessage> GetManifestAsync(UpdateRelease release, bool useServer, CancellationToken ct)
    {
        var response = await _client.GetAsync(AssetUrl(release, useServer ? "update.json" : UpdatePlatform.GithubManifest, useServer),
            HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        // 兼容此前只有 update.json 的 x64 GitHub 附件；不对其他架构猜测包类型。
        if (!useServer && UpdatePlatform.Current == "win-x64" && response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            response.Dispose();
            return await _client.GetAsync(AssetUrl(release, "update.json"), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        return response;
    }

    private async Task DownloadAsync(Uri url, string path, UpdateAsset config,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct, string label)
    {
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long size && size != config.Size)
            throw new InvalidDataException("更新包大小与配置不符。");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        byte[] buffer = new byte[81920];
        long total = 0;
        long lastReport = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > config.Size) throw new InvalidDataException("更新包超出声明大小。");
            await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            if (Environment.TickCount64 - lastReport >= 100 || total == config.Size)
            {
                progress?.Report(new(total, config.Size, label));
                lastReport = Environment.TickCount64;
            }
        }
        if (total != config.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(config.Sha256)))
            throw new InvalidDataException("更新包不完整或 SHA256 校验失败，请重新下载。");
    }

    internal static void ExtractAndVerify(string archive, string destination, CancellationToken ct)
    {
        Extract(archive, destination, ct);
        VerifyStage(destination, ct);
    }

    private static void Extract(string archive, string destination, CancellationToken ct, IReadOnlySet<string>? models = null,
        bool modelsFromFullPackage = false)
    {
        Directory.CreateDirectory(destination);
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count > 20000) throw new InvalidDataException("更新包文件数过多。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string relative = entry.FullName.Replace('\\', '/').TrimEnd('/');
            ValidateRelativePath(relative);
            if (modelsFromFullPackage && models != null && !models.Contains(relative)) continue;
            if (models != null && (!models.Contains(relative) || entry.Length <= 0))
                throw new InvalidDataException("OCR 资源包包含意外文件或空文件。");
            if (!seen.Add(relative)) throw new InvalidDataException("更新包存在重复路径。");
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("更新包不允许符号链接。");
            string path = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(path);
                continue;
            }
            expanded += entry.Length;
            if (expanded > (models == null ? 8L * 1024 * 1024 * 1024 : 256L * 1024 * 1024))
                throw new InvalidDataException("解压体积超出限制。");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
            }
        }
        if (models != null && seen.Count != models.Count)
            throw new InvalidDataException("OCR 资源包不完整。");
    }

    private static Dictionary<string, string> ReadFileList(string destination, CancellationToken ct)
    {
        string manifest = Path.Combine(destination, ManifestFile);
        RejectReparsePoints(manifest);
        if (new FileInfo(manifest).Length > 8 * 1024 * 1024)
            throw new InvalidDataException("更新文件清单过大。");
        var listed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(manifest, Encoding.UTF8))
        {
            ct.ThrowIfCancellationRequested();
            int separator = line.IndexOf('\t');
            if (separator != 64 || !line[..64].All(Uri.IsHexDigit)) throw new InvalidDataException("文件清单格式无效。");
            string relative = line[(separator + 1)..];
            ValidateRelativePath(relative);
            if (relative.Equals(ManifestFile, StringComparison.OrdinalIgnoreCase) || !listed.TryAdd(relative, line[..64]))
                throw new InvalidDataException("文件清单路径重复。");
        }
        return listed;
    }

    private static void VerifyStage(string destination, CancellationToken ct, OcrUpdateAsset? ocr = null, string? archive = null)
    {
        RejectReparsePoints(destination);
        foreach (string path in Directory.EnumerateFileSystemEntries(destination, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
        }
        var listed = ReadFileList(destination, ct);
        if (archive != null)
        {
            // 恢复下载时用已验过 SHA256 的程序包约束缓存中的清单，包括复用的模型。
            using var zip = ZipFile.OpenRead(archive);
            var entry = zip.GetEntry(ManifestFile) ?? throw new InvalidDataException("缓存包缺少文件清单。");
            using var original = entry.Open();
            using var staged = File.OpenRead(Path.Combine(destination, ManifestFile));
            if (entry.Length != staged.Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(original), SHA256.HashData(staged)))
                throw new InvalidDataException("缓存文件清单与下载包不一致。");
        }
        foreach (var (relative, hash) in listed)
        {
            ct.ThrowIfCancellationRequested();
            using var file = File.OpenRead(Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(hash)))
                throw new InvalidDataException($"文件校验失败：{relative}");
        }
        foreach (string path in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(destination, path).Replace('\\', '/');
            if (!relative.Equals(ManifestFile, StringComparison.OrdinalIgnoreCase) && !listed.ContainsKey(relative))
                throw new InvalidDataException("更新包包含清单以外的文件。");
        }
        if (!listed.ContainsKey("sc助手.exe") || !listed.ContainsKey("Updater.exe"))
            throw new InvalidDataException("更新包缺少主程序或更新器。");
        // An incomplete manifest is still hash-valid, but would make the updater
        // remove these files as obsolete from the previous installation.
        var required = RequiredRuntimeFiles.Concat(RequiredStageModels(listed.Keys, ocr));
        foreach (string relative in required)
            if (!listed.ContainsKey(relative) ||
                new FileInfo(Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar))).Length == 0)
                throw new InvalidDataException($"更新包缺少或包含空的运行依赖：{relative}。");
    }

    internal static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 220 || path.Contains('\\'))
            throw new InvalidDataException("更新路径无效。");
        string[] parts = path.Split('/');
        foreach (string part in parts)
        {
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(c => c < 32 || "<>:\"|?*".Contains(c)) ||
                stem is "CON" or "PRN" or "AUX" or "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9'))
                throw new InvalidDataException("更新包包含不安全路径。");
        }
        if (parts[0].Equals(".update", StringComparison.OrdinalIgnoreCase) ||
            new[] { "logs", "cache", "userdata" }.Contains(parts[0], StringComparer.OrdinalIgnoreCase) ||
            parts[^1].Equals("settings.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包试图覆盖用户数据。");
    }

    internal static void RejectReparsePoints(string path)
    {
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("更新目录不支持符号链接或目录联接。");
    }

    internal static async Task<byte[]> ReadLimitedAsync(HttpContent content, int limit, CancellationToken ct)
    {
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > limit) throw new InvalidDataException("更新配置过大。");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(NetworkTrafficService.Handler(NetworkModule.Updates)) { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LOL-GameAssistant-Updater/1.0");
        return client;
    }
}
