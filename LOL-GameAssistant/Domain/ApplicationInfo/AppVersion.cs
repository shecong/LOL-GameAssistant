using System.Diagnostics.CodeAnalysis;

namespace LOL_GameAssistant.Domain.ApplicationInfo;

/// <summary>版本由 build/Version.props 统一编译进程序集，显示和更新比较使用同一值。</summary>
internal static class AppVersion
{
    public static Version Current => Normalize(typeof(AppVersion).Assembly.GetName().Version ?? new Version(1, 0, 0));

    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    public static bool IsNewer(Version remote, Version local) => Normalize(remote) > Normalize(local);

    // 正式版本是三段数字，程序集版本会补 .0。避免 Version.TryParse 将空白、符号和前导零归并到同一版本。
    internal static bool TryParseRelease(string? text, [NotNullWhen(true)] out Version? version) =>
        TryParseVersion(text, allowTwoParts: false, out version);

    internal static bool TryParseTag(string? tag, [NotNullWhen(true)] out Version? version)
    {
        // GitHub 上也有历史二段标签。只允许一个可选的 v 前缀。
        if (tag is { Length: > 0 } && tag[0] is 'v' or 'V') tag = tag[1..];
        return TryParseVersion(tag, allowTwoParts: true, out version);
    }

    private static bool TryParseVersion(string? text, bool allowTwoParts, [NotNullWhen(true)] out Version? version)
    {
        if (Version.TryParse(text, out var parsed) && parsed.ToString() == text &&
            (allowTwoParts || parsed.Build >= 0) && parsed.Revision <= 0 &&
            parsed.Major < ushort.MaxValue && parsed.Minor < ushort.MaxValue && parsed.Build < ushort.MaxValue)
        {
            version = parsed;
            return true;
        }
        version = null;
        return false;
    }
}
