using System.IO.Hashing;
using LOL_GameAssistant.Infrastructure.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class PackAuditTests
{
    [Fact]
    public void PropRequiresCompleteRecordsAndResolvedDependencies()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("PROP"u8);
        writer.Write(3);
        writer.Write(1);
        writer.Write((ushort)5);
        writer.Write("A.bin"u8);
        writer.Write(1);
        writer.Write(123);
        writer.Write(6);
        writer.Write(456);
        writer.Write((ushort)0);
        var data = bytes.ToArray();
        var hashes = new HashSet<ulong> { XxHash64.HashToUInt64("a.bin"u8) };
        Assert.Equal(new uint[] { 456 }, PackAudit.Inspect(data, hashes));
        Assert.True(PackAudit.LinksTo(data, "a.bin"));
        Assert.False(PackAudit.LinksTo(data, "a.bi"));
        Assert.False(PackAudit.LinksTo(data, "b.bin"));
        Assert.Throws<InvalidDataException>(() => PackAudit.Inspect(data, []));
        Assert.Throws<InvalidDataException>(() => PackAudit.Inspect(data[..^1], hashes));
        Assert.Throws<InvalidDataException>(() => PackAudit.Inspect([.. data, 0], hashes));
    }

    [Fact]
    public void BadChunkHashAndOutOfBoundsAreRejected()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, "ABCD"u8.ToArray());
            var entry = new WadFile.Entry(1, 0, 0, 4, 4, 0, XxHash3.HashToUInt64("ABCD"u8));
            Assert.Equal("ABCD"u8.ToArray(), PackAudit.Read(path, entry));
            Assert.Throws<InvalidDataException>(() => PackAudit.Read(path, entry with { Offset = 1 }));
            Assert.Throws<InvalidDataException>(() => PackAudit.Read(path, entry with { Checksum = 1 }));
        }
        finally { File.Delete(path); }
    }
}
