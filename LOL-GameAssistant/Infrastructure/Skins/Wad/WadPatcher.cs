using System.Buffers.Binary;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>一个待写入基座 WAD 的 chunk：负载是导入产物里的原始（已压缩）字节。</summary>
public sealed record WadChunk(ulong Hash, byte[] Payload, uint Size, uint Type, ulong Checksum);

public sealed record WadPatchResult(bool Ok, int Patched, long BytesAppended, IReadOnlyList<ulong> Missing, string Error = "")
{
    public static WadPatchResult Fail(string error, IReadOnlyList<ulong>? missing = null) =>
        new(false, 0, 0, missing ?? [], error);
}

/// <summary>
/// 把「某皮肤改动的 chunk」追加进一份已有的完整 WAD，只改对应目录项。
/// 不整文件重排：负载写到文件末尾，目录项里的 offset 指过去；文件只增长几 KB 到几 MB。
/// </summary>
public static class WadPatcher
{
    /// <summary>读出一个小体积 mod WAD 里的全部 chunk（hash、压缩负载、原始大小、类型、校验）。</summary>
    public static IReadOnlyList<WadChunk> ReadChunks(string wadPath)
    {
        WadFile.Table table = WadFile.Read(wadPath);
        using var stream = new FileStream(wadPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.RandomAccess);
        var chunks = new List<WadChunk>(table.Count);
        foreach (WadFile.Entry entry in table.Entries)
        {
            if (entry.CompressedSize == 0 || entry.CompressedSize > WadFile.MaxChunkSize)
                throw new InvalidDataException($"mod WAD 条目长度异常：{entry.Hash:x16}");
            if ((long)entry.Offset + entry.CompressedSize > stream.Length)
                throw new InvalidDataException($"mod WAD 条目越过文件末尾：{entry.Hash:x16}");
            byte[] payload = new byte[entry.CompressedSize];
            stream.Position = entry.Offset;
            stream.ReadExactly(payload);
            chunks.Add(new WadChunk(entry.Hash, payload, entry.Size, entry.Type, entry.Checksum));
        }
        return chunks;
    }

    /// <summary>
    /// 把 <paramref name="chunks"/> 写进 <paramref name="wadPath"/>。任一 hash 在基座里不存在时整体放弃，
    /// 文件保持原样，由调用方回退到完整重建。
    /// </summary>
    public static WadPatchResult Apply(string wadPath, IReadOnlyList<WadChunk> chunks) =>
        ApplyCore(wadPath, chunks, skipMissing: false, out _);

    /// <summary>
    /// 与 <see cref="Apply"/> 相同，但基座里缺的 chunk 跳过不写，其余照写。
    /// 用于导入「带少量新版本资源」的整包。
    /// </summary>
    public static WadPatchResult ApplyPartial(string wadPath, IReadOnlyList<WadChunk> chunks, out IReadOnlyList<ulong> skipped) =>
        ApplyCore(wadPath, chunks, skipMissing: true, out skipped);

    /// <summary>该条目所在数据区是否被其它条目引用（重包时会出现多哈希共用一段数据）。</summary>
    private static bool IsSharedSlot(WadFile.Table table, WadFile.Entry target)
    {
        long start = target.Offset;
        long finish = start + target.CompressedSize;
        foreach (WadFile.Entry entry in table.Entries)
        {
            if (entry.Index == target.Index || entry.CompressedSize == 0) continue;
            long otherStart = entry.Offset;
            long otherEnd = otherStart + entry.CompressedSize;
            if (otherStart < finish && start < otherEnd) return true;
        }
        return false;
    }

    private static WadPatchResult ApplyCore(string wadPath, IReadOnlyList<WadChunk> chunks, bool skipMissing,
        out IReadOnlyList<ulong> skipped)
    {
        skipped = [];
        if (chunks.Count == 0) return WadPatchResult.Fail("没有要写入的 chunk");
        var unique = chunks.GroupBy(chunk => chunk.Hash).Select(group => group.Last()).ToArray();
        foreach (WadChunk chunk in unique)
        {
            if (chunk.Payload.Length == 0) return WadPatchResult.Fail($"chunk 负载为空：{chunk.Hash:x16}");
            if (chunk.Payload.Length > WadFile.MaxChunkSize) return WadPatchResult.Fail($"chunk 负载过大：{chunk.Hash:x16}");
        }

        WadFile.Table table = WadFile.Read(wadPath);
        WadChunk[] present = unique.Where(chunk => table.ByHash.ContainsKey(chunk.Hash)).ToArray();
        ulong[] missing = unique.Where(chunk => !table.ByHash.ContainsKey(chunk.Hash)).Select(chunk => chunk.Hash).ToArray();
        if (missing.Length > 0 && !skipMissing) return WadPatchResult.Fail("基座里没有这些 chunk", missing);
        if (present.Length == 0) return WadPatchResult.Fail("基座里没有可写入的 chunk", missing);

        using var stream = new FileStream(wadPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.RandomAccess);
        long end = stream.Length;
        if (end + present.Sum(chunk => (long)chunk.Payload.Length) > uint.MaxValue)
            return WadPatchResult.Fail("基座增长后越过 4 GB，需重建");

        var item = new byte[WadFile.EntrySize];
        var zeros = new byte[8192];
        long appended = 0;
        int patched = 0;
        foreach (WadChunk chunk in present)
        {
            WadFile.Entry current = table.ByHash[chunk.Hash];
            // 新负载装得下且槽位没有被别的条目共用时原地覆盖，避免基座无限增长。
            bool inPlace = current.CompressedSize >= chunk.Payload.Length && !IsSharedSlot(table, current);
            long offset = inPlace ? current.Offset : end;
            stream.Position = offset;
            stream.Write(chunk.Payload);
            if (inPlace)
            {
                int gap = (int)current.CompressedSize - chunk.Payload.Length;
                while (gap > 0)
                {
                    int write = Math.Min(gap, zeros.Length);
                    stream.Write(zeros, 0, write);
                    gap -= write;
                }
            }
            else
            {
                end += chunk.Payload.Length;
                appended += chunk.Payload.Length;
            }
            Buffer.BlockCopy(table.Raw, current.Index * WadFile.EntrySize, item, 0, WadFile.EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(8), (uint)offset);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(12), (uint)chunk.Payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(16), chunk.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(20), chunk.Type);
            BinaryPrimitives.WriteUInt64LittleEndian(item.AsSpan(24), chunk.Checksum);
            stream.Position = WadFile.TocStart + (long)current.Index * WadFile.EntrySize;
            stream.Write(item);
            patched++;
        }
        stream.Flush(flushToDisk: true);
        skipped = missing;
        return new WadPatchResult(true, patched, appended, missing);
    }
}
