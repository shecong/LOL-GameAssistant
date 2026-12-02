using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>一个英雄的覆盖层基座：一份完整 WAD + 每次换肤追加的 chunk。</summary>
public sealed record ChampionBase(
    string ChampionKey, string Directory, string OverlayDirectory, string Stamp,
    string SeedSha256, int Patches, long BytesAppended, DateTimeOffset UpdatedAt, string[] Mods)
{
    public int FormatVersion { get; init; }

    public bool Matches(string stamp) => Stamp.Length > 0 && string.Equals(Stamp, stamp, StringComparison.Ordinal);
}

/// <summary>
/// 基座目录：<c>%LOCALAPPDATA%\LOL-GameAssistant\Cslol\champions\&lt;英雄&gt;\overlay\…</c>。
/// 与按皮肤建的 overlay-cache 分开，回收单位是英雄。
/// </summary>
public sealed class ChampionBaseStore(string root)
{
    private const int PublishedFormat = 1;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static readonly object WriteGate = new();

    public string Root { get; } = Path.GetFullPath(root);

    public ChampionBase? Read(string championKey)
    {
        string directory = DirectoryOf(championKey);
        string meta = Path.Combine(directory, "base.json");
        try
        {
            if (!File.Exists(meta) || new FileInfo(meta).Length > 65536) return null;
            var info = JsonSerializer.Deserialize<ChampionBase>(File.ReadAllText(meta), Json);
            if (info?.FormatVersion != PublishedFormat ||
                !string.Equals(info.Directory, directory, StringComparison.OrdinalIgnoreCase) ||
                !IsPublishedOverlay(directory, info.OverlayDirectory)) return null;
            return info;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>发布已经校验的覆盖层；构建中或失败时不会覆盖当前缓存指针。</summary>
    public ChampionBase Publish(string championKey, string stamp, string seedSha256, string mods, string stagedOverlay)
    {
        string directory = DirectoryOf(championKey);
        Directory.CreateDirectory(directory);
        string overlay = Path.Combine(directory, "overlay-" + Guid.NewGuid().ToString("N"));
        var info = new ChampionBase(championKey, directory, overlay, stamp, seedSha256, 0, 0, DateTimeOffset.UtcNow, [mods])
        { FormatVersion = PublishedFormat };
        Directory.Move(stagedOverlay, overlay);
        try { Write(directory, info); }
        catch { TryDelete(overlay); throw; }
        return info;
    }

    public void CleanupPrevious(ChampionBase current, string pinnedOverlay)
    {
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(current.Directory, "overlay*"))
                if ((IsPublishedOverlay(current.Directory, directory) || Path.GetFileName(directory) == "overlay") &&
                    !string.Equals(directory, current.OverlayDirectory, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(directory, pinnedOverlay, StringComparison.OrdinalIgnoreCase))
                    TryDelete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsPublishedOverlay(string directory, string? overlay) =>
        overlay is not null && string.Equals(Path.GetDirectoryName(overlay), directory, StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(overlay) is { } name && name.StartsWith("overlay-", StringComparison.Ordinal) &&
        Guid.TryParseExact(name[8..], "N", out _);

    private static void TryDelete(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0) Directory.Delete(directory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>换肤成功后在元数据里记账，并刷新最后使用时间。</summary>
    public ChampionBase Record(ChampionBase info, int patched, long appended)
    {
        var updated = info with
        {
            Patches = info.Patches + patched,
            BytesAppended = info.BytesAppended + appended,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        Write(info.Directory, updated);
        return updated;
    }

    public IReadOnlyList<ChampionBase> List()
    {
        if (!Directory.Exists(Root)) return [];
        var list = new List<ChampionBase>();
        foreach (string directory in Directory.EnumerateDirectories(Root))
        {
            string meta = Path.Combine(directory, "base.json");
            if (!File.Exists(meta)) continue;
            try
            {
                var info = JsonSerializer.Deserialize<ChampionBase>(File.ReadAllText(meta), Json);
                if (info is not null && info.OverlayDirectory.Length > 0) list.Add(info);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return list;
    }

    public long TotalBytes()
    {
        long bytes = 0;
        foreach (ChampionBase info in List())
            foreach (string file in Directory.EnumerateFiles(info.Directory, "*", SearchOption.AllDirectories))
                try { bytes += new FileInfo(file).Length; } catch (IOException) { }
        return bytes;
    }

    /// <summary>按最后使用时间裁到预算内；正在用的英雄固定保留。</summary>
    public void Prune(long budgetBytes, string keepChampionKey)
    {
        long left = budgetBytes;
        foreach (ChampionBase info in List().OrderByDescending(item => item.UpdatedAt))
        {
            long size = 0;
            foreach (string file in Directory.EnumerateFiles(info.Directory, "*", SearchOption.AllDirectories))
                try { size += new FileInfo(file).Length; } catch (IOException) { }
            bool pinned = string.Equals(info.ChampionKey, keepChampionKey, StringComparison.OrdinalIgnoreCase);
            if (pinned) { left -= size; continue; }
            if (size > left)
            {
                try { Directory.Delete(info.Directory, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                continue;
            }
            left -= size;
        }
    }

    private string DirectoryOf(string championKey)
    {
        string safe = SafeKey(championKey);
        string path = Path.GetFullPath(Path.Combine(Root, safe));
        if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("英雄名生成了越界目录");
        return path;
    }

    /// <summary>英雄名转目录名，基座目录与本地包目录共用同一套规则。</summary>
    public static string SafeKey(string championKey)
    {
        string safe = string.Concat(championKey.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '.' ? '_' : c));
        if (safe.Length == 0) safe = "unknown";
        return safe.Length > 64 ? safe[..64] : safe;
    }

    private static void Write(string directory, ChampionBase info)
    {
        lock (WriteGate)
        {
            string meta = Path.Combine(directory, "base.json");
            string temp = meta + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(info, Json));
                File.Move(temp, meta, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
