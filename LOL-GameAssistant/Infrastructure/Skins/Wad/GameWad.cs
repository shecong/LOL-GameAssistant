using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Hashing;
using System.Text;
using ZstdSharp;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>
/// 游戏 WAD（RW 3.x）的读写：按小写路径的 xxh64 定位 chunk，替换后用追加写回，并重算文件头校验。
/// 结构参考 CommunityDragon 的 wad.md：
///   0..3    "RW" + 版本；4..259  ECDSA 签名；260..267 头校验；268..271 条目数；272 起每 32 字节一个条目。
///   条目：hash u64 / offset u32 / compressed u32 / uncompressed u32 / 标志 u32（低 4 位是压缩类型）/ xxh3 u64。
/// 头校验 = 按 offset 升序拼接 32 字节条目后的 xxh64（seed 0）。
/// </summary>
public sealed class GameWad : IDisposable
{
    public const int HeaderSize = 272;
    public const int EntrySize = 32;
    public const int ChecksumOffset = 260;
    public const int CountOffset = 268;

    private readonly FileStream _stream;
    private readonly byte[] _header = new byte[HeaderSize];
    private readonly byte[] _toc;
    private readonly GameWadEntry[] _entries;

    public sealed record GameWadEntry(int Index, ulong Hash, uint Offset, int CompressedSize,
        int UncompressedSize, uint Flags, ulong Checksum)
    {
        /// <summary>低 4 位是压缩类型：0 原样、1 gzip、2 重定向、3 zstd、4 分块 zstd。</summary>
        public int Type => (int)(Flags & 0xF);
        public bool IsStored => Type == 0;
        public bool IsZstd => Type == 3;
        public bool IsSupported => Type is 0 or 3;
    }

    private GameWad(FileStream stream, byte[] toc, GameWadEntry[] entries)
    {
        _stream = stream;
        _toc = toc;
        _entries = entries;
        Count = entries.Length;
        stream.Position = 0;
        stream.ReadExactly(_header);
        Length = stream.Length;
    }

    public string Path => _stream.Name;
    public long Length { get; }
    public int Count { get; }
    public IReadOnlyList<GameWadEntry> Entries => _entries;

    public static GameWad Open(string path) => Open(path, writable: true);

    /// <summary>只读打开：构造阶段只需要读 TOC/槽位，不锁写句柄。</summary>
    public static GameWad OpenRead(string path) => Open(path, writable: false);

