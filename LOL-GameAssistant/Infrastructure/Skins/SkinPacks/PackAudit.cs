using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using ZstdSharp;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>Reads and validates WAD chunks used by v1 skin package adaptation.</summary>
public static class PackAudit
{
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    internal static byte[] Read(string path, WadFile.Entry e, bool importedArchive = false)
    {
        using var stream = File.OpenRead(path);
        Require(e.CompressedSize is > 0 and <= 33554432 && e.Size is > 0 and <= 33554432 &&
            (long)e.Offset + e.CompressedSize <= stream.Length, "WAD bounds");
        stream.Position = e.Offset;
        var data = new byte[e.CompressedSize];
        stream.ReadExactly(data);
        // Sunshine Builder 1.0 stores the first eight SHA-256 bytes on plain chunks.
        Require(XxHash3.HashToUInt64(data) == e.Checksum ||
            (importedArchive && (e.Type & 15) == 0 &&
             System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(data)) == e.Checksum),
            "WAD checksum: " + e.Hash.ToString("x16"));
        if ((e.Type & 15) == 0 && e.Size == data.Length) return data;
        Require((e.Type & 15) == 3, "Unsupported compression");
        using var decoder = new Decompressor();
        var raw = new byte[e.Size];
        Require(decoder.Unwrap(data.AsSpan(), raw.AsSpan()) == raw.Length, "Decoded size");
        return raw;
    }

    internal static uint[] Inspect(byte[] raw, HashSet<ulong> available)
    {
        using var b = new BinaryReader(new MemoryStream(raw));
        Require(b.ReadUInt32() == 0x504f5250 && b.ReadUInt32() is 2 or 3, "Unsupported PROP");
        int links = b.ReadInt32();
        Require(links is >= 0 and < 65536, "PROP links");
        for (int i = 0; i < links; i++)
        {
            string link = Encoding.UTF8.GetString(b.ReadBytes(b.ReadUInt16()));
            Require(available.Contains(XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(link.ToLowerInvariant()))), "Missing dependency: " + link);
        }
        int count = b.ReadInt32();
        Require(count is > 0 and < 65536, "PROP entries");
        b.BaseStream.Seek(4L * count, SeekOrigin.Current);
        var keys = new uint[count];
        for (int i = 0; i < count; i++)
        {
            uint size = b.ReadUInt32();
            long end = b.BaseStream.Position + size;
            Require(size >= 6 && end <= raw.Length, "PROP entry bounds");
            keys[i] = b.ReadUInt32();
            b.BaseStream.Position = end;
        }
        Require(b.BaseStream.Position == raw.Length, "PROP trailing data");
        return keys;
    }

    internal static bool LinksTo(byte[] definition, string path)
    {
        ulong expected = XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
        using var reader = new BinaryReader(new MemoryStream(definition));
        reader.BaseStream.Position = 8;
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            string link = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16()));
            if (XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(link.ToLowerInvariant())) == expected) return true;
        }
        return false;
    }
}
