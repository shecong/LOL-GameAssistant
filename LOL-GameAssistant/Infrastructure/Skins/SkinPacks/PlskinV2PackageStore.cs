using LOL_GameAssistant.Application.Skins;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 读取 PLskin 2.2.4 的 v2 skins.plskin（blocks + brotli + AES-256-GCM），
/// 按需把单条皮肤无损还原为标准 .fantome ZIP 并校验 manifest 的 size/sha256。
/// v1 仍由 SkinPackageStore 处理；两者按文件头 version 区分。
/// </summary>
internal sealed class PlskinV2PackageStore
{
    private readonly string _path;
    private readonly byte[] _key;
    private readonly object _sync = new();
    private readonly object _blockSync = new();
    private readonly List<(int Index, byte[] Raw)> _blockCache = [];
    private Header? _header;
    private Dictionary<string, FileEntry>? _files;

    private sealed record Block(int Index, long Offset, int EncryptedSize, int RawSize, string Nonce, string Tag);
    private sealed record Chunk(ulong Hash, int Offset, int Size);
    private sealed record Wad(string Name, List<Chunk> Chunks);
    private sealed record FileEntry(string FileName, int Block, int Size, string Sha256, List<(string Name, int Offset, int Size)> Extras, List<Wad> Wads);
    private sealed record Header(int Version, string Algorithm, List<Block> Blocks, List<FileEntry> Files);

    public PlskinV2PackageStore(string path, string packageKeyBase64)
    {
        _path = Path.GetFullPath(path);
        _key = Convert.FromBase64String(packageKeyBase64);
    }

