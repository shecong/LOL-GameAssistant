using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.Diagnostics;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>只读探测游戏目录、英雄 WAD、工具链与已安装资源，供 FileSkinModePlanner 生成模式计划。</summary>
internal static class FileSkinEnvironmentProbe
{
    internal static FileSkinEnvironmentSnapshot Probe(string? gameDirectory, string resourceRoot, string workRoot, bool gameRunning)
    {
        string dir = string.IsNullOrWhiteSpace(gameDirectory) ? "" : Path.GetFullPath(gameDirectory);
        string exe = dir.Length == 0 ? "" : Path.Combine(dir, "League of Legends.exe");
        bool exeFound = exe.Length > 0 && File.Exists(exe);
        string exeVersion = "";
        if (exeFound)
        {
            try { exeVersion = FileVersionInfo.GetVersionInfo(exe).FileVersion ?? ""; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { exeFound = false; }
        }

        string manifestPath = Path.Combine(resourceRoot, "Data", "Skins", "manifest.json");
        string expectedPatch = "", baseUrl = "", resourceVersion = "";
        var champions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(manifestPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("patch", out var patch) && patch.ValueKind == JsonValueKind.String)
                        expectedPatch = patch.GetString() ?? "";
                    if (root.TryGetProperty("baseUrl", out var baseValue) && baseValue.ValueKind == JsonValueKind.String)
                        baseUrl = baseValue.GetString() ?? "";
                    if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in files.EnumerateArray())
                            if (item.ValueKind == JsonValueKind.Object &&
                                item.TryGetProperty("championKey", out var key) && key.ValueKind == JsonValueKind.String &&
                                key.GetString() is { Length: > 0 } champion)
                                champions.Add(champion);
                    }
                }
            }
            string versionFile = Path.Combine(resourceRoot, "resource-version.json");
            if (File.Exists(versionFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(versionFile));
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                    resourceVersion = v.GetString() ?? "";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }

        bool tools = ExistsNonEmpty(Path.Combine(resourceRoot, "Tools", "Cslol", "mod-tools.exe"))
            && ExistsNonEmpty(Path.Combine(resourceRoot, "Tools", "Cslol", "cslol-dll.dll"))
            && File.Exists(manifestPath);
        bool hashes = ExistsNonEmpty(Path.Combine(resourceRoot, "Tools", "Cslol", "hashes.game.txt"));
        bool skinLibrary = Directory.Exists(Path.Combine(resourceRoot, "Data", "Skins", "skinlib"));
        bool legacyPackage = File.Exists(Path.Combine(resourceRoot, "Data", "Skins", "skins.plskin"));
        bool compactV2 = PlskinV2PackageStore.IsV2(Path.Combine(resourceRoot, "Data", "Skins", "skins.plskin"));
        bool verified = false;
        try { verified = PackAudit.Selected(workRoot) != null; }
        catch (Exception error) when (CslolSkinService.IsResourceError(error)) { }

        string[] parts = expectedPatch.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string prefix = parts.Length >= 2 ? parts[0] + "." + parts[1] + "." : expectedPatch;
        bool versionMatches = exeFound && prefix.Length > 0 &&
            exeVersion.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        var missing = new List<string>();
        int present = 0;
        if (exeFound && dir.Length > 0)
        {
            string championsDir = Path.Combine(dir, "DATA", "FINAL", "Champions");
            foreach (string champion in champions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string path = Path.Combine(championsDir, champion + ".wad.client");
                if (!File.Exists(path)) { missing.Add(champion); continue; }
                try
                {
                    using var wad = GameWad.OpenRead(path);
                    if (wad.Count == 0) missing.Add(champion); else present++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                { missing.Add(champion); }
            }
        }
        else missing.AddRange(champions);

        FileSkinClientState state;
        if (!exeFound) state = FileSkinClientState.MissingGame;
        else if (!tools || !hashes) state = FileSkinClientState.ToolsMismatch;
        else if (!versionMatches) state = FileSkinClientState.VersionMismatch;
        else if (missing.Count > 0) state = FileSkinClientState.Incomplete;
        else state = FileSkinClientState.Complete;

        long free = 0;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(workRoot));
            if (!string.IsNullOrEmpty(root) && DriveInfo.GetDrives().Any(d => string.Equals(d.Name, root, StringComparison.OrdinalIgnoreCase)))
                free = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }

        return new FileSkinEnvironmentSnapshot(
            dir, exeFound, exeFound, exeVersion, expectedPatch, versionMatches, state,
            champions.Count, present, missing, tools, hashes, verified, compactV2, skinLibrary, legacyPackage,
            !string.IsNullOrWhiteSpace(baseUrl), gameRunning, free, resourceVersion);
    }

    private static bool ExistsNonEmpty(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
