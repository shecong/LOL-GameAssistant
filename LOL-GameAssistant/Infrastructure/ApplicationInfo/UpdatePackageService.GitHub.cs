using LOL_GameAssistant.Domain.ApplicationInfo;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

internal sealed partial class UpdatePackageService
{
    private sealed record GithubFile(string Name, string State, long Size, string? Digest);
    private sealed record GithubFiles([property: JsonPropertyName("tag_name")] string Tag, GithubFile[] Assets);

    // 固定仓库和版本。只取附件名和校验数据，下载 URL 由本机构造。
    private async Task<GithubFiles> ReadGithubFilesAsync(UpdateRelease release, CancellationToken ct)
    {
        if (!AppVersion.TryParseTag(release.TagName, out var version) ||
            AppVersion.Normalize(version) != AppVersion.Normalize(release.Version))
            throw new InvalidDataException("GitHub 标签与目标版本不匹配。");
        var url = "https://api.github.com/repos/shecong/LOL-GameAssistant/releases/tags/" +
            Uri.EscapeDataString(release.TagName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await ReadLimitedAsync(response.Content, 512 * 1024, deadline.Token).ConfigureAwait(false);
        var files = JsonSerializer.Deserialize<GithubFiles>(bytes, JsonSerializerOptions.Web);
        if (files?.Tag != release.TagName || files?.Assets == null)
            throw new InvalidDataException("GitHub 发行信息与目标版本不匹配。");
        return files;
    }

    private static GithubFile? PublicFile(GithubFiles files, bool installer)
    {
        var matches = files.Assets.Where(file => file is { State: "uploaded" } &&
            UpdatePlatform.MatchesPublicFile(file.Name, installer)).Take(2).ToArray();
        if (matches.Length > 1) throw new InvalidDataException("GitHub 发行包含多个相同架构的候选文件。");
        return matches.FirstOrDefault();
    }

    private async Task<UpdateManifest> ReadGithubPortableAsync(UpdateRelease release, CancellationToken ct)
    {
        var files = await ReadGithubFilesAsync(release, ct).ConfigureAwait(false);
        var file = PublicFile(files, installer: false)
            ?? throw new InvalidDataException("GitHub 尚未提供当前架构的完整便携包，请选择服务器下载。");
        if (file.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException("GitHub 便携包缺少 SHA256，请选择服务器下载。");
        return new(1, AppVersion.Normalize(release.Version).ToString(3), UpdatePlatform.Current, file.Name, file.Size, digest[7..], "sc助手.exe");
    }

    // 下载中心同时展示安装包和便携包直链。兼容 GitHub 改写的文件名和历史发行。
    internal async Task<(Uri Portable, Uri Installer)> GithubDownloadLinksAsync(UpdateRelease release, CancellationToken ct)
    {
        var files = await ReadGithubFilesAsync(release, ct).ConfigureAwait(false);
        Uri Resolve(bool installer)
        {
            string expected = installer ? UpdatePlatform.Installer(release.Version) : UpdatePlatform.Package(UpdatePlatform.Current);
            string? name = files.Assets.FirstOrDefault(file => file is { State: "uploaded" } && file.Name == expected)?.Name
                ?? PublicFile(files, installer)?.Name;
            return name != null ? AssetUrl(release, name) :
                new Uri("https://github.com/shecong/LOL-GameAssistant/releases/tag/" + Uri.EscapeDataString(release.TagName));
        }
        return (Resolve(false), Resolve(true));
    }
}