    public static bool IsV2(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[12];
            if (stream.Read(head) != 12 || !head[..8].SequenceEqual("PLSKINPK"u8)) return false;
            uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(head[8..]);
            long jsonStart = 12L + dataLength;
            if (jsonStart >= stream.Length) return false;
            stream.Position = jsonStart;
            Span<byte> prefix = stackalloc byte[64];
            int read = stream.Read(prefix);
            string text = Encoding.UTF8.GetString(prefix[..read]);
            return text.Contains("\"version\":2", StringComparison.Ordinal) || text.Contains("\"version\": 2", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public async Task<string?> ExtractAsync(CslolSkinEntry entry, string cacheDirectory, CancellationToken cancellationToken)
    {
        if (!IsSafeEntry(entry)) return null;
        Header header = EnsureHeader();
        if (header.Version != 2 || !header.Algorithm.Equals("aes-256-gcm", StringComparison.OrdinalIgnoreCase)) return null;
        if (!_files!.TryGetValue(entry.FileName, out FileEntry? file) || file.Size != entry.Size ||
            !file.Sha256.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) return null;

        string cached = Path.Combine(cacheDirectory, entry.Sha256.ToLowerInvariant() + ".fantome");
        string stamp = cached + ".sha256";
        if (await IsCachedVerifiedAsync(cached, stamp, cancellationToken).ConfigureAwait(false)) return cached;
        Directory.CreateDirectory(cacheDirectory);
        string temp = Path.Combine(cacheDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] fantome = await Task.Run(() => Rebuild(header, file, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (fantome.LongLength <= 256 || fantome[0] != (byte)'P' || fantome[1] != (byte)'K' ||
                !ValidateFantome(fantome, file)) return null;
            string builtSha = Convert.ToHexString(SHA256.HashData(fantome));
            await File.WriteAllBytesAsync(temp, fantome, cancellationToken).ConfigureAwait(false);
            File.Move(temp, cached, true);
            string stampTemp = stamp + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(stampTemp, builtSha, cancellationToken).ConfigureAwait(false);
            File.Move(stampTemp, stamp, true);
            return await IsCachedVerifiedAsync(cached, stamp, cancellationToken).ConfigureAwait(false) ? cached : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or JsonException or ArgumentException)
        { return null; }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private Header EnsureHeader()
    {
        lock (_sync)
        {
            if (_header is not null) return _header;
            using var stream = File.OpenRead(_path);
            Span<byte> head = stackalloc byte[12];
            stream.ReadExactly(head);
            if (!head[..8].SequenceEqual("PLSKINPK"u8)) throw new InvalidDataException("v2 皮肤包标识不符");
            long jsonStart = 12L + BinaryPrimitives.ReadUInt32LittleEndian(head[8..]);
            long jsonLength = stream.Length - jsonStart;
            if (jsonLength <= 0 || jsonLength > 64L * 1024 * 1024) throw new InvalidDataException("v2 皮肤包头长度异常");
            stream.Position = jsonStart;
            byte[] jsonBytes = new byte[jsonLength];
            stream.ReadExactly(jsonBytes);
            using var doc = JsonDocument.Parse(jsonBytes);
            var root = doc.RootElement;
            int version = root.GetProperty("version").GetInt32();
            string algorithm = root.TryGetProperty("algorithm", out var alg) && alg.ValueKind == JsonValueKind.String ? alg.GetString() ?? "" : "";
            var blocks = new List<Block>();
            foreach (var b in root.GetProperty("blocks").EnumerateArray())
                blocks.Add(new Block(blocks.Count, b.GetProperty("offset").GetInt64(), b.GetProperty("encryptedSize").GetInt32(),
                    b.GetProperty("rawSize").GetInt32(), b.GetProperty("nonce").GetString() ?? "", b.GetProperty("tag").GetString() ?? ""));
            var files = new List<FileEntry>();
            var map = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in root.GetProperty("files").EnumerateArray())
            {
                string name = f.GetProperty("fileName").GetString() ?? "";
                var extras = new List<(string, int, int)>();
                foreach (var e in f.GetProperty("extras").EnumerateArray())
                    extras.Add((e[0].GetString() ?? "", e[1].GetInt32(), e[2].GetInt32()));
                var wads = new List<Wad>();
                foreach (var w in f.GetProperty("wads").EnumerateArray())
                {
                    var chunks = new List<Chunk>();
                    foreach (var c in w.GetProperty("chunks").EnumerateArray())
                    {
                        if (!ulong.TryParse(c[0].GetString(), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out ulong hash)) throw new InvalidDataException("v2 chunk 哈希无效");
                        chunks.Add(new Chunk(hash, c[1].GetInt32(), c[2].GetInt32()));
                    }
                    wads.Add(new Wad(w.GetProperty("name").GetString() ?? "", chunks));
                }
                var item = new FileEntry(name, f.GetProperty("block").GetInt32(), f.GetProperty("size").GetInt32(),
                    f.GetProperty("sha256").GetString() ?? "", extras, wads);
                if (!map.TryAdd(name, item)) throw new InvalidDataException("v2 皮肤条目重复");
                files.Add(item);
            }
            _header = new Header(version, algorithm, blocks, files);
            _files = map;
            return _header;
        }
    }

    private byte[] Rebuild(Header header, FileEntry file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file.Block < 0 || file.Block >= header.Blocks.Count) throw new InvalidDataException("v2 block 越界");
        Block block = header.Blocks[file.Block];
        byte[] raw;
        lock (_blockSync)
        {
            int hit = _blockCache.FindIndex(item => item.Index == file.Block);
            if (hit >= 0)
            {
                raw = _blockCache[hit].Raw;
                if (hit > 0) { var entry = _blockCache[hit]; _blockCache.RemoveAt(hit); _blockCache.Insert(0, entry); }
                return Assemble(header, file, raw, token);
            }
        }
        byte[] nonce = FromBase64Url(block.Nonce);
        byte[] tag = Convert.FromBase64String(block.Tag);
        if (nonce.Length != 12 || tag.Length != 16 || block.EncryptedSize <= 0 || block.RawSize <= 0 || block.RawSize > 256 * 1024 * 1024)
            throw new InvalidDataException("v2 block 元数据无效");
        byte[] cipher = new byte[block.EncryptedSize];
        using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            stream.Position = 12L + block.Offset;
            stream.ReadExactly(cipher);
        }
        byte[] compressed = new byte[block.EncryptedSize];
        using (var aes = new AesGcm(_key, 16)) aes.Decrypt(nonce, cipher, tag, compressed);
        using (var input = new MemoryStream(compressed, writable: false))
        using (var brotli = new BrotliStream(input, CompressionMode.Decompress))
        using (var output = new MemoryStream(block.RawSize))
        {
            brotli.CopyTo(output);
            raw = output.ToArray();
        }
        if (raw.Length != block.RawSize) throw new InvalidDataException("v2 block 解压长度不符");
        lock (_blockSync)
        {
            _blockCache.Insert(0, (file.Block, raw));
            if (_blockCache.Count > 3) _blockCache.RemoveAt(_blockCache.Count - 1);
        }
        return Assemble(header, file, raw, token);
    }

    private byte[] Assemble(Header header, FileEntry file, byte[] raw, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var entries = new List<(string Name, byte[] Data)>();
        foreach (var (name, offset, size) in file.Extras)
        {
            if (offset < 0 || size < 0 || (long)offset + size > raw.Length) throw new InvalidDataException("v2 extra 越界");
            entries.Add((name, raw.AsSpan(offset, size).ToArray()));
        }
        foreach (var wad in file.Wads)
        {
            var chunks = wad.Chunks.Select(c => new { c.Hash, c.Offset, c.Size, Data = Slice(raw, c.Offset, c.Size) })
                .OrderBy(c => c.Hash).ToArray();
            byte[] wadBytes = BuildWad(chunks.Select(c => (c.Hash, c.Data)).ToArray());
            string wadName = wad.Name.Replace("\\", "/");
            if (wadName.StartsWith("WAD/", StringComparison.OrdinalIgnoreCase)) wadName = wadName[4..];
            entries.Add(("WAD/" + wadName.TrimStart('/'), wadBytes));
        }
        entries.Sort((a, b) => a.Name == "META/info.json" ? -1 : b.Name == "META/info.json" ? 1 : 0);
        return BuildZip(entries);
    }

    private static byte[] Slice(byte[] raw, int offset, int size)
    {
        if (offset < 0 || size < 0 || (long)offset + size > raw.Length) throw new InvalidDataException("v2 chunk 越界");
        return raw.AsSpan(offset, size).ToArray();
    }

    private static byte[] BuildWad((ulong Hash, byte[] Data)[] chunks)
    {
        int n = chunks.Length;
        long dataStart = 272L + n * 32L;
        long total = dataStart + chunks.Sum(c => (long)c.Data.Length);
        if (total > int.MaxValue) throw new InvalidDataException("WAD 过大");
        byte[] wad = new byte[(int)total];
        wad[0] = (byte)'R'; wad[1] = (byte)'W'; wad[2] = 3; wad[3] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(wad.AsSpan(268), (uint)n);
        long offset = dataStart;
        for (int i = 0; i < n; i++)
        {
            var span = wad.AsSpan(272 + i * 32);
            BinaryPrimitives.WriteUInt64LittleEndian(span, chunks[i].Hash);
            BinaryPrimitives.WriteUInt32LittleEndian(span[8..], checked((uint)offset));
            BinaryPrimitives.WriteUInt32LittleEndian(span[12..], checked((uint)chunks[i].Data.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(span[16..], checked((uint)chunks[i].Data.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 0);
            SHA256.HashData(chunks[i].Data).AsSpan(0, 8).CopyTo(span[24..]);
            offset += chunks[i].Data.Length;
        }
        int pos = (int)dataStart;
        foreach (var chunk in chunks) { chunk.Data.CopyTo(wad, pos); pos += chunk.Data.Length; }
        return wad;
    }

    internal static byte[] BuildZip(List<(string Name, byte[] Data)> entries)
    {
        using var output = new MemoryStream();
        var central = new MemoryStream();
        foreach (var (name, data) in entries)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            using var compressed = new MemoryStream();
            using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                deflate.Write(data, 0, data.Length);
            byte[] comp = compressed.ToArray();
            uint crc = Crc32(data);
            long localOffset = output.Position;
            WriteUInt32(output, 0x04034b50); WriteUInt16(output, 20); WriteUInt16(output, 0x0800);
            WriteUInt16(output, 8); WriteUInt16(output, 0); WriteUInt16(output, 0);
            WriteUInt32(output, crc); WriteUInt32(output, (uint)comp.Length); WriteUInt32(output, (uint)data.Length);
            WriteUInt16(output, (ushort)nameBytes.Length); WriteUInt16(output, 0);
            output.Write(nameBytes); output.Write(comp);
            WriteUInt32(central, 0x02014b50); WriteUInt16(central, 20); WriteUInt16(central, 20);
            WriteUInt16(central, 0x0800); WriteUInt16(central, 8); WriteUInt16(central, 0); WriteUInt16(central, 0);
            WriteUInt32(central, crc); WriteUInt32(central, (uint)comp.Length); WriteUInt32(central, (uint)data.Length);
            WriteUInt16(central, (ushort)nameBytes.Length); WriteUInt16(central, 0); WriteUInt16(central, 0);
            WriteUInt16(central, 0); WriteUInt16(central, 0); WriteUInt32(central, 0); WriteUInt32(central, (uint)localOffset);
            central.Write(nameBytes);
        }
        long centralOffset = output.Position;
        byte[] centralBytes = central.ToArray();
        output.Write(centralBytes);
        WriteUInt32(output, 0x06054b50); WriteUInt16(output, 0); WriteUInt16(output, 0);
        WriteUInt16(output, (ushort)entries.Count); WriteUInt16(output, (ushort)entries.Count);
        WriteUInt32(output, (uint)centralBytes.Length); WriteUInt32(output, (uint)centralOffset); WriteUInt16(output, 0);
        return output.ToArray();
    }

    private static void WriteUInt16(Stream stream, ushort value) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, value); stream.Write(b); }
    private static void WriteUInt32(Stream stream, uint value) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, value); stream.Write(b); }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xffffffff;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xedb88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xffffffff;
    }

    private static byte[] FromBase64Url(string value)
    {
        string text = value.Replace('-', '+').Replace('_', '/');
        text += (text.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(text);
    }

    private static bool IsSafeEntry(CslolSkinEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.FileName) || entry.FileName.Length > 220) return false;
        if (Path.IsPathRooted(entry.FileName) || entry.FileName.Contains(':') || entry.FileName.Contains('\\')) return false;
        if (entry.Size <= 0 || entry.Size > 256L * 1024 * 1024) return false;
        if (entry.Sha256.Length != 64 || entry.Sha256.Any(c => !Uri.IsHexDigit(c))) return false;
        return entry.FileName.Split('/').All(part => part.Length > 0 && part is not "." and not ".." && !part.Contains('\0'));
    }

    private static bool ValidateFantome(byte[] bytes, FileEntry file)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            int expected = file.Extras.Count + file.Wads.Count;
            if (zip.Entries.Count != expected || zip.Entries.Count == 0) return false;
            bool meta = false;
            foreach (var zipEntry in zip.Entries)
            {
                using var stream = zipEntry.Open();
                using var sink = new MemoryStream();
                stream.CopyTo(sink);
                if (zipEntry.FullName.Equals("META/info.json", StringComparison.OrdinalIgnoreCase) && sink.Length > 0) meta = true;
            }
            return meta || file.Extras.Count == 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException) { return false; }
    }

    private static async Task<bool> IsCachedVerifiedAsync(string path, string stamp, CancellationToken token)
    {
        try
        {
            if (!File.Exists(path) || !File.Exists(stamp)) return false;
            string expected = (await File.ReadAllTextAsync(stamp, token).ConfigureAwait(false)).Trim();
            if (expected.Length != 64) return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            return actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal sealed class PlskinV2PackageProvider : IFileSkinPackageProvider
{
    private readonly string _packagePath;
    private readonly string _key;
    private readonly string _cacheDirectory;
    private readonly object _sync = new();
    private PlskinV2PackageStore? _store;

    public PlskinV2PackageProvider(string packagePath, string cacheDirectory, string packageKeyBase64 = CslolSkinService.DefaultPackageKey)
    {
        _packagePath = packagePath;
        _cacheDirectory = cacheDirectory;
        _key = packageKeyBase64;
    }

    public string Id => "plskin-v2";
    public FileSkinResourceSource Source => FileSkinResourceSource.CompactV2;
    public bool IsManifestArtifact => false;

    public async Task<string?> TryResolveAsync(CslolSkinEntry entry, string? gamePath = null, CancellationToken cancellationToken = default)
    {
        if (!PlskinV2PackageStore.IsV2(_packagePath)) return null;
        PlskinV2PackageStore store;
        lock (_sync) store = _store ??= new PlskinV2PackageStore(_packagePath, _key);
        return await store.ExtractAsync(entry, _cacheDirectory, cancellationToken).ConfigureAwait(false);
    }
}
