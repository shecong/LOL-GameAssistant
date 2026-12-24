using System.Security.Cryptography;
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

    internal enum RecordState { Empty, Ready, Invalid, Unavailable }
    private sealed record RecoveryRecord(int Version, Journal Journal, Applied Applied);
    private const int MaxRecordBytes = 8 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _root;

    public SkinPatchStore(string root) => _root = root;

    public string Root => _root;

    private string RecoveryFile => Path.Combine(_root, "recovery.bin");
    private string JournalFile => Path.Combine(_root, "journal.json");
    private string AppliedFile => Path.Combine(_root, "applied.json");

    public bool HasJournal => File.Exists(RecoveryFile) || File.Exists(JournalFile);

    // 用户确认官方修复后，整体保留专用目录，避免归档中断留下半份旧记录。
    internal string? ArchiveAfterRepair()
    {
        lock (_gate)
        {
            string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root));
            FileAttributes attributes;
            try { attributes = File.GetAttributes(source); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory
                || Directory.EnumerateFileSystemEntries(source).Any(file =>
                    Path.GetFileName(file) is not ("journal.json" or "applied.json" or "recovery.bin")
                    && !file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("恢复目录中存在其他内容，已停止归档。");
            string archive = source + ".backup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N");
            Directory.Move(source, archive);
            return archive;
        }
    }

    public void Save(Journal journal, Applied applied)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_root);
            if (LengthOrMissing(JournalFile) is not null || LengthOrMissing(AppliedFile) is not null)
                throw new InvalidDataException("旧版恢复记录尚未处理，已取消操作");
            // 原始数据与状态共用一次原子提交。临时文件尚未提交，不参与启动恢复。
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new RecoveryRecord(1, journal, applied));
            if (data.Length > MaxRecordBytes - SHA256.HashSizeInBytes)
                throw new InvalidDataException("恢复记录过大，已取消操作");
            WriteAtomic(RecoveryFile, data, SHA256.HashData(data));
        }
    }

    public bool TryLoad(out Journal? journal, out Applied? applied)
        => Load(out journal, out applied, out _) == RecordState.Ready;

    internal RecordState Load(out Journal? journal, out Applied? applied, out string error)
    {
        journal = null;
        applied = null;
        error = "";
        lock (_gate)
        {
            try
            {
                // File.Exists 也会在权限不足时返回 false，不能用它判断是否真的没有待恢复内容。
                var record = ReadRecord();
                if (record is null) return RecordState.Empty;
                if (record.Version != 1) throw new InvalidDataException("无法识别恢复记录版本");
                var original = record.Journal;
                var saved = record.Applied;
                if (original is null || saved is null || string.IsNullOrWhiteSpace(saved.GameDirectory)
                    || string.IsNullOrWhiteSpace(original.WadPath)
                    || !string.Equals(original.WadPath, saved.WadPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("恢复记录缺少有效的游戏文件信息");
                journal = original;
                applied = saved;
                return RecordState.Ready;
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                error = "恢复记录异常：" + exception.Message;
                return RecordState.Invalid;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                error = "暂时无法读取恢复记录：" + exception.Message;
                return RecordState.Unavailable;
            }
        }
    }

    private RecoveryRecord? ReadRecord()
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(_root); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & FileAttributes.Directory) == 0)
            throw new InvalidDataException("恢复目录被文件占用");

        long? current = LengthOrMissing(RecoveryFile);
        long? backup = LengthOrMissing(JournalFile);
        long? marker = LengthOrMissing(AppliedFile);
        if (current is not null)
        {
            if (backup is not null || marker is not null)
                throw new InvalidDataException("同时存在新旧恢复记录，无法确认应还原的版本");
            byte[] data = File.ReadAllBytes(RecoveryFile);
            const int size = SHA256.HashSizeInBytes;
            if (data.Length <= size || !data.AsSpan(0, size).SequenceEqual(SHA256.HashData(data.AsSpan(size))))
                throw new InvalidDataException("恢复备份校验失败");
            return JsonSerializer.Deserialize<RecoveryRecord>(data.AsSpan(size))
                ?? throw new InvalidDataException("恢复记录为空");
        }
        if (backup is null && marker is null) return null;
        if (backup is null || marker is null) throw new InvalidDataException("旧版恢复记录不完整");
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(JournalFile));
        var applied = JsonSerializer.Deserialize<Applied>(File.ReadAllBytes(AppliedFile));
        if (journal is null || applied is null) throw new InvalidDataException("旧版恢复记录为空");
        return new RecoveryRecord(1, journal, applied);
    }

    private static long? LengthOrMissing(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                throw new InvalidDataException("恢复记录路径被文件夹占用");
            long length = new FileInfo(path).Length;
            if (length > MaxRecordBytes) throw new InvalidDataException("恢复记录过大");
            return length;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public void Clear()
    {
        lock (_gate)
        {
            var state = Load(out _, out _, out string error);
            if (state == RecordState.Empty) return;
            if (state == RecordState.Unavailable) throw new IOException(error);
            if (state != RecordState.Ready) throw new InvalidDataException(error);
            if (LengthOrMissing(RecoveryFile) is not null)
            {
                File.Delete(RecoveryFile);
                return;
            }
            // 若备份暂时被占用，补回状态文件，让下次重试仍能识别这组记录。
            byte[] marker = File.ReadAllBytes(AppliedFile);
            File.Delete(AppliedFile);
            try { File.Delete(JournalFile); }
            catch
            {
                WriteAtomic(AppliedFile, marker);
                throw;
            }
        }
    }

    private static void WriteAtomic(string file, byte[] content, byte[]? digest = null)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (digest is not null) stream.Write(digest);
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, file);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
