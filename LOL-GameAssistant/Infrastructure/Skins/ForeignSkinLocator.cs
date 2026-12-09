using LOL_GameAssistant.Application.Skins;
using System.Diagnostics;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>外服客户端定位：把用户输入规范化为 Game 目录，并在常见位置回退搜索。</summary>
internal static class ForeignSkinLocator
{
    internal const string GameExecutableName = "League of Legends.exe";
    private const string GameFolderName = "Game";
    private static readonly string[] ClientFolderNames = ["League of Legends", "英雄联盟", "英雄联盟（含经典模式）"];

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
            if (HasGameExecutable(trimmed)) return Path.GetFullPath(trimmed);
            string game = Path.Combine(trimmed, GameFolderName);
            if (HasGameExecutable(game)) return Path.GetFullPath(game);
            // 安装根目录 → League of Legends\Game
            foreach (string client in ClientFolderNames)
            {
                string candidate = Path.Combine(trimmed, client, GameFolderName);
                if (HasGameExecutable(candidate)) return Path.GetFullPath(candidate);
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
        if (!HasGameExecutable(gameDirectory)) return ForeignSkinTarget.Empty;
        string executable = Path.Combine(gameDirectory, GameExecutableName);
        string version = "";
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(executable);
            version = info.FileVersion ?? info.ProductVersion ?? "";
        }
        catch (Exception) { }
        // 外服客户端由 Riot 直营启动器安装，国服走 WeGame / Tencent / TCLS。
        string normalized = gameDirectory.Replace('/', '\\').ToLowerInvariant();
        bool global = !normalized.Contains("wegame") && !normalized.Contains("tencent") && !normalized.Contains("腾讯");
        return new ForeignSkinTarget(gameDirectory, executable, version, global);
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
