using System.Buffers.Binary;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 皮肤定义里的两个入口键：路径键（角色数据）与特效表键（link 属性指向）。
/// 纯算法，无外部依赖，测试项目直接引用。
/// </summary>
internal static class SkinPackKeys
{
    public const uint LinkProperty = 0x62286e7e;

    public static uint Fnv1a32(string text)
    {
        Span<byte> buffer = text.Length <= 256 ? stackalloc byte[text.Length * 4] : new byte[text.Length * 4];
        int length = System.Text.Encoding.UTF8.GetBytes(text, buffer);
        uint hash = 0x811C9DC5;
        for (int i = 0; i < length; i++)
        {
            hash ^= buffer[i];
            hash *= 0x01000193;
        }
        return hash;
    }

    public static string Key1Path(string championDir, int skinNum) =>
        $"characters/{championDir}/skins/skin{skinNum}";

    /// <summary>找 link 属性（0x62286e7e + 1 字节类型 + u32 键），返回该键。</summary>
    public static uint? FindLinkKey(ReadOnlySpan<byte> bin)
    {
        Span<byte> marker = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(marker, LinkProperty);
        for (int i = 0; i <= bin.Length - 9; i++)
        {
            if (bin[i] != marker[0] || bin[i + 1] != marker[1] || bin[i + 2] != marker[2] || bin[i + 3] != marker[3]) continue;
            return BinaryPrimitives.ReadUInt32LittleEndian(bin[(i + 5)..]);
        }
        return null;
    }

    /// <summary>把两个入口键的旧值全部替换成新值，返回替换后的字节。</summary>
    public static byte[] SwapKeys(byte[] bin, uint oldKey1, uint newKey1, uint oldKey2, uint newKey2,
        out int hits1, out int hits2)
    {
        hits1 = 0;
        hits2 = 0;
        var result = (byte[])bin.Clone();
        Span<byte> old1 = stackalloc byte[4];
        Span<byte> new1 = stackalloc byte[4];
        Span<byte> old2 = stackalloc byte[4];
        Span<byte> new2 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(old1, oldKey1);
        BinaryPrimitives.WriteUInt32LittleEndian(new1, newKey1);
        BinaryPrimitives.WriteUInt32LittleEndian(old2, oldKey2);
        BinaryPrimitives.WriteUInt32LittleEndian(new2, newKey2);
        for (int i = 0; i <= result.Length - 4; i++)
        {
            if (result[i] == old1[0] && result[i + 1] == old1[1] && result[i + 2] == old1[2] && result[i + 3] == old1[3])
            {
                new1.CopyTo(result.AsSpan(i));
                hits1++;
                i += 3;
            }
            else if (result[i] == old2[0] && result[i + 1] == old2[1] && result[i + 2] == old2[2] && result[i + 3] == old2[3])
            {
                new2.CopyTo(result.AsSpan(i));
                hits2++;
                i += 3;
            }
        }
        return result;
    }
}
