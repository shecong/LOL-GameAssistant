using LOL_GameAssistant.Application.Skins;
using System.Diagnostics;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>外服客户端定位：把用户输入规范化为 Game 目录，并在常见位置回退搜索。</summary>
internal static class ForeignSkinLocator
{
    internal const string GameExecutableName = "League of Legends.exe";
    private const string GameFolderName = "Game";
    private static readonly string[] ClientFolderNames = ["League of Legends", "英雄联盟"];

    /// <summary>排除明显的国服安装。目录名称本身不能证明是 Riot 客户端。</summary>
    internal static bool LooksLikeChinaClient(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string directory = path.Trim().Trim('"').Replace('/', '\\');
        if (directory.Contains("WeGame", StringComparison.OrdinalIgnoreCase)
            || directory.Contains("Tencent", StringComparison.OrdinalIgnoreCase)
            || directory.Contains(@"\TCLS\", StringComparison.OrdinalIgnoreCase)
            || directory.Contains("腾讯", StringComparison.Ordinal)
            || directory.Contains("英雄联盟（含经典模式）", StringComparison.Ordinal))
            return true;

        // 自定义安装目录里也可能有与 Game 同级的国服 TCLS 启动器。
        if (File.Exists(directory)) directory = Path.GetDirectoryName(directory) ?? "";
        directory = Path.TrimEndingDirectorySeparator(directory);
        if (directory.Length == 0) return false;
        if (string.Equals(Path.GetFileName(directory), GameFolderName, StringComparison.OrdinalIgnoreCase))
            directory = Path.GetDirectoryName(directory) ?? directory;
        return File.Exists(Path.Combine(directory, "TCLS", "client.exe"));
    }

    private static string? FindGameDirectory(string directory)
    {
        if (!HasGameExecutable(directory)) return null;
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return LooksLikeChinaClient(fullPath) ? null : fullPath;
    }

    /// <summary>把 exe、Game 目录或安装根目录统一成 Game 目录；无法识别返回 null。</summary>
    internal static string? NormalizeGameDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim().Trim('"');
        try
        {
            if (File.Exists(trimmed))
            {
                string? directory = Path.GetDirectoryName(trimmed);
                return directory is null ? null : NormalizeGameDirectory(directory);
            }
            if (!Directory.Exists(trimmed)) return null;
            string? game = FindGameDirectory(trimmed) ?? FindGameDirectory(Path.Combine(trimmed, GameFolderName));
            if (game is not null) return game;
            // 安装根目录 → League of Legends\Game
            foreach (string client in ClientFolderNames)
            {
                string candidate = Path.Combine(trimmed, client, GameFolderName);
                if (FindGameDirectory(candidate) is { } found) return found;
            }
            return null;
        }
        catch (Exception) { return null; }
    }

    internal static bool HasGameExecutable(string directory)
    {
        try { return File.Exists(Path.Combine(directory, GameExecutableName)); }
        catch (Exception) { return false; }
    }

    internal static ForeignSkinTarget Describe(string gameDirectory)
    {
        if (!HasGameExecutable(gameDirectory) || LooksLikeChinaClient(gameDirectory)) return ForeignSkinTarget.Empty;
        string executable = Path.Combine(gameDirectory, GameExecutableName);
        string version = "";
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(executable);
            version = info.FileVersion ?? info.ProductVersion ?? "";
        }
        catch (Exception) { }
        return new ForeignSkinTarget(gameDirectory, executable, version, true);
    }

    /// <summary>按「手动指定 → 常见根目录 → 各盘符常见布局」的顺序查找 Game 目录。</summary>
    internal static string? Detect(string? preferred = null)
    {
        string? normalized = NormalizeGameDirectory(preferred);
        if (normalized is not null) return normalized;

        foreach (string candidate in EnumerateCandidates())
        {
            string? found = NormalizeGameDirectory(candidate);
            if (found is not null) return found;
        }
        return null;
    }

    private static IEnumerable<string> EnumerateCandidates()
    {
        var roots = new List<string>();
        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) roots.Add(value);
        }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                roots.Add(drive.RootDirectory.FullName);
            }
        }
        catch (Exception) { }

        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (string layout in new[] { "Riot Games", "Games\\Riot Games", "game\\Riot Games", "Program Files\\Riot Games" })
            {
                foreach (string client in ClientFolderNames)
                    yield return Path.Combine(root, layout, client);
            }
        }
    }
}
