using System.Buffers.Binary;
using System.IO.Hashing;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>
/// 闭式解 XXH3-64 后缀（Rose <c>injection/wadalign/xxh3_align.py</c> 的移植）。
/// 给定前缀、总长度、目标哈希，算出后 32 字节，使整块字节的 XXH3-64 等于槽位原校验和。
/// 这样换掉槽位内容后 TOC 里的 checksum 不用改，WAD 头部签名也保持有效。
/// </summary>
internal static class Xxh3Align
{
    private const ulong M64 = 0xFFFFFFFFFFFFFFFFUL;
    private const ulong Prime32_1 = 0x9E3779B1UL;
    private const ulong Prime32_2 = 0x85EBCA77UL;
    private const ulong Prime32_3 = 0xC2B2AE3DUL;
    private const ulong Prime64_1 = 0x9E3779B185EBCA87UL;
    private const ulong Prime64_2 = 0xC2B2AE3D27D4EB4FUL;
    private const ulong Prime64_3 = 0x165667B19E3779F9UL;
    private const ulong Prime64_4 = 0x85EBCA77C2B2AE63UL;
    private const ulong Prime64_5 = 0x27D4EB2F165667C5UL;
    private const ulong AvalanchePrime = 0x165667919E3779F9UL;

    private static readonly ulong InvAvalanchePrime = Inverse(AvalanchePrime);
    private static readonly ulong InvPrime32_1 = Inverse(Prime32_1);

    private static readonly byte[] KSecret =
    {
        0xB8, 0xFE, 0x6C, 0x39, 0x23, 0xA4, 0x4B, 0xBE, 0x7C, 0x01, 0x81, 0x2C, 0xF7, 0x21, 0xAD, 0x1C,
        0xDE, 0xD4, 0x6D, 0xE9, 0x83, 0x90, 0x97, 0xDB, 0x72, 0x40, 0xA4, 0xA4, 0xB7, 0xB3, 0x67, 0x1F,
        0xCB, 0x79, 0xE6, 0x4E, 0xCC, 0xC0, 0xE5, 0x78, 0x82, 0x5A, 0xD0, 0x7D, 0xCC, 0xFF, 0x72, 0x21,
        0xB8, 0x08, 0x46, 0x74, 0xF7, 0x43, 0x24, 0x8E, 0xE0, 0x35, 0x90, 0xE6, 0x81, 0x3A, 0x26, 0x4C,
        0x3C, 0x28, 0x52, 0xBB, 0x91, 0xC3, 0x00, 0xCB, 0x88, 0xD0, 0x65, 0x8B, 0x1B, 0x53, 0x2E, 0xA3,
        0x71, 0x64, 0x48, 0x97, 0xA2, 0x0D, 0xF9, 0x4E, 0x38, 0x19, 0xEF, 0x46, 0xA9, 0xDE, 0xAC, 0xD8,
        0xA8, 0xFA, 0x76, 0x3F, 0xE3, 0x9C, 0x34, 0x3F, 0xF9, 0xDC, 0xBB, 0xC7, 0xC7, 0x0B, 0x4F, 0x1D,
        0x8A, 0x51, 0xE0, 0x4B, 0xCD, 0xB4, 0x59, 0x31, 0xC8, 0x9F, 0x7E, 0xC9, 0xD9, 0x78, 0x73, 0x64,
        0xEA, 0xC5, 0xAC, 0x83, 0x34, 0xD3, 0xEB, 0xC3, 0xC5, 0x81, 0xA0, 0xFF, 0xFA, 0x13, 0x63, 0xEB,
        0x17, 0x0D, 0xDD, 0x51, 0xB7, 0xF0, 0xDA, 0x49, 0xD3, 0x16, 0x55, 0x26, 0x29, 0xD4, 0x68, 0x9E,
        0x2B, 0x16, 0xBE, 0x58, 0x7D, 0x47, 0xA1, 0xFC, 0x8F, 0xF8, 0xB8, 0xD1, 0x7A, 0xD0, 0x31, 0xCE,
        0x45, 0xCB, 0x3A, 0x8F, 0x95, 0x16, 0x04, 0x28, 0xAF, 0xD7, 0xFB, 0xCA, 0xBB, 0x4B, 0x40, 0x7E,
    };

