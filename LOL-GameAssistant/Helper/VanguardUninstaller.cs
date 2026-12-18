using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace LOL_GameAssistant.Helper;

/// <summary>检测并调用 Riot Vanguard 官方卸载程序。</summary>
internal static class VanguardUninstaller
{
    private const string DisplayName = "Riot Vanguard";

    public static bool IsInstalled => FindUninstaller() is not null;

    public static string? FindUninstaller()
    {
        string standard = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Riot Vanguard", "uninstall.exe");
        if (File.Exists(standard)) return standard;

        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using RegistryKey? baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using RegistryKey? root = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root is null) continue;
                foreach (string name in root.GetSubKeyNames())
                {
                    using RegistryKey? key = root.OpenSubKey(name);
                    if (!string.Equals(key?.GetValue("DisplayName") as string, DisplayName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string? executable = ParseExecutable(key?.GetValue("UninstallString") as string);
                    if (executable is not null && File.Exists(executable)) return executable;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
            }
        }
        return null;
    }

    /// <summary>启动官方卸载程序（可能触发 UAC），等待其退出并返回退出码。</summary>
    public static async Task<int> UninstallAsync(CancellationToken token = default)
    {
        string uninstaller = FindUninstaller()
            ?? throw new FileNotFoundException("未检测到 Riot Vanguard（未找到 uninstall.exe）。");
        var start = new ProcessStartInfo(uninstaller)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(uninstaller)!,
        };
        using Process? process = Process.Start(start);
        if (process is null) throw new InvalidOperationException("无法启动 Vanguard 卸载程序。");
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        return process.ExitCode;
    }

    private static string? ParseExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string value = Environment.ExpandEnvironmentVariables(command.Trim());
        if (value.StartsWith('"'))
        {
            int end = value.IndexOf('"', 1);
            return end > 1 ? value[1..end] : null;
        }
        int space = value.IndexOf(' ');
        return space > 0 ? value[..space] : value;
    }
}
