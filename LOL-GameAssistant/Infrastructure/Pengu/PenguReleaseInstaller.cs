using LOL_GameAssistant.Application.ClientFeatures;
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
        if (selectedTag == null || string.IsNullOrWhiteSpace(debugger)) return false;
        string command = debugger.Trim();
        const string prefix = "rundll32 \"";
        const string suffix = "\", #6000";
        if (!command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !command.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
        string? earlierTag = ReadCoreTag(command[prefix.Length..^suffix.Length]);
        return PenguGiteeReleases.ParseVersion(earlierTag) is { } earlier && earlier < PenguGiteeReleases.ParseVersion(selectedTag);

        string? ReadCoreTag(string core)
        {
            if (!Path.IsPathFullyQualified(core)) return null;
            string? loader = Path.GetDirectoryName(Path.GetDirectoryName(core));
            return loader != null && Path.Combine(loader, "bin", "core.dll").Equals(core, StringComparison.OrdinalIgnoreCase)
                ? ReadInstalledTag(loader, managedRoot) : null;
        }
    }

    internal async Task<string> InstallAsync(PenguGiteeRelease release, CancellationToken token = default)
    {
        if (PenguGiteeReleases.ParseVersion(release.Tag) is not { } version ||
            release.DownloadUrl != PenguGiteeReleases.AssetUrl(release.Tag, $"PenguLoader-sc-assistant-headless-v{version}-win-x64.zip") ||
            !PenguGiteeReleases.IsSha256(release.ArchiveSha256))
            throw new InvalidDataException("Gitee 发行版信息无效。");
        await Gate.WaitAsync(token).ConfigureAwait(false);
        string? staging = null;
        try
        {
            Directory.CreateDirectory(_root);
            string destination = Path.Combine(_root, release.Tag);
            if (Directory.Exists(destination))
            {
                // Plugin settings may have changed since extraction; verify the immutable core.
                string core = Path.Combine(destination, "PenguLoader", "bin", "core.dll");
                string? recordedCore = ReadHash(destination, ".core-sha256");
                if (recordedCore == null && LegacyHashes.TryGetValue(release.Tag, out var legacy) &&
                    legacy.Archive.Equals(release.ArchiveSha256, StringComparison.OrdinalIgnoreCase)) recordedCore = legacy.Core;
                if (recordedCore != null && File.Exists(core) &&
                    string.Equals(ReadHash(destination, ".archive-sha256"), release.ArchiveSha256, StringComparison.OrdinalIgnoreCase) &&
                    Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(core, token).ConfigureAwait(false)))
                        .Equals(recordedCore, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(destination, "PenguLoader");
                throw new IOException("Gitee 组件目录不完整，请选择其他本地目录，或移走损坏目录后重新安装。");
            }
            using var response = await _http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            const int maxBytes = 32 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("视觉组件下载包过大。");
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            byte[] buffer = new byte[81920];
            int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + count > maxBytes) throw new InvalidDataException("视觉组件下载包过大。");
                bytes.Write(buffer, 0, count);
            }
            if (!Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)))
                .Equals(release.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Gitee 下载包 SHA-256 校验失败，未更改现有安装。");
            bytes.Position = 0;
            using var archive = new ZipArchive(bytes, ZipArchiveMode.Read);
            if (archive.Entries.Count > 100 || archive.Entries.Sum(entry => entry.Length) > maxBytes)
                throw new InvalidDataException("视觉组件压缩包内容异常。");
            staging = Path.Combine(_root, ".download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            // ExtractToDirectory rejects entries that escape the destination.
            archive.ExtractToDirectory(staging);
            foreach (string file in new[] { "bin/core.dll", "loader/src-tauri/tauri.conf.json", "extensions/lol-game-assistant-visuals/index.js" })
                if (!File.Exists(Path.Combine(staging, "PenguLoader", file))) throw new InvalidDataException("视觉组件压缩包缺少必要文件。");
            token.ThrowIfCancellationRequested();
            string coreHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(
                Path.Combine(staging, "PenguLoader", "bin", "core.dll"), token).ConfigureAwait(false)));
            File.WriteAllText(Path.Combine(staging, ".archive-sha256"), release.ArchiveSha256);
            File.WriteAllText(Path.Combine(staging, ".core-sha256"), coreHash);
            Directory.Move(staging, destination);
            staging = null;
            return Path.Combine(destination, "PenguLoader");
        }
        finally
        {
            try
            {
                if (staging != null && Path.GetFullPath(staging).StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(staging, true);
            }
            finally { Gate.Release(); }
        }
    }
}