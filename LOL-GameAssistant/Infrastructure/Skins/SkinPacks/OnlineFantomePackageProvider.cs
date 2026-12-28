using LOL_GameAssistant.Application.Skins;
using System.Security.Cryptography;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 按需单条 fantome 来源：从 manifest.baseUrl + entry.FileName 下载到本地缓存，大小与 SHA256 由 CslolSkinService 再校验。
/// 仅处理单条相对路径，任何路径穿越/超限/校验失败都直接放弃并回退到下一来源。
/// </summary>
internal sealed class OnlineFantomePackageProvider : IFileSkinPackageProvider
{
    private const long MaxFantomeBytes = 256L * 1024 * 1024;
    private static readonly HttpClient Client = CreateClient();
    private readonly string _manifestPath;
    private readonly string _cacheDirectory;
    private string? _baseUrl;
    private bool _baseUrlRead;

    public OnlineFantomePackageProvider(string manifestPath, string cacheDirectory)
    {
        _manifestPath = manifestPath;
        _cacheDirectory = cacheDirectory;
    }

    public string Id => "online-fantome";
    public FileSkinResourceSource Source => FileSkinResourceSource.OnlineFantome;

    public async Task<string?> TryResolveAsync(CslolSkinEntry entry, string? gamePath = null, CancellationToken cancellationToken = default)
    {
        if (!IsSafeEntry(entry)) return null;
        string cached = Path.Combine(_cacheDirectory, entry.Sha256.ToLowerInvariant() + ".fantome");
        if (await IsVerifiedAsync(cached, entry, cancellationToken).ConfigureAwait(false)) return cached;
        string? baseUrl = ReadBaseUrl();
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;

        string relative = string.Join("/", entry.FileName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        if (!Uri.TryCreate(new Uri(baseUrl.TrimEnd('/') + "/"), relative, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return null;

        Directory.CreateDirectory(_cacheDirectory);
        string temp = Path.Combine(_cacheDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength is long advertised && (advertised <= 0 || advertised > MaxFantomeBytes)) return null;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    written += read;
                    if (written > MaxFantomeBytes) return null;
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
                if (written != entry.Size) return null;
            }
            if (!await IsVerifiedAsync(temp, entry, cancellationToken).ConfigureAwait(false)) return null;
            try { File.Move(temp, cached, true); }
            catch (IOException)
            {
                if (await IsVerifiedAsync(cached, entry, cancellationToken).ConfigureAwait(false)) return cached;
                return null;
            }
            return await IsVerifiedAsync(cached, entry, cancellationToken).ConfigureAwait(false) ? cached : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidDataException or TaskCanceledException or UriFormatException or JsonException)
        {
            return null;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private string? ReadBaseUrl()
    {
        if (_baseUrlRead) return _baseUrl;
        _baseUrlRead = true;
        try
        {
            if (!File.Exists(_manifestPath)) return _baseUrl = null;
            using var doc = JsonDocument.Parse(File.ReadAllText(_manifestPath));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("baseUrl", out var value) && value.ValueKind == JsonValueKind.String)
                _baseUrl = value.GetString();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { _baseUrl = null; }
        return _baseUrl;
    }

    private static bool IsSafeEntry(CslolSkinEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.FileName) || entry.FileName.Length > 220) return false;
        if (Path.IsPathRooted(entry.FileName) || entry.FileName.Contains(':') || entry.FileName.Contains('\\')) return false;
        if (entry.Size <= 0 || entry.Size > MaxFantomeBytes) return false;
        if (entry.Sha256.Length != 64 || entry.Sha256.Any(c => !Uri.IsHexDigit(c))) return false;
        return entry.FileName.Split('/').All(part => part.Length > 0 && part is not "." and not ".." && !part.Contains('\0'));
    }

    private static async Task<bool> IsVerifiedAsync(string path, CslolSkinEntry entry, CancellationToken token)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != entry.Size) return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            return actual.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 3 })
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LOL-GameAssistant-FileSkins/1.0");
        return client;
    }
}