    private static GameWad Open(string path, bool writable)
    {
        var stream = new FileStream(path, FileMode.Open,
            writable ? FileAccess.ReadWrite : FileAccess.Read,
            FileShare.Read | (writable ? FileShare.None : FileShare.ReadWrite | FileShare.Delete), 64 * 1024);
        try
        {
            var header = new byte[HeaderSize];
            if (stream.Length < HeaderSize) throw new InvalidDataException("WAD 太短");
            stream.Position = 0;
            stream.ReadExactly(header);
            if (header[0] != (byte)'R' || header[1] != (byte)'W' || header[2] != 3)
                throw new InvalidDataException("不是受支持的 RW 3.x 客户端 WAD");
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(CountOffset));
            if (count is 0 or > 200_000) throw new InvalidDataException($"WAD 条目数异常：{count}");
            long tocBytes = (long)count * EntrySize;
            if (HeaderSize + tocBytes > stream.Length) throw new InvalidDataException("WAD 目录越界");
            var toc = new byte[tocBytes];
            stream.Position = HeaderSize;
            stream.ReadExactly(toc);
            var entries = new GameWadEntry[count];
            for (int i = 0; i < count; i++)
            {
                var span = toc.AsSpan(i * EntrySize, EntrySize);
                entries[i] = new GameWadEntry(i,
                    BinaryPrimitives.ReadUInt64LittleEndian(span),
                    BinaryPrimitives.ReadUInt32LittleEndian(span[8..]),
                    BinaryPrimitives.ReadInt32LittleEndian(span[12..]),
                    BinaryPrimitives.ReadInt32LittleEndian(span[16..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(span[20..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(span[24..]));
            }
            return new GameWad(stream, toc, entries);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>小写路径的 xxh64（seed 0），就是 WAD 里的 chunk 键。</summary>
    public static ulong PathHash(string path) =>
        XxHash64.HashToUInt64(Encoding.ASCII.GetBytes(path.ToLowerInvariant()));

    public bool TryFind(string path, out GameWadEntry entry) => TryFindHash(PathHash(path), out entry);

    public bool TryFindHash(ulong hash, out GameWadEntry entry)
    {
        foreach (var item in _entries)
        {
            if (item.Hash != hash) continue;
            entry = item;
            return true;
        }
        entry = default!;
        return false;
    }

    public byte[] ReadStored(in GameWadEntry entry)
    {
        if (entry.Offset + (long)entry.CompressedSize > _stream.Length)
            throw new InvalidDataException($"WAD 条目越界：index={entry.Index}");
        var buffer = new byte[entry.CompressedSize];
        _stream.Position = entry.Offset;
        _stream.ReadExactly(buffer);
        return buffer;
    }

    public byte[] ReadDecompressed(in GameWadEntry entry)
    {
        var stored = ReadStored(entry);
        if (entry.IsStored) return stored;
        if (!entry.IsZstd)
            throw new InvalidDataException($"不支持的压缩类型 {entry.Type}：index={entry.Index}");
        if (entry.UncompressedSize is <= 0 or > 512 * 1024 * 1024)
            throw new InvalidDataException($"解压尺寸异常：{entry.UncompressedSize}");
        var output = new byte[entry.UncompressedSize];
        using var decoder = new Decompressor();
        int written = decoder.Unwrap(stored.AsSpan(), output.AsSpan());
        if (written != output.Length) throw new InvalidDataException($"解压长度不符：{written} != {output.Length}");
        return output;
    }

    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        using var compressor = new Compressor(22);
        return compressor.Wrap(data).ToArray();
    }

    /// <summary>按文件里的绝对偏移读一段字节（就地槽位写入用）。</summary>
    public byte[] ReadStoredAt(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > _stream.Length)
            throw new InvalidDataException($"WAD 偏移越界：offset={offset} length={length}");
        var buffer = new byte[length];
        _stream.Position = offset;
        _stream.ReadExactly(buffer);
        return buffer;
    }

    /// <summary>
    /// 原地覆盖已有槽位：长度必须等于 TOC 的 csz，TOC / 头校验 / 文件长度一个字节都不动。
    /// 对齐后的字节（同 usz、同 xxh3）由调用方保证。
    /// </summary>
    public void WriteStoredAt(long offset, ReadOnlySpan<byte> stored)
    {
        if (offset < 0 || offset + stored.Length > _stream.Length)
            throw new InvalidDataException($"WAD 偏移越界：offset={offset} length={stored.Length}");
        _stream.Position = offset;
        _stream.Write(stored);
        _stream.Flush(true);
    }

    /// <summary>取 TOC 里某条目的原始 32 字节（journal 校验用）。</summary>
    public byte[] EntryBytesAt(int index)
    {
        if (index < 0 || index >= _entries.Length) throw new InvalidDataException("条目越界");
        return _toc.AsSpan(index * EntrySize, EntrySize).ToArray();
    }

    /// <summary>取头部校验的 8 字节（journal 校验用）。</summary>
    public byte[] HeaderChecksumBytes() => _header.AsSpan(ChecksumOffset, 8).ToArray();

    /// <summary>
    /// 把目标条目换成新字节：追加到文件末尾、改 TOC 条目、重算头校验。返回 journal 需要的原样信息。
    /// </summary>
    public CommitResult Replace(GameWadEntry entry, ReadOnlySpan<byte> decompressed)
    {
        Replacement replacement = Prepare(entry, decompressed);
        Commit(replacement);
        return new CommitResult(entry.Index, replacement.OriginalLength, replacement.OriginalEntryBytes,
            replacement.OriginalChunkBytes, replacement.OriginalHeaderChecksum);
    }

    /// <summary>
    /// 算好要写的新 chunk、新 TOC 条目和原始快照，但不落盘。
    /// 调用方先把这个快照记进 journal，再调 <see cref="Commit"/>，这样进程被强杀也不会留下无记录的补丁。
    /// </summary>
    public Replacement Prepare(GameWadEntry entry, ReadOnlySpan<byte> decompressed)
    {
        if (!entry.IsSupported)
            throw new InvalidDataException($"目标条目压缩类型 {entry.Type} 暂不支持写入");
        byte[] stored = entry.IsStored ? decompressed.ToArray() : Compress(decompressed);
        byte[] originalEntry = _toc.AsSpan(entry.Index * EntrySize, EntrySize).ToArray();
        byte[] originalChunk = ReadStored(entry);
        byte[] originalHeaderChecksum = _header.AsSpan(ChecksumOffset, 8).ToArray();
        long originalLength = _stream.Length;
        if (originalLength > uint.MaxValue) throw new InvalidDataException("WAD 超过 4GB，无法追加写入");

        var newEntry = (byte[])originalEntry.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(newEntry.AsSpan(8), (uint)originalLength);
        BinaryPrimitives.WriteInt32LittleEndian(newEntry.AsSpan(12), stored.Length);
        BinaryPrimitives.WriteInt32LittleEndian(newEntry.AsSpan(16), decompressed.Length);
        WriteUInt64(newEntry.AsSpan(24), XxHash3.HashToUInt64(stored));
        return new Replacement(entry.Index, originalLength, stored, newEntry, originalEntry, originalChunk,
            originalHeaderChecksum);
    }

    /// <summary>把 <see cref="Prepare"/> 的结果写进文件；失败时尽量把文件长度退回原样再抛出。</summary>
    public void Commit(Replacement replacement)
    {
        try
        {
            _stream.Position = replacement.Offset;
            _stream.Write(replacement.Stored);
            _stream.Flush();
            WriteEntry(replacement.Index, replacement.EntryBytes);
            RecomputeHeaderChecksum();
            _stream.Flush(true);
        }
        catch
        {
            try { _stream.SetLength(replacement.OriginalLength); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>写完立刻复读目标条目：校验和、解压、与预期字节逐字节比对。返回 null 表示通过。</summary>
    public string? VerifyEntry(int index, ReadOnlySpan<byte> expectedDecompressed)
    {
        if (index < 0 || index >= _entries.Length) return "条目越界";
        var entry = _entries[index];
        byte[] stored;
        try { stored = ReadStored(entry); }
        catch (InvalidDataException error) { return error.Message; }
        if (XxHash3.HashToUInt64(stored) != entry.Checksum) return "条目校验和不符";
        if (entry.IsStored) return stored.AsSpan().SequenceEqual(expectedDecompressed) ? null : "写入内容不一致";
        byte[] actual;
        try { actual = ReadDecompressed(entry); }
        catch (InvalidDataException error) { return error.Message; }
        return actual.AsSpan().SequenceEqual(expectedDecompressed) ? null : "写入内容不一致";
    }

    /// <summary>把文件恢复到替换之前的样子：写回原 chunk、原条目、原头校验，截断到原长度。</summary>
    public void Restore(CommitResult original)
    {
        if (_stream.Length < original.OriginalLength) throw new InvalidDataException("WAD 比备份时的长度更短");
        _stream.Position = (long)BinaryPrimitives.ReadUInt32LittleEndian(original.EntryBytes.AsSpan(8));
        _stream.Write(original.ChunkBytes);
        _stream.Position = HeaderSize + (long)original.Index * EntrySize;
        _stream.Write(original.EntryBytes);
        _stream.Position = ChecksumOffset;
        _stream.Write(original.HeaderChecksum);
        _stream.SetLength(original.OriginalLength);
        _stream.Flush(true);

        original.EntryBytes.CopyTo(_toc.AsSpan(original.Index * EntrySize));
        _entries[original.Index] = _entries[original.Index] with
        {
            Offset = BinaryPrimitives.ReadUInt32LittleEndian(original.EntryBytes.AsSpan(8)),
            CompressedSize = BinaryPrimitives.ReadInt32LittleEndian(original.EntryBytes.AsSpan(12)),
            UncompressedSize = BinaryPrimitives.ReadInt32LittleEndian(original.EntryBytes.AsSpan(16)),
            Checksum = BinaryPrimitives.ReadUInt64LittleEndian(original.EntryBytes.AsSpan(24))
        };
        original.HeaderChecksum.CopyTo(_header, ChecksumOffset);
    }

    private void WriteEntry(int index, byte[] entry)
    {
        _toc.AsSpan(index * EntrySize, EntrySize).Clear();
        entry.CopyTo(_toc.AsSpan(index * EntrySize));
        _entries[index] = _entries[index] with
        {
            Offset = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(8)),
            CompressedSize = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(12)),
            UncompressedSize = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(16)),
            Checksum = BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(24))
        };
        _stream.Position = HeaderSize + (long)index * EntrySize;
        _stream.Write(entry);
    }

    private void RecomputeHeaderChecksum()
    {
        ulong checksum = ComputeHeaderChecksum();
        _stream.Position = ChecksumOffset;
        _stream.Write(BitConverter.GetBytes(checksum));
        _stream.Flush();
    }

    private ulong ComputeHeaderChecksum()
    {
        var order = Enumerable.Range(0, _entries.Length)
            .Select(index => (Index: index, Offset: _entries[index].Offset))
            .OrderBy(item => item.Offset)
            .ToArray();
        var buffer = new byte[_entries.Length * EntrySize];
        int position = 0;
        foreach (var item in order)
        {
            _toc.AsSpan(item.Index * EntrySize, EntrySize).CopyTo(buffer.AsSpan(position, EntrySize));
            position += EntrySize;
        }
        return XxHash64.HashToUInt64(buffer);
    }

    private static void WriteUInt64(Span<byte> destination, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(destination, value);

    /// <summary>整体自检：所有条目 xxh3 对得上、头校验对得上。返回 null 表示结构完整。</summary>
    public string? VerifyStructure()
    {
        foreach (var entry in _entries)
        {
            if (entry.Offset + (long)entry.CompressedSize > _stream.Length) return $"条目越界：index={entry.Index}";
            if (XxHash3.HashToUInt64(ReadStored(entry)) != entry.Checksum) return $"条目校验不符：index={entry.Index}";
        }
        ulong computed = ComputeHeaderChecksum();
        _stream.Position = ChecksumOffset;
        var stored = new byte[8];
        _stream.ReadExactly(stored);
        ulong actual = BitConverter.ToUInt64(stored);
        return computed == actual ? null : $"头校验不符：{computed:x16} != {actual:x16}";
    }

    public void Dispose() => _stream.Dispose();

    public sealed record CommitResult(int Index, long OriginalLength, byte[] EntryBytes, byte[] ChunkBytes, byte[] HeaderChecksum);

    /// <summary>一次待提交的替换：新 chunk、新条目、原始快照。</summary>
    public sealed record Replacement(int Index, long Offset, byte[] Stored, byte[] EntryBytes,
        byte[] OriginalEntryBytes, byte[] OriginalChunkBytes, byte[] OriginalHeaderChecksum)
    {
        public long OriginalLength => Offset;
    }
}
