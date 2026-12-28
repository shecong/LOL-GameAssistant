using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using System.IO.Compression;
using System.Security.Cryptography;

namespace LOL_GameAssistant.Infrastructure.Pengu;

/// <summary>Downloads a checked Gitee release without changing an existing Loader installation.</summary>
public sealed class PenguReleaseInstaller
{
    private static readonly IReadOnlyDictionary<string, (string Archive, string Core)> LegacyHashes =
        new Dictionary<string, (string, string)>
        {
            ["visuals-v0.4.0"] = ("565b955e13c02de53e71975a485eef9de405a378640db46cfb7d2bdb799b1179",
                "c59d37ac8a3fbad2fa75b5541bd8f1d1f7036a67f0c0cdb716d2bd4e17efd66a"),
            ["visuals-v0.4.5"] = ("b08e9119cd3e30e7d3141236006282d9ea4c9cfc77a3ca40423a2605070da1b9",
                "bd27f7c2a1a5cbd558e99cb60bd6efb315b9f62f431e857ac289d3ce123f3eed")
        };
    private static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "PenguLoader", "gitee");
    internal static string DefaultDirectory => FindInstalledDirectory(DefaultRoot) ?? Path.Combine(DefaultRoot, "PenguLoader");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly string _root;
    private readonly HttpClient _http;

    public PenguReleaseInstaller() : this(DefaultRoot, PenguGiteeReleases.Http) { }

    internal PenguReleaseInstaller(string root, HttpClient http)
    { _root = Path.GetFullPath(root); _http = http; }

    private static string? FindInstalledDirectory(string root)
    {
        if (!Directory.Exists(root)) return null;
        try
        {
            return Directory.EnumerateDirectories(root).Select(path => Path.Combine(path, "PenguLoader"))
                .Select(path => (Path: path, Version: PenguGiteeReleases.ParseVersion(ReadInstalledTag(path, root))))
                .Where(item => item.Version != null && File.Exists(Path.Combine(item.Path, "bin", "core.dll")))
                .OrderByDescending(item => item.Version).FirstOrDefault().Path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string? ReadInstalledTag(string loaderDirectory, string? managedRoot = null)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(loaderDirectory));
        var release = Directory.GetParent(directory);
        var root = release?.Parent;
        if (!Path.GetFileName(directory).Equals("PenguLoader", StringComparison.OrdinalIgnoreCase) || release == null || root == null ||
            !root.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(managedRoot ?? DefaultRoot)), StringComparison.OrdinalIgnoreCase))
            return null;
        if (PenguGiteeReleases.ParseVersion(release.Name) == null) return null;
        string? archive = ReadHash(release.FullName, ".archive-sha256");
        if (archive == null) return null;
        if (ReadHash(release.FullName, ".core-sha256") != null) return release.Name;
        return LegacyHashes.TryGetValue(release.Name, out var legacy) && archive.Equals(legacy.Archive, StringComparison.OrdinalIgnoreCase)
            ? release.Name : null;
    }

    private static string? ReadHash(string directory, string name)
    {
        try
        {
            var file = new FileInfo(Path.Combine(directory, name));
            if (!file.Exists || file.Length != 64) return null;
            string hash = File.ReadAllText(file.FullName);
            return PenguGiteeReleases.IsSha256(hash) ? hash : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static bool CanReplacePreviousActivation(string? debugger, string selectedCore, string? managedRoot = null)
    {
        string? selectedTag = ReadCoreTag(selectedCore);
        if (selectedTag == null || PenguLoaderActivation.GetRegisteredCorePath(debugger) is not { } previousCore) return false;
        string? earlierTag = ReadCoreTag(previousCore);
        return PenguGiteeReleases.ParseVersion(earlierTag) is { } earlier && earlier < PenguGiteeReleases.ParseVersion(selectedTag);

        string? ReadCoreTag(string core)
        {
            if (!Path.IsPathFullyQualified(core)) return null;
            string? loader = Path.GetDirectoryName(Path.GetDirectoryName(core));
            return loader != null && Path.Combine(loader, "bin", "core.dll").Equals(core, StringComparison.OrdinalIgnoreCase)
                ? ReadInstalledTag(loader, managedRoot) : null;
        }
    }

    internal async Task<string> InstallAsync(PenguGiteeRelease release, CancellationToken token = default, string? currentLoader = null)
    {
        if (PenguGiteeReleases.ParseVersion(release.Tag) is not { } version ||
            release.DownloadUrl != PenguGiteeReleases.AssetUrl(release.Tag, $"PenguLoader-sc-assistant-headless-v{version}-win-x64.zip") ||
            !PenguGiteeReleases.IsSha256(release.ArchiveSha256))
            throw new InvalidDataException("Gitee 发行版信息无效。");
        string? pluginTag = null;
        if (release.PluginVersion != null || release.PluginDownloadUrl != null || release.PluginArchiveSha256 != null)
        {
            pluginTag = "visuals-v" + release.PluginVersion;
            if (PenguGiteeReleases.ParseVersion(pluginTag) is not { } pluginVersion ||
                pluginVersion.ToString() != release.PluginVersion ||
                release.PluginDownloadUrl != PenguGiteeReleases.AssetUrl(pluginTag, PenguGiteeReleases.PluginFile(pluginVersion)) ||
                release.PluginArchiveSha256 == null || !PenguGiteeReleases.IsSha256(release.PluginArchiveSha256))
                throw new InvalidDataException("Gitee 插件发行版信息无效。");
        }
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string? installedTag = currentLoader == null ? null : ReadInstalledTag(currentLoader, _root);
            bool keepLoader = PenguGiteeReleases.ParseVersion(installedTag) is { } installed && installed > version;
            if (keepLoader && pluginTag == null)
                throw new InvalidOperationException("Gitee 提供的发行版早于当前安装包，已保留当前版本。");
            string directory = await InstallLoaderAsync(release, keepLoader ? installedTag : null, pluginTag, token).ConfigureAwait(false);
            _ = GetPluginDirectory(directory, _root);
            return directory;
        }
        finally { Gate.Release(); }
    }

    private async Task<string> InstallLoaderAsync(PenguGiteeRelease release, string? newerTag, string? pluginTag, CancellationToken token)
    {
        string? staging = null;
        try
        {
            Directory.CreateDirectory(_root);
            string destination = Path.Combine(_root, newerTag ?? release.Tag);
            if (Directory.Exists(destination))
            {
                // Plugin settings may have changed since extraction; verify the immutable core.
                string core = Path.Combine(destination, "PenguLoader", "bin", "core.dll");
                string? recordedCore = ReadHash(destination, ".core-sha256");
                string? recordedArchive = ReadHash(destination, ".archive-sha256");
                if (recordedCore == null && LegacyHashes.TryGetValue(newerTag ?? release.Tag, out var legacy) &&
                    legacy.Archive.Equals(recordedArchive, StringComparison.OrdinalIgnoreCase)) recordedCore = legacy.Core;
                if (recordedCore != null && File.Exists(core) &&
                    (newerTag != null || string.Equals(recordedArchive, release.ArchiveSha256, StringComparison.OrdinalIgnoreCase)) &&
                    Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(core, token).ConfigureAwait(false)))
                        .Equals(recordedCore, StringComparison.OrdinalIgnoreCase))
                {
                    if (pluginTag != null)
                        await InstallPluginAsync(pluginTag, release.PluginDownloadUrl!, release.PluginArchiveSha256!, token).ConfigureAwait(false);
                    return Path.Combine(destination, "PenguLoader");
                }
                throw new IOException($"Gitee 组件校验失败，请备份并移走损坏目录后重新安装。目录为 {destination}");
            }
            if (newerTag != null) throw new IOException("已安装的 Loader 目录不存在，请重新检查 Gitee 更新。");
            const int maxBytes = 32 * 1024 * 1024;
            using var archive = await DownloadArchiveAsync(release.DownloadUrl, release.ArchiveSha256, maxBytes, token).ConfigureAwait(false);
            staging = Path.Combine(_root, ".download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            // ExtractToDirectory rejects entries that escape the destination.
            archive.ExtractToDirectory(staging);
            foreach (string file in new[] { "bin/core.dll", "loader/src-tauri/tauri.conf.json" })
                if (!File.Exists(Path.Combine(staging, "PenguLoader", file))) throw new InvalidDataException("视觉组件压缩包缺少必要文件。");
            if (pluginTag == null)
                PenguPluginService.ValidateSource(Path.Combine(staging, "PenguLoader", "extensions", PenguPluginService.PluginId));
            else
            {
                // Do not expose a partially installed Loader if the independent plugin fails verification.
                await InstallPluginAsync(pluginTag, release.PluginDownloadUrl!, release.PluginArchiveSha256!, token).ConfigureAwait(false);
                foreach (string folder in new[] { "bin/plugins", "extensions" })
                {
                    string bundled = Path.Combine(staging, "PenguLoader", folder, PenguPluginService.PluginId);
                    if (Directory.Exists(bundled))
                        foreach (string name in PenguPluginService.Payload) File.Delete(Path.Combine(bundled, name));
                }
            }
            token.ThrowIfCancellationRequested();
            string coreHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(
                Path.Combine(staging, "PenguLoader", "bin", "core.dll"), token).ConfigureAwait(false)));
            File.WriteAllText(Path.Combine(staging, ".archive-sha256"), release.ArchiveSha256);
            File.WriteAllText(Path.Combine(staging, ".core-sha256"), coreHash);
            Directory.Move(staging, destination);
            staging = null;
            return Path.Combine(destination, "PenguLoader");
        }
        finally { if (staging != null && Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    // The plugin cache is shared by all Gitee Loader versions. Only complete, checked releases
    // are moved into the versioned directory. User settings live in the separate active plugins path.
    private async Task InstallPluginAsync(string tag, string url, string hash, CancellationToken token)
    {
        string root = Path.Combine(_root, "plugin-releases");
        string destination = Path.Combine(root, tag);
        if (Directory.Exists(destination))
        {
            if (!hash.Equals(ReadHash(destination, ".archive-sha256"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Gitee 同版本插件的校验值发生变化，已保留原文件。请检查 {destination}");
            ValidatePluginCache(destination);
            return;
        }

        using var archive = await DownloadArchiveAsync(url, hash, 4 * 1024 * 1024, token).ConfigureAwait(false);
        string staging = Path.Combine(root, ".download-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(staging, PenguPluginService.PluginId);
        try
        {
            Directory.CreateDirectory(source);
            foreach (string name in PenguPluginService.Payload)
            {
                token.ThrowIfCancellationRequested();
                string path = $"{PenguPluginService.PluginId}/{name}";
                var entries = archive.Entries.Where(e => e.FullName == path).ToArray();
                if (entries.Length != 1 || entries[0].Length == 0)
                    throw new InvalidDataException($"Gitee 插件包缺少唯一有效的 {name}。");
                string file = Path.Combine(source, name);
                entries[0].ExtractToFile(file);
                File.WriteAllText(Path.Combine(staging, name + ".sha256"), FileHash(file));
            }
            if ("visuals-v" + PenguPluginService.ValidateSource(source) != tag)
                throw new InvalidDataException("Gitee 插件清单版本与发行标签不一致。");
            File.WriteAllText(Path.Combine(staging, ".archive-sha256"), hash);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    internal static string GetPluginDirectory(string loaderDirectory, string? managedRoot = null)
    {
        string root = managedRoot ?? DefaultRoot;
        if (ReadInstalledTag(loaderDirectory, root) == null)
            throw new InvalidOperationException("请在下载中心从 Gitee 安装视觉组件。");
        string plugins = Path.Combine(root, "plugin-releases");
        if (Directory.Exists(plugins))
        {
            string? newest = Directory.EnumerateDirectories(plugins)
                .Select(path => (Path: path, Version: PenguGiteeReleases.ParseVersion(Path.GetFileName(path))))
                .Where(item => item.Version != null).OrderByDescending(item => item.Version).FirstOrDefault().Path;
            if (newest != null) return ValidatePluginCache(newest);
        }
        string legacy = Path.Combine(loaderDirectory, "extensions", PenguPluginService.PluginId);
        PenguPluginService.ValidateSource(legacy);
        return legacy;
    }

    private static string ValidatePluginCache(string directory)
    {
        string source = Path.Combine(directory, PenguPluginService.PluginId);
        if (ReadHash(directory, ".archive-sha256") == null ||
            "visuals-v" + PenguPluginService.ValidateSource(source) != Path.GetFileName(directory) ||
            PenguPluginService.Payload.Any(name => FileHash(Path.Combine(source, name)) != ReadHash(directory, name + ".sha256")))
            throw new InvalidDataException($"Gitee 插件缓存校验失败，请移走损坏目录后重新安装。目录为 {directory}");
        return source;
    }

    private static string FileHash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private async Task<ZipArchive> DownloadArchiveAsync(string url, string hash, int limit, CancellationToken token)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("视觉组件下载包过大。");
        byte[] data = await UpdatePackageService.ReadLimitedAsync(response.Content, limit, token).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Gitee 下载包 SHA-256 校验失败，未更改现有安装。");
        var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
        try
        {
            if (archive.Entries.Count > 100 || archive.Entries.Sum(entry => entry.Length) > limit)
                throw new InvalidDataException("视觉组件压缩包内容异常。");
            return archive;
        }
        catch { archive.Dispose(); throw; }
    }
}
