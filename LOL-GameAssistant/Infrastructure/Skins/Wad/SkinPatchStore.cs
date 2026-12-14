using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>
/// 换肤补丁的原始字节与状态。写入前把目标条目和原 chunk 记下来，
/// 退出游戏、切换皮肤、助手启动时按 journal 还原，保证游戏文件回到官方状态。
/// </summary>
public sealed class SkinPatchStore
{
    /// <summary>一次写盘涉及的单个 WAD 条目：原始 TOC 条目、原始槽位字节、以及写进去的字节哈希。</summary>
    public sealed record JournalPart(int EntryIndex, string WadPath, long OriginalLength, int ChunkOffset,
        byte[] EntryBytes, byte[] ChunkBytes, byte[] HeaderChecksum, long OriginalMtimeUtcTicks,
        byte[] AppliedEntryBytes, string AppliedChunkSha256);

    public sealed record Journal(int EntryIndex, string WadPath, long OriginalLength, int ChunkOffset,
        byte[] EntryBytes, byte[] ChunkBytes, byte[] HeaderChecksum, long OriginalMtimeUtcTicks,
        byte[] AppliedEntryBytes, string? AppliedChunkSha256 = null, List<JournalPart>? Parts = null);

    public sealed record Applied(string GameDirectory, string WadPath, string ChampionKey, string EntryPath,
        int SkinId, int ChromaId, long AppliedLength, DateTimeOffset At);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _root;

    public SkinPatchStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
    }

    public string Root => _root;

    private string JournalFile => Path.Combine(_root, "journal.json");
    private string AppliedFile => Path.Combine(_root, "applied.json");

    public bool HasJournal => File.Exists(JournalFile);

    public void Save(Journal journal, Applied applied)
    {
        lock (_gate)
        {
            WriteAtomic(JournalFile, JsonSerializer.Serialize(journal, Json));
            WriteAtomic(AppliedFile, JsonSerializer.Serialize(applied, Json));
        }
    }

    public bool TryLoad(out Journal? journal, out Applied? applied)
    {
        journal = null;
        applied = null;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(JournalFile) || !File.Exists(AppliedFile)) return false;
                if (new FileInfo(JournalFile).Length > 8 * 1024 * 1024) return false;
                journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalFile));
                applied = JsonSerializer.Deserialize<Applied>(File.ReadAllText(AppliedFile));
                return journal is not null && applied is not null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return false;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (string file in new[] { JournalFile, AppliedFile })
            {
                try
                {
                    if (File.Exists(file)) File.Delete(file);
                }
                catch (IOException) { }
            }
        }
    }

    private static void WriteAtomic(string file, string content)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
