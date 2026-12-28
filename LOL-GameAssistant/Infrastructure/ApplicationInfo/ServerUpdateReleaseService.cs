using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

/// <summary>可选静态服务器优先，检查失败时沿用 GitHub。下载地址固定到版本目录。</summary>
internal sealed class ServerUpdateReleaseService : IUpdateReleaseService
{
    private static readonly HttpClient SharedClient = new(NetworkTrafficService.Handler(NetworkModule.Updates)) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly HttpClient _client;
    private readonly IUpdateReleaseService _github;
    private readonly string _configPath;
    private readonly TimeSpan _serverTimeout;

    public ServerUpdateReleaseService() : this(SharedClient, new GitHubUpdateReleaseService(),
        Path.Combine(AppContext.BaseDirectory, "update-source.json"))
    { }

    internal ServerUpdateReleaseService(HttpClient client, IUpdateReleaseService github, string configPath, TimeSpan? serverTimeout = null)
    {
        _client = client;
        _github = github;
        _configPath = configPath;
        _serverTimeout = serverTimeout ?? TimeSpan.FromSeconds(10);
    }

    private static UpdateRelease CreateRelease(UpdateIndex index, Version latest)
    {
        var release = CreateRelease(latest);
        if (index.ReleaseHistory is not { Count: > 0 })
            return release with { ReleaseNotes = index.ReleaseNotes ?? "" };

        var entries = new SortedDictionary<Version, string>();
        if (!string.IsNullOrWhiteSpace(index.ReleaseNotes))
            entries[latest] = index.ReleaseNotes;

        foreach (var item in index.ReleaseHistory ?? [])
        {
            if (item != null && !string.IsNullOrWhiteSpace(item.Notes)
                && Version.TryParse(item.Version, out var version) && version.Build >= 0
                && version.Revision == -1 && version <= latest)
                entries[version] = item.Notes.Trim();
        }

        var history = entries.Reverse().Select(e => new UpdateHistoryEntry(e.Key.ToString(), e.Value)).ToArray();
        return release with
        {
            History = history,
            ReleaseNotes = string.Join("\n\n", history.Select(e => $"v{e.Version}\n{e.Notes}"))
        };
    }

    private static async Task<(Uri? Server, bool AllowHttp)> ReadServerAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return (null, false);
        if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("下载源配置过大。");
        using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
        string? address = settings.RootElement.GetProperty("serverBaseUrl").GetString();
        bool allowHttp = settings.RootElement.TryGetProperty("allowHttp", out var httpSetting) && httpSetting.GetBoolean();
        if (string.IsNullOrWhiteSpace(address)) return (null, false);
        var server = new Uri(address.TrimEnd('/') + "/", UriKind.Absolute);
        ValidateServerUrl(server, allowHttp);
        return (server, allowHttp);
    }

    // 修复只取已安装版本的资源，不能跟随 latest 指向尚未安装的模型。
    internal static async Task<UpdateRelease> InstalledReleaseAsync(string installDirectory, CancellationToken ct)
    {
        var version = new Version(AppVersion.Current.ToString(3));
        var release = CreateRelease(version);
        try
        {
            var (server, allowHttp) = await ReadServerAsync(Path.Combine(installDirectory, "update-source.json"), ct).ConfigureAwait(false);
            return server == null ? release : release with { ServerManifestUrl = VersionManifest(server, version), AllowHttpServer = allowHttp };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
        {
            RuntimeDiagnostics.Report("OCR 修复", "读取下载源失败，尝试 GitHub", ex.Message);
            return release;
        }
    }

    public async Task<UpdateRelease?> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uri? server = null;
        bool allowHttp = false;
        try
        {
            (server, allowHttp) = await ReadServerAsync(_configPath, cancellationToken).ConfigureAwait(false);
            if (server != null)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(_serverTimeout);
                using var response = await _client.GetAsync(new Uri(server, "update.json"),
                    HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                byte[] bytes = await UpdatePackageService.ReadLimitedAsync(response.Content, 64 * 1024, deadline.Token).ConfigureAwait(false);
                var config = JsonSerializer.Deserialize<UpdateIndex>(bytes, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidDataException("服务器更新配置为空。");
                if (config.SchemaVersion != 1 || !Version.TryParse(config.Version, out var version) || version.Build < 0 || version.Revision > 0)
                    throw new InvalidDataException("服务器索引格式或版本号无效。");
                var release = CreateRelease(config, version);
                return release with { ServerManifestUrl = VersionManifest(server, version), AllowHttpServer = allowHttp };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
            or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
        {
            // 无效的本地设置不能阻止程序启动，也不能禁用原有 GitHub 检查。
            Helper.RuntimeDiagnostics.Report("软件更新", "服务器检查失败，尝试 GitHub", ex.Message);
            if (server != null)
            {
                try { ValidateServerUrl(server, allowHttp); }
                catch (InvalidDataException) { server = null; }
            }
        }
        var fallback = await _github.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        return fallback == null || server == null ? fallback
            : fallback with { ServerManifestUrl = VersionManifest(server, fallback.Version), PreferServerDownload = false, AllowHttpServer = allowHttp };
    }

    private static UpdateRelease CreateRelease(Version version) => new(version, "v" + version,
        "https://github.com/shecong/LOL-GameAssistant/releases", "");

    private static Uri VersionManifest(Uri server, Version version) =>
        new(server, "v" + (version.Revision > 0 ? version.ToString()
            : new Version(version.Major, version.Minor, Math.Max(0, version.Build)).ToString(3)) + "/" + UpdatePlatform.Current + "/update.json");

    internal static void ValidateServerUrl(Uri url, bool allowHttp = false)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttps &&
            !(url.Scheme == Uri.UriSchemeHttp && (url.IsLoopback || allowHttp))) ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
            throw new InvalidDataException("服务器地址必须是 HTTPS 地址；HTTP 需显式设置 allowHttp。本机测试允许 HTTP。地址不能包含账号、查询参数或片段。");
    }
}
