using System.Buffers.Binary;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class WadPatcherTests
{
    private sealed record Fixture(string Directory);

    private static Fixture NewFixture()
    {
        string directory = Path.Combine(Path.GetTempPath(), "lga-wad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return new(directory);
    }

    /// <summary>按真实 RW 3.4 布局造一个最小 WAD：272 字节头 + 32 字节目录 + 数据区。</summary>
    private static string BuildWad(string path, params (ulong Hash, byte[] Payload, uint Size, uint Type, ulong Check)[] chunks)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        var header = new byte[WadFile.HeaderSize];
        header[0] = (byte)'R';
        header[1] = (byte)'W';
        header[2] = 3;
        header[3] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(WadFile.TocCountOffset), (uint)chunks.Length);
        stream.Write(header);
        var entries = new byte[chunks.Length * WadFile.EntrySize];
        long offset = WadFile.TocStart + (long)chunks.Length * WadFile.EntrySize;
        for (int i = 0; i < chunks.Length; i++)
        {
            Span<byte> item = entries.AsSpan(i * WadFile.EntrySize, WadFile.EntrySize);
            BinaryPrimitives.WriteUInt64LittleEndian(item, chunks[i].Hash);
            BinaryPrimitives.WriteUInt32LittleEndian(item[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32LittleEndian(item[12..], (uint)chunks[i].Payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(item[16..], chunks[i].Size);
            BinaryPrimitives.WriteUInt32LittleEndian(item[20..], chunks[i].Type);
            BinaryPrimitives.WriteUInt64LittleEndian(item[24..], chunks[i].Check);
            offset += chunks[i].Payload.Length;
        }
        stream.Write(entries);
        foreach (var chunk in chunks) stream.Write(chunk.Payload);
        return path;
    }

    private static byte[] Bytes(int count, byte seed = 0x41)
    {
        var data = new byte[count];
        for (int i = 0; i < count; i++) data[i] = (byte)(seed + i % 7);
        return data;
    }

    [Fact]
    public void Apply_overwrites_in_place_when_payload_fits()
    {
        string directory = NewFixture().Directory;
        try
        {
            string wad = BuildWad(Path.Combine(directory, "base.wad.client"),
                (1UL, Bytes(16), 64u, 3u, 0xAAAUL),
                (2UL, Bytes(32, 0x10), 128u, 3u, 0xBBBUL),
                (3UL, Bytes(8, 0x20), 8u, 0u, 0xCCCUL));
            long originalLength = new FileInfo(wad).Length;
            uint originalOffset = WadFile.Read(wad).ByHash[2UL].Offset;
            byte[] replacement = Bytes(24, 0x90);

            WadPatchResult result = WadPatcher.Apply(wad, [new WadChunk(2UL, replacement, 200u, 3u, 0xDDDUL)]);

            Assert.True(result.Ok);
            Assert.Equal(1, result.Patched);
            Assert.Equal(0, result.BytesAppended);                       // 装得下就原地覆盖
            Assert.Equal(originalLength, new FileInfo(wad).Length);

            WadFile.Table table = WadFile.Read(wad);
            WadFile.Entry entry = table.ByHash[2UL];
            Assert.Equal(originalOffset, entry.Offset);
            Assert.Equal((uint)replacement.Length, entry.CompressedSize);
            Assert.Equal(200u, entry.Size);
            Assert.Equal(3u, entry.Type);
            Assert.Equal(0xDDDUL, entry.Checksum);

            using var stream = File.OpenRead(wad);
            stream.Position = entry.Offset;
            var payload = new byte[entry.CompressedSize];
            stream.ReadExactly(payload);
            Assert.Equal(replacement, payload);
            Assert.Equal(64u, table.ByHash[1UL].Size);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Apply_appends_when_payload_is_larger()
    {
        string directory = NewFixture().Directory;
        try
        {
            string wad = BuildWad(Path.Combine(directory, "base.wad.client"), (1UL, Bytes(16), 16u, 3u, 1UL));
            long originalLength = new FileInfo(wad).Length;
            byte[] replacement = Bytes(40, 0x55);

            WadPatchResult result = WadPatcher.Apply(wad, [new WadChunk(1UL, replacement, 40u, 3u, 2UL)]);

            Assert.True(result.Ok);
            Assert.Equal(40, result.BytesAppended);
            WadFile.Entry entry = WadFile.Read(wad).ByHash[1UL];
            Assert.Equal(originalLength, entry.Offset);
            Assert.Equal(originalLength + 40, new FileInfo(wad).Length);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Apply_missing_chunk_fails_without_touching_file()
    {
        string directory = NewFixture().Directory;
        try
        {
            string wad = BuildWad(Path.Combine(directory, "base.wad.client"), (1UL, Bytes(16), 16u, 3u, 1UL));
            long before = new FileInfo(wad).Length;

            WadPatchResult result = WadPatcher.Apply(wad, [new WadChunk(9UL, Bytes(4), 4u, 3u, 2UL)]);

            Assert.False(result.Ok);
            Assert.Equal([9UL], result.Missing);
            Assert.Equal(before, new FileInfo(wad).Length);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Apply_twice_keeps_both_payloads()
    {
        string directory = NewFixture().Directory;
        try
        {
            string wad = BuildWad(Path.Combine(directory, "base.wad.client"),
                (1UL, Bytes(8), 8u, 3u, 0UL),
                (2UL, Bytes(8, 0x30), 8u, 3u, 0UL));

            Assert.True(WadPatcher.Apply(wad, [new WadChunk(1UL, Bytes(12, 0x50), 12u, 3u, 11UL)]).Ok);
            Assert.True(WadPatcher.Apply(wad, [new WadChunk(2UL, Bytes(14, 0x60), 14u, 3u, 22UL)]).Ok);

            WadFile.Table table = WadFile.Read(wad);
            Assert.Equal(11UL, table.ByHash[1UL].Checksum);
            Assert.Equal(22UL, table.ByHash[2UL].Checksum);
            Assert.Equal(12u, table.ByHash[1UL].CompressedSize);
            Assert.Equal(14u, table.ByHash[2UL].CompressedSize);
            Assert.True(table.ByHash[2UL].Offset > table.ByHash[1UL].Offset);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void ReadChunks_reads_a_mod_wad()
    {
        string directory = NewFixture().Directory;
        try
        {
            string mod = BuildWad(Path.Combine(directory, "mod_0.wad.client"),
                (0x4516f95b33af71e0UL, Bytes(120), 300u, 3u, 0x1234UL),
                (0x672949f52208e06dUL, Bytes(60, 0x77), 150u, 3u, 0x5678UL));

            IReadOnlyList<WadChunk> chunks = WadPatcher.ReadChunks(mod);

            Assert.Equal(2, chunks.Count);
            Assert.Equal(0x4516f95b33af71e0UL, chunks[0].Hash);
            Assert.Equal(120, chunks[0].Payload.Length);
            Assert.Equal(300u, chunks[0].Size);
            Assert.Equal(0x1234UL, chunks[0].Checksum);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Store_records_patches_and_survives_reload()
    {
        string directory = NewFixture().Directory;
        try
        {
            var store = new ChampionBaseStore(directory);
            string stage = Path.Combine(directory, "_staging", "overlay");
            Directory.CreateDirectory(stage);
            ChampionBase created = store.Publish("Vayne", "stamp-1", "seed-sha", "Vayne-12.vayne", stage);
            Assert.True(Directory.Exists(created.Directory));
            Assert.True(Directory.Exists(created.OverlayDirectory));
            Assert.False(Directory.Exists(stage));

            store.Record(created, 2, 2904);
            ChampionBase? loaded = store.Read("Vayne");

            Assert.NotNull(loaded);
            Assert.Equal(2, loaded!.Patches);
            Assert.Equal(2904, loaded.BytesAppended);
            Assert.True(loaded.Matches("stamp-1"));
            Assert.False(loaded.Matches("stamp-2"));
        }
        finally { Directory.Delete(directory, true); }
    }

    /// <summary>真实样本回放：LGA_WAD_SAMPLE 指向游戏 wad，LGA_MOD_WAD_SAMPLE 指向导入产物。</summary>
    [Fact]
    public void Real_sample_patch_matches_mod_entries()
    {
        string? game = Environment.GetEnvironmentVariable("LGA_WAD_SAMPLE");
        string? mod = Environment.GetEnvironmentVariable("LGA_MOD_WAD_SAMPLE");
        if (string.IsNullOrWhiteSpace(game) || string.IsNullOrWhiteSpace(mod) || !File.Exists(game) || !File.Exists(mod)) return;

        string copy = Path.Combine(Path.GetTempPath(), "lga-real-" + Guid.NewGuid().ToString("N") + ".wad.client");
        File.Copy(game, copy);
        try
        {
            long before = new FileInfo(copy).Length;
            IReadOnlyList<WadChunk> chunks = WadPatcher.ReadChunks(mod);
            WadPatchResult result = WadPatcher.Apply(copy, chunks);

            Assert.True(result.Ok);
            Assert.Equal(chunks.Count, result.Patched);
            Assert.Equal(before + chunks.Sum(chunk => (long)chunk.Payload.Length), new FileInfo(copy).Length);

            WadFile.Table baseTable = WadFile.Read(game);
            WadFile.Table patchedTable = WadFile.Read(copy);
            Assert.Equal(baseTable.Count, patchedTable.Count);

            using var stream = File.OpenRead(copy);
            foreach (WadChunk chunk in chunks)
            {
                WadFile.Entry entry = patchedTable.ByHash[chunk.Hash];
                Assert.Equal((uint)chunk.Payload.Length, entry.CompressedSize);
                Assert.Equal(chunk.Size, entry.Size);
                Assert.Equal(chunk.Type, entry.Type);
                Assert.Equal(chunk.Checksum, entry.Checksum);
                var payload = new byte[entry.CompressedSize];
                stream.Position = entry.Offset;
                stream.ReadExactly(payload);
                Assert.Equal(chunk.Payload, payload);
            }
        }
        finally { File.Delete(copy); }
    }
}
