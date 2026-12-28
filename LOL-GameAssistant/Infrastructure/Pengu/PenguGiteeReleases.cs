using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LOL_GameAssistant.Infrastructure.Pengu;

internal static class PenguGiteeReleases
{
    internal const string ReleasePage = "https://gitee.com/sc_c/PenguLoader/releases";
    private const string ApiPage = "https://gitee.com/api/v5/repos/sc_c/PenguLoader/releases?per_page=100&page=";
    private const string Prefix = "visuals-v";
    internal static readonly HttpClient Http = new(NetworkTrafficService.Handler(NetworkModule.Updates)) { Timeout = TimeSpan.FromMinutes(2) };

    internal static Version? ParseVersion(string? tag) => tag != null && tag.StartsWith(Prefix, StringComparison.Ordinal)
        && Version.TryParse(tag[Prefix.Length..], out var version) && version.Build >= 0 && version.Revision < 0
        && tag == Prefix + version ? version : null;

    internal static bool IsUpdateAvailable(string? installedTag, string latestTag) =>
        ParseVersion(installedTag) is { } installed && ParseVersion(latestTag) is { } latest && installed < latest;

    internal static bool IsUpdateAvailable(string? installedTag, string? installedPluginVersion, PenguGiteeRelease latest) =>
        IsUpdateAvailable(installedTag, latest.Tag) ||
        (Version.TryParse(installedPluginVersion, out var installed) &&
         Version.TryParse(latest.PluginVersion, out var available) && installed < available);

    internal static string AssetUrl(string tag, string file) => $"{ReleasePage}/download/{tag}/{file}";

    internal static string PluginFile(Version version) => $"{PenguPluginService.PluginId}-v{version}.zip";

    private sealed record Candidate(Version Version, string Tag, string Package, string Checksum);

    internal static async Task<PenguGiteeRelease> GetLatestAsync(HttpClient http, CancellationToken token)
    {
        Candidate? loader = null, plugin = null;
        for (int page = 1; ; page++)
        {
            var bytes = await ReadAsync(http, ApiPage + page, 2 * 1024 * 1024, token).ConfigureAwait(false);
            var releases = JsonSerializer.Deserialize<Release[]>(bytes) ?? throw new InvalidDataException("Gitee 未返回发行版列表。");
            foreach (var release in releases)
            {
                if (release.Prerelease || release.Draft || ParseVersion(release.Tag) is not { } version) continue;
                string package = $"PenguLoader-sc-assistant-headless-v{version}-win-x64.zip";
                string? download = FindAsset(release, package);
                string? checksum = FindAsset(release, "SHA256SUMS.txt");
                if (checksum == null) continue;
                if (download != null && (loader == null || version > loader.Version))
                    loader = new(version, release.Tag, download, checksum);
                if ((plugin == null || version > plugin.Version) && FindAsset(release, PluginFile(version)) is { } pluginUrl)
                    plugin = new(version, release.Tag, pluginUrl, checksum);
            }
            if (releases.Length < 100) break;
        }

        if (loader == null) throw new InvalidDataException("Gitee 没有提供带 SHA-256 校验文件的 Windows x64 正式版。");
        string checksums = await ReadChecksumsAsync(loader.Checksum).ConfigureAwait(false);
        var result = new PenguGiteeRelease(loader.Tag, loader.Package, $"{ReleasePage}/tag/{loader.Tag}",
            GetHash(checksums, loader.Package));
        // Older combined releases included the plugin in the Loader archive.
        if (plugin == null) return result;
        if (plugin.Checksum != loader.Checksum)
            checksums = await ReadChecksumsAsync(plugin.Checksum).ConfigureAwait(false);
        return result with
        {
            ReleasePageUrl = plugin.Version > loader.Version ? $"{ReleasePage}/tag/{plugin.Tag}" : result.ReleasePageUrl,
            PluginVersion = plugin.Version.ToString(),
            PluginDownloadUrl = plugin.Package,
            PluginArchiveSha256 = GetHash(checksums, plugin.Package)
        };

        async Task<string> ReadChecksumsAsync(string url) =>
            System.Text.Encoding.UTF8.GetString(await ReadAsync(http, url, 64 * 1024, token).ConfigureAwait(false)).TrimStart('\uFEFF');
    }

    private static string GetHash(string checksums, string package)
    {
        string name = Path.GetFileName(new Uri(package).AbsolutePath);
        var hashes = checksums.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].TrimStart('*') == name).Select(parts => parts[0]).ToArray();
        if (hashes.Length != 1 || !IsSha256(hashes[0])) throw new InvalidDataException("Gitee 校验文件缺少唯一有效的安装包 SHA-256。");
        return hashes[0].ToLowerInvariant();
    }

    internal static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static string? FindAsset(Release release, string name)
    {
        string expected = AssetUrl(release.Tag, name);
        return release.Assets?.Any(asset => asset.Name == name && asset.Url == expected) == true ? expected : null;
    }

    private static async Task<byte[]> ReadAsync(HttpClient http, string url, int maxBytes, CancellationToken token)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await UpdatePackageService.ReadLimitedAsync(response.Content, maxBytes, token).ConfigureAwait(false);
    }

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string Tag,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("assets")] Asset[]? Assets);

    private sealed record Asset(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("browser_download_url")] string Url);
}
