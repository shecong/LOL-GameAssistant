using System.Buffers.Binary;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class SkinPackKeysTests
{
    [Fact]
    public void Fnv1a32_matches_known_entry_keys()
    {
        // 这两个值是从客户端 skin0.bin / skin11.bin 里读出来的入口键
        Assert.Equal(0x0971edc2u, SkinPackKeys.Fnv1a32("characters/vayne/skins/skin0"));
        Assert.Equal(0xd55bda6cu, SkinPackKeys.Fnv1a32("characters/vayne/skins/skin11"));
    }

    [Fact]
    public void FindLinkKey_reads_value_after_property_marker()
    {
        var bin = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(8), SkinPackKeys.LinkProperty);
        bin[12] = 0x84;                                   // 类型字节
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(13), 0x656a8270);

        Assert.Equal(0x656a8270u, SkinPackKeys.FindLinkKey(bin));
    }

    [Fact]
    public void FindLinkKey_returns_null_without_marker()
    {
        Assert.Null(SkinPackKeys.FindLinkKey(new byte[16]));
    }

    [Fact]
    public void SwapKeys_replaces_both_keys_without_touching_other_bytes()
    {
        var bin = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(0), 0x11111111);
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(4), 0x22222222);
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(8), 0x11111111);
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(12), 0x33333333);
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(16), 0x22222222);

        byte[] swapped = SkinPackKeys.SwapKeys(bin, 0x11111111, 0xAAAAAAAA, 0x22222222, 0xBBBBBBBB,
            out int hits1, out int hits2);

        Assert.Equal(2, hits1);
        Assert.Equal(2, hits2);
        Assert.Equal(0xAAAAAAAAu, BinaryPrimitives.ReadUInt32LittleEndian(swapped.AsSpan(0)));
        Assert.Equal(0xBBBBBBBBu, BinaryPrimitives.ReadUInt32LittleEndian(swapped.AsSpan(4)));
        Assert.Equal(0xAAAAAAAAu, BinaryPrimitives.ReadUInt32LittleEndian(swapped.AsSpan(8)));
        Assert.Equal(0x33333333u, BinaryPrimitives.ReadUInt32LittleEndian(swapped.AsSpan(12)));
        Assert.Equal(0xBBBBBBBBu, BinaryPrimitives.ReadUInt32LittleEndian(swapped.AsSpan(16)));
        Assert.Equal(0x11111111u, BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(0)));  // 原数组不变
    }
}