    private static ulong Inverse(ulong value)
    {
        // 牛顿迭代求奇数在 2^64 下的逆元。
        ulong x = 1;
        for (int i = 0; i < 6; i++) x = unchecked(x * (2 - value * x));
        return x;
    }

    private static ulong ReadU64(byte[] data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));

    private static void WriteU64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), value);

    private static void Acc512(ulong[] acc, byte[] buf, int dataOffset, int secretOffset, int startLane = 0)
    {
        unchecked
        {
            for (int i = startLane; i < 8; i++)
            {
                ulong dv = ReadU64(buf, dataOffset + i * 8);
                ulong sk = ReadU64(KSecret, secretOffset + i * 8);
                ulong dk = dv ^ sk;
                acc[i ^ 1] += dv;
                acc[i] += (dk & 0xFFFFFFFFUL) * (dk >> 32);
            }
        }
    }

    private static void AccumulateBlocks(ulong[] acc, byte[] buf, int first, int last)
    {
        unchecked
        {
            for (int b = first; b < last; b++)
            {
                // 一个整块 16 条 stripe 的累加量一次算完（Rose 用 numpy 向量化的同一运算）。
                ulong[] sums = new ulong[8];
                for (int s = 0; s < 16; s++)
                {
                    int baseOff = b * 1024 + s * 64;
                    for (int i = 0; i < 8; i++)
                    {
                        ulong dv = ReadU64(buf, baseOff + i * 8);
                        ulong dk = dv ^ ReadU64(KSecret, s * 8 + i * 8);
                        sums[i] += (dk & 0xFFFFFFFFUL) * (dk >> 32);
                        sums[i ^ 1] += dv;
                    }
                }
                for (int i = 0; i < 8; i++)
                {
                    ulong x = acc[i] + sums[i];
                    x ^= x >> 47;
                    acc[i] = (x ^ ReadU64(KSecret, 128 + i * 8)) * Prime32_1;
                }
            }
        }
    }

    private static void Scramble(ulong[] acc, int secretOffset)
    {
        unchecked
        {
            for (int i = 0; i < 8; i++)
            {
                ulong sk = ReadU64(KSecret, secretOffset + i * 8);
                acc[i] ^= acc[i] >> 47;
                acc[i] ^= sk;
                acc[i] *= Prime32_1;
            }
        }
    }

    private static ulong ScrambleLane(ulong x, ulong sk)
    {
        unchecked
        {
            x ^= x >> 47;
            x ^= sk;
            return x * Prime32_1;
        }
    }

    private static ulong InvScrambleLane(ulong x, ulong sk)
    {
        unchecked
        {
            x *= InvPrime32_1;
            x ^= sk;
            return x ^ (x >> 47);
        }
    }

    private static ulong InvAvalanche(ulong value)
    {
        unchecked
        {
            ulong h2 = value ^ (value >> 32);
            ulong h1 = h2 * InvAvalanchePrime;
            return h1 ^ (h1 >> 37);
        }
    }

    private static ulong[] AccInit() =>
    [
        Prime32_3, Prime64_1, Prime64_2, Prime64_3,
        Prime64_4, Prime32_2, Prime64_5, Prime32_1,
    ];

    private static ulong TargetMix(ulong targetHash, int totalLen, ulong[] acc)
    {
        unchecked
        {
            ulong targetRes = InvAvalanche(targetHash);
            ulong other = (ulong)totalLen * Prime64_1;
            for (int i = 1; i <= 3; i++)
            {
                ulong s0 = ReadU64(KSecret, 11 + i * 16);
                ulong s1 = ReadU64(KSecret, 11 + i * 16 + 8);
                UInt128 prod = (UInt128)(acc[2 * i] ^ s0) * (acc[2 * i + 1] ^ s1);
                other += (ulong)prod ^ (ulong)(prod >> 64);
            }
            return targetRes - other;
        }
    }

    private static void WriteWindow(byte[] buf, int offA, int offB, ulong delta0, ulong delta1,
        ulong k0a, ulong k1a, ulong k0b, ulong k1b)
    {
        unchecked
        {
            ulong t0 = delta0 - (k1a & 0xFFFFFFFFUL) - ((k1b >> 32) << 32);
            ulong d1a = ((t0 >> 32) << 32) | (k1a & 0xFFFFFFFFUL);
            ulong d1b = (k1b & 0xFFFFFFFF00000000UL) | (t0 & 0xFFFFFFFFUL);

            ulong t1 = delta1 - (k0a & 0xFFFFFFFFUL) - ((k0b >> 32) << 32);
            ulong d0a = ((t1 >> 32) << 32) | (k0a & 0xFFFFFFFFUL);
            ulong d0b = (k0b & 0xFFFFFFFF00000000UL) | (t1 & 0xFFFFFFFFUL);

            WriteU64(buf, offA, d0a);
            WriteU64(buf, offA + 8, d1a);
            WriteU64(buf, offB, d0b);
            WriteU64(buf, offB + 8, d1b);
        }
    }

    private static (int S0, int S1)? TailPlan(int totalLen, int lastStart, int prefixLen)
    {
        int nbStripes = ((totalLen - 1) - lastStart) / 64;
        int s0 = Math.Max(0, (prefixLen - lastStart + 63) / 64);
        int s1 = s0 + 1;
        if (s1 >= nbStripes) return null;
        if (lastStart + s1 * 64 + 16 > totalLen - 64) return null;
        return (s0, s1);
    }

    private static void SolveTail(ulong[] acc, byte[] buf, int totalLen, ulong targetHash,
        int nbBlocks, int lastStart, (int S0, int S1) plan)
    {
        unchecked
        {
            var (s0, s1) = plan;
            AccumulateBlocks(acc, buf, 0, nbBlocks);
            int nbStripes = ((totalLen - 1) - lastStart) / 64;
            for (int s = 0; s < nbStripes; s++)
                Acc512(acc, buf, lastStart + s * 64, s * 8, s == s0 || s == s1 ? 2 : 0);
            Acc512(acc, buf, totalLen - 64, 121);

            ulong targetMix0 = TargetMix(targetHash, totalLen, acc);
            ulong k0 = ReadU64(KSecret, 11);
            ulong k1 = ReadU64(KSecret, 19);
            ulong wantD0 = (targetMix0 ^ k0) - acc[0];
            ulong wantD1 = (1 ^ k1) - acc[1];

            ulong k0a = ReadU64(KSecret, 8 * s0);
            ulong k1a = ReadU64(KSecret, 8 * s0 + 8);
            ulong k0b = ReadU64(KSecret, 8 * s1);
            ulong k1b = ReadU64(KSecret, 8 * s1 + 8);
            WriteWindow(buf, lastStart + s0 * 64, lastStart + s1 * 64, wantD0, wantD1, k0a, k1a, k0b, k1b);
        }
    }

    private static void SolveBlock(ulong[] acc, byte[] buf, int totalLen, ulong targetHash,
        int nbBlocks, int lastStart, int prefixLen)
    {
        unchecked
        {
            int baseOff = (nbBlocks - 1) * 1024;
            int s0 = 0;
            while (baseOff + s0 * 64 < prefixLen) s0 += 2;
            if (s0 + 1 >= 16) throw new InvalidDataException("prefix reaches too far into the last full block to solve");
            int s1 = s0 + 1;

            AccumulateBlocks(acc, buf, 0, nbBlocks - 1);
            for (int s = 0; s < 16; s++)
                Acc512(acc, buf, baseOff + s * 64, s * 8, s == s0 || s == s1 ? 2 : 0);
            ulong[] pre = (ulong[])acc.Clone();
            Scramble(acc, 128);

            int nbStripes = ((totalLen - 1) - lastStart) / 64;
            for (int s = 0; s < nbStripes; s++)
                Acc512(acc, buf, lastStart + s * 64, s * 8);
            Acc512(acc, buf, totalLen - 64, 121);

            ulong targetMix0 = TargetMix(targetHash, totalLen, acc);
            ulong k0 = ReadU64(KSecret, 11);
            ulong k1 = ReadU64(KSecret, 19);
            ulong wantAcc0 = targetMix0 ^ k0;
            ulong wantAcc1 = 1 ^ k1;

            ulong sk0 = ReadU64(KSecret, 128);
            ulong sk1 = ReadU64(KSecret, 136);
            ulong d0 = wantAcc0 - acc[0];
            ulong d1 = wantAcc1 - acc[1];
            ulong pre0 = InvScrambleLane(ScrambleLane(pre[0], sk0) + d0, sk0);
            ulong pre1 = InvScrambleLane(ScrambleLane(pre[1], sk1) + d1, sk1);
            ulong delta0 = pre0 - pre[0];
            ulong delta1 = pre1 - pre[1];

            ulong k0a = ReadU64(KSecret, 8 * s0);
            ulong k1a = ReadU64(KSecret, 8 * s0 + 8);
            ulong k0b = ReadU64(KSecret, 8 * s1);
            ulong k1b = ReadU64(KSecret, 8 * s1 + 8);
            WriteWindow(buf, baseOff + s0 * 64, baseOff + s1 * 64, delta0, delta1, k0a, k1a, k0b, k1b);
        }
    }

    private static ulong Mul128Fold64(ulong a, ulong b)
    {
        unchecked
        {
            UInt128 p = (UInt128)a * b;
            return (ulong)p ^ (ulong)(p >> 64);
        }
    }

    private static bool Last32Ok(int totalLen, int prefixLen) =>
        (totalLen - 1) % 64 >= 31 && prefixLen <= totalLen - 32;

    private static bool BlockOk(int totalLen, int nbBlocks, int prefixLen)
    {
        if (nbBlocks < 1) return false;
        int baseOff = (nbBlocks - 1) * 1024;
        int s0 = 0;
        while (baseOff + s0 * 64 < prefixLen) s0 += 2;
        return s0 + 1 < 16 && baseOff + (s0 + 1) * 64 + 16 <= totalLen - 64;
    }

    private static void SolveLast32(ulong[] acc, byte[] buf, int totalLen, ulong targetHash,
        int nbBlocks, int lastStart)
    {
        unchecked
        {
            AccumulateBlocks(acc, buf, 0, nbBlocks);
            int nbStripes = ((totalLen - 1) - lastStart) / 64;
            for (int s = 0; s < nbStripes; s++)
                Acc512(acc, buf, lastStart + s * 64, s * 8);

            int off = totalLen - 64;
            const int secOff = 121;
            for (int i = 0; i < 4; i++)
            {
                ulong dv = ReadU64(buf, off + i * 8);
                ulong sk = ReadU64(KSecret, secOff + i * 8);
                ulong dk = dv ^ sk;
                acc[i ^ 1] += dv;
                acc[i] += (dk & 0xFFFFFFFFUL) * (dk >> 32);
            }

            ulong[] k = new ulong[8];
            for (int i = 0; i < 8; i++) k[i] = ReadU64(KSecret, 11 + i * 8);
            ulong headMix = Mul128Fold64(acc[0] ^ k[0], acc[1] ^ k[1])
                + Mul128Fold64(acc[2] ^ k[2], acc[3] ^ k[3]);
            ulong wantSum = InvAvalanche(targetHash) - (ulong)totalLen * Prime64_1;
            ulong want45 = wantSum - headMix;

            ulong sk4 = ReadU64(KSecret, secOff + 32);
            ulong sk5 = ReadU64(KSecret, secOff + 40);
            ulong sk6 = ReadU64(KSecret, secOff + 48);
            ulong sk7 = ReadU64(KSecret, secOff + 56);

            ulong dv4 = (1 ^ k[5]) - acc[5];
            ulong dv6 = ((1UL << 32) ^ k[7]) - acc[7];
            ulong d4 = dv4 ^ sk4;
            ulong d6 = dv6 ^ sk6;

            ulong sk5Lo = sk5 & 0xFFFFFFFFUL;
            ulong sk7Lo = sk7 & 0xFFFFFFFFUL;
            ulong acc4Base = acc[4] + sk5Lo + (d4 & 0xFFFFFFFFUL) * (d4 >> 32);
            ulong acc6Base = acc[6] + sk7Lo + (d6 & 0xFFFFFFFFUL) * (d6 >> 32);

            ulong x6Lo = (acc6Base ^ k[6]) & 0xFFFFFFFFUL;
            ulong m45Lo = (acc4Base ^ k[4]) & 0xFFFFFFFFUL;
            ulong want67Lo = (want45 - m45Lo) & 0xFFFFFFFFUL;
            ulong dv7Hi = ((want67Lo ^ (k[6] >> 32)) - (acc6Base >> 32)) & 0xFFFFFFFFUL;
            ulong mix67 = (x6Lo << 32) | want67Lo;

            ulong want45Rest = want45 - mix67;
            ulong wantAcc4Hi = (want45Rest ^ k[4]) >> 32;
            ulong dv5Hi = (wantAcc4Hi - (acc4Base >> 32)) & 0xFFFFFFFFUL;

            WriteU64(buf, off + 32, dv4);
            WriteU64(buf, off + 40, (dv5Hi << 32) | sk5Lo);
            WriteU64(buf, off + 48, dv6);
            WriteU64(buf, off + 56, (dv7Hi << 32) | sk7Lo);
        }
    }

    private static string? ChooseConstruction(int prefixLen, int totalLen)
    {
        if (totalLen <= 240) return null;
        int nbBlocks = (totalLen - 1) / 1024;
        int lastStart = nbBlocks * 1024;
        if (TailPlan(totalLen, lastStart, prefixLen) is not null) return "tail";
        if (BlockOk(totalLen, nbBlocks, prefixLen)) return "block";
        if (Last32Ok(totalLen, prefixLen)) return "last32";
        return null;
    }

    /// <summary>槽位原始 csz 能容纳的最长前缀（zstd 帧 + skippable 帧头）。</summary>
    internal static int PrefixBudget(int csz)
    {
        if (csz <= 240) return 0;
        int nbBlocks = (csz - 1) / 1024;
        int lastStart = nbBlocks * 1024;
        int tail = 0;
        if (TailPlan(csz, lastStart, 1) is not null)
        {
            int lo = 1, hi = csz;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (TailPlan(csz, lastStart, mid) is not null) lo = mid;
                else hi = mid - 1;
            }
            tail = lo;
        }
        int block = 0;
        if (nbBlocks >= 1)
        {
            int baseOff = (nbBlocks - 1) * 1024;
            int s0 = Math.Min(14, (csz - baseOff - 80) / 64 - 1);
            s0 -= s0 % 2;
            if (s0 >= 0) block = baseOff + s0 * 64;
        }
        int last32 = (csz - 1) % 64 >= 31 ? csz - 32 : 0;
        return Math.Max(tail, Math.Max(block, last32));
    }

    /// <summary>把 <paramref name="prefix"/> 补到 totalLen 并解出后缀，使 xxh3_64 等于 targetHash。</summary>
    internal static byte[] SolveSuffix(ReadOnlySpan<byte> prefix, int totalLen, ulong targetHash, byte[] filler)
    {
        if (totalLen <= 240) throw new InvalidDataException("total_len must be > 240 bytes");
        if (prefix.Length + filler.Length != totalLen)
            throw new InvalidDataException("prefix 与 filler 长度之和不等于槽位大小");
        var buf = new byte[totalLen];
        prefix.CopyTo(buf);
        filler.CopyTo(buf.AsSpan(prefix.Length));

        int nbBlocks = (totalLen - 1) / 1024;
        int lastStart = nbBlocks * 1024;
        ulong[] acc = AccInit();
        string? mode = ChooseConstruction(prefix.Length, totalLen);
        switch (mode)
        {
            case "tail":
                SolveTail(acc, buf, totalLen, targetHash, nbBlocks, lastStart,
                    TailPlan(totalLen, lastStart, prefix.Length)!.Value);
                break;
            case "block":
                SolveBlock(acc, buf, totalLen, targetHash, nbBlocks, lastStart, prefix.Length);
                break;
            case "last32":
                SolveLast32(acc, buf, totalLen, targetHash, nbBlocks, lastStart);
                break;
            default:
                throw new InvalidDataException(
                    $"没有可用的闭式解位置：total_len={totalLen} prefix={prefix.Length}");
        }
        return buf;
    }

    /// <summary>与 System.IO.Hashing 的 XXH3-64 对齐，便于验证。</summary>
    internal static bool Verify(byte[] chunk, ulong expected) => XxHash3.HashToUInt64(chunk) == expected;
}
