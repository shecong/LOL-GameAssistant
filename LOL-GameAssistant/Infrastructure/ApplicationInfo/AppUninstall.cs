using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

internal static class AppUninstall
{
    internal const string RegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{79768BC4-A36C-443F-A52A-10513520C82B}_is1";

    internal static string? Find(string installDirectory)
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var key = RegistryKey.OpenBaseKey(hive, view);
            using var entry = key.OpenSubKey(RegistryPath);
            if (ValidateCommand(entry?.GetValue("UninstallString") as string, installDirectory) is { } executable)
                return executable;
        }
        return null;
    }

    internal static string? ValidateCommand(string? command, string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string path = command.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path) || path.IndexOf('"') >= 0) return null;
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory));
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(Path.GetFileName(path), @"\Aunins[0-9]+\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            !File.Exists(path) || !File.Exists(Path.ChangeExtension(path, ".dat")) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return null;
        return path;
    }

    internal static bool Start(string executable)
    {
        using var process = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        return process != null;
    }
}
