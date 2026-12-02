using System.Buffers.Binary;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>
/// League WAD 容器（v2/v3）的只读视图：272 字节头 + 32 字节目录项 + 数据区。
/// 目录项布局（小端）：hash u64 / offset u32 / compressedSize u32 / size u32 / type u32 / checksum u64。
/// </summary>
public static class WadFile
{
    public const int HeaderSize = 272;
    public const int TocCountOffset = 268;
    public const int TocStart = 272;
    public const int EntrySize = 32;
    public const int MaxChunkSize = 256 * 1024 * 1024;
    public const int MaxChunkCount = 1_000_000;

    public readonly record struct Entry(ulong Hash, int Index, uint Offset, uint CompressedSize, uint Size, uint Type, ulong Checksum);

    public sealed record Table(int Count, byte[] Raw, Entry[] Entries)
    {
        public readonly Dictionary<ulong, Entry> ByHash = Entries.ToDictionary(entry => entry.Hash);
    }

    /// <summary>读出头部与整张目录，不读数据区；文件被其他进程打开也照读。</summary>
    public static Table Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.RandomAccess);
        if (stream.Length < HeaderSize) throw new InvalidDataException("WAD 文件短于头部：" + path);
        byte[] header = new byte[HeaderSize];
        stream.ReadExactly(header);
        if (header[0] != (byte)'R' || header[1] != (byte)'W') throw new InvalidDataException("不是 RW 容器：" + path);
        uint version = header[2];
        if (version < 2 || version > 4) throw new InvalidDataException($"未支持的 WAD 版本 {version}：{path}");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(TocCountOffset));
        if (count == 0 || count > MaxChunkCount) throw new InvalidDataException($"WAD 条目数异常 {count}：{path}");
        long tocEnd = TocStart + (long)count * EntrySize;
        if (tocEnd > stream.Length) throw new InvalidDataException("WAD 目录越过文件末尾：" + path);
        byte[] raw = new byte[count * EntrySize];
        stream.Position = TocStart;
        stream.ReadExactly(raw);
        var entries = new Entry[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> item = raw.AsSpan(i * EntrySize, EntrySize);
            entries[i] = new Entry(
                BinaryPrimitives.ReadUInt64LittleEndian(item),
                i,
                BinaryPrimitives.ReadUInt32LittleEndian(item[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(item[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(item[16..]),
                BinaryPrimitives.ReadUInt32LittleEndian(item[20..]),
                BinaryPrimitives.ReadUInt64LittleEndian(item[24..]));
        }
        return new Table((int)count, raw, entries);
    }
}
