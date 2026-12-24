using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>浏览器、自动应用及资源生成共用的目录选择规则。</summary>
internal static class FileSkinGamePath
{
    internal static string? Resolve(string? configured, string? client)
    {
        // 已明确指定的目录失效时不自动切换到另一份游戏安装。
        string? input = string.IsNullOrWhiteSpace(configured) ? client : configured;
        if (string.IsNullOrWhiteSpace(input)) return null;
        string path = input.Trim().Trim('"');
        if (!Directory.Exists(path) && !File.Exists(path)) return null;
        string? game = CslolSkinService.ResolveGameDirectory(path);
        return game is null ? null : Path.TrimEndingDirectorySeparator(game);
    }

    // 网吧的盘符映射或上层目录联接可能使同一份安装有两个路径。只在路径不同时核对磁盘文件。
    internal static bool? SameInstallation(string selected, string active)
    {
        if (string.Equals(selected, active, StringComparison.OrdinalIgnoreCase)) return true;
        if (!OperatingSystem.IsWindows()) return null;
        var buffer = new char[32768];
        string? FinalPath(string directory)
        {
            using var handle = File.OpenHandle(Path.Combine(directory, "League of Legends.exe"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : null;
        }
        string? left = FinalPath(selected), right = FinalPath(active);
        if (left == null || right == null) return null;
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint capacity, uint flags);
}
