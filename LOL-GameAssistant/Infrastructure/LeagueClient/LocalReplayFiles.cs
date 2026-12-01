using Microsoft.VisualBasic.FileIO;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

internal static class LocalReplayFiles
{
    internal static string? Find(string directory, long gameId)
    {
        if (gameId <= 0 || string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            return null;
        string suffix = "-" + gameId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".rofl";
        string? match = null;
        foreach (string path in Directory.EnumerateFiles(directory, "*.rofl", System.IO.SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(path);
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || name.Length == suffix.Length ||
                !name.AsSpan(0, name.Length - suffix.Length).ToString().All(char.IsAsciiLetterOrDigit) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
            if (match != null) return null;
            match = path;
        }
        return match;
    }

    internal static void Recycle(string directory, long gameId, string expectedPath)
    {
        string? current = Find(directory, gameId);
        if (!string.Equals(current, expectedPath, StringComparison.OrdinalIgnoreCase))
            throw new IOException("回放文件已变动，请刷新后重试。");
        FileSystem.DeleteFile(expectedPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }
}
