using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Lounge;
using System.Security.Cryptography;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Companion;

internal sealed record CompanionSettings(string ServerUrl, bool Enabled = false, string ProtectedIdentity = "",
    string ProtectedGrant = "")
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "companion.json");

    internal static CompanionSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath) &&
                JsonSerializer.Deserialize<CompanionSettings>(File.ReadAllText(SettingsPath)) is { ServerUrl.Length: > 0 } saved)
                return saved;

            string file = Path.Combine(LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot, "companion-server.txt");
            string? url = Environment.GetEnvironmentVariable("LOL_COMPANION_SERVER");
            if (string.IsNullOrWhiteSpace(url) && File.Exists(file)) url = File.ReadAllText(file).Trim();
            if (!string.IsNullOrWhiteSpace(url)) return new(url.Trim());
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            // 配置不可读时保持关闭，不能凭默认地址自动创建或迁移身份。
            return new("");
        }
        // 手机伴侣走独立 HTTPS 入口，休息室仍使用原来的 HTTP 端口。
        string lounge = LoungeSettings.Load().ServerUrl;
        return new(lounge.TrimEnd('/') == LoungeSettings.DefaultServerUrl
            ? "https://159.75.148.241" : lounge);
    }

    internal static string Validate(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) || !string.IsNullOrEmpty(url.UserInfo) ||
            !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment) ||
            url.Port == 0 || url.Host.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':' or '[' or ']')) ||
            url.AbsolutePath.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or '~')) ||
            !(url.Scheme == "https" || (url.Scheme == "http" && url.Host is "localhost" or "127.0.0.1" or "[::1]")))
            throw new ArgumentException("请填写 HTTPS 服务器地址。仅本机开发可用 HTTP，公网 HTTP 不会传送配对信息。");
        return url.AbsoluteUri.TrimEnd('/');
    }

    // 凭据同时绑定 Windows 用户和服务器地址。编辑配置文件不能把原有凭据转发给另一台服务器。
    internal string ReadToken()
    {
        string identity = SettingSecretProtector.Unprotect(ProtectedIdentity);
        string prefix = ServerUrl + "\n";
        return identity.StartsWith(prefix, StringComparison.Ordinal) && identity.Length == prefix.Length + 64
            ? identity[prefix.Length..] : "";
    }

    internal CompanionSettings Enable(string value)
    {
        string url = Validate(value);
        if (url == ServerUrl && ReadToken().Length == 64) return this with { Enabled = true };
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return new(url, true, SettingSecretProtector.Protect(url + "\n" + token));
    }

    internal static bool ValidBinding(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigit);

    // 服务器只分配绑定标识。授权依赖 Windows 用户、此服务器和本机身份，不信任手机名称或服务器提交的开关。
    private string Prefix(string bindingId) => $"companion-grant-v1\n{ServerUrl}\n{ProtectedIdentity}\n{bindingId}\n";

    internal CompanionSettings WithGrant(string id, bool match, bool skin)
    {
        if (!match && !skin) return this with { ProtectedGrant = "" };
        if (!ValidBinding(id) || ReadToken().Length != 64) throw new InvalidOperationException("设备身份无效，请重新连接。");
        string flags = (match ? "M" : "-") + (skin ? "S" : "-");
        return this with { ProtectedGrant = SettingSecretProtector.Protect(Prefix(id) + flags) };
    }

    internal (bool Match, bool Skin) Permissions(string? id)
    {
        if (string.IsNullOrEmpty(ProtectedGrant) || !ValidBinding(id)) return default;
        string value = SettingSecretProtector.Unprotect(ProtectedGrant);
        string prefix = Prefix(id!);
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return default;
        return value[prefix.Length..] switch
        {
            "MS" => (true, true), "M-" => (true, false), "-S" => (false, true), _ => default
        };
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, SettingsPath, true);
    }
}
