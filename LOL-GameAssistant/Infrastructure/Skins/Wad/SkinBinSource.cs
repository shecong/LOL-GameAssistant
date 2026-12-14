using System.Buffers.Binary;
using System.IO.Hashing;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>一次换肤写盘涉及的一个 WAD 槽位。</summary>
public sealed record SkinChannelWrite(
    string WadPath,
    string EntryPath,
    int EntryIndex,
    long EntryOffset,
    int CompressedSize,
    int UncompressedSize,
    ulong Checksum,
    byte[] Stored);

/// <summary>
/// 换肤写盘方案。小外壳直接塞进英雄自己的 skin0 槽位；
/// 外壳太大时按 Rose 的做法放进 Global.wad.client 的空闲槽位，英雄槽位只写一个链接 stub。
/// </summary>
public sealed record SkinChannelBuild(
    string ChampionKey,
    string ChampionDirectory,
    int SkinNumber,
    string EntryPath,
    IReadOnlyList<SkinChannelWrite> Writes,
    bool BorrowedGlobal)
{
    public SkinChannelWrite ChampionWrite => Writes[^1];
}

/// <summary>
/// 落盘换肤内容构造（移植 Rose 的 injection/wadalign）：
///   - 外壳 BIN：官方 SkinN.bin 的路径哈希改成 Skin0、加依赖官方 SkinN.bin、只留 root/Resources；
///   - 外壳压缩后放不进英雄 skin0 槽位时，借用 Global.wad.client 里 Rose 选定的一批空闲槽位，
///     英雄 skin0 槽位写一个 PROP stub（依赖 = 借用的 Global 路径）；
///   - 所有槽位都保持原 csz/usz/XXH3-64，原地覆盖，TOC/头部签名不动。
/// </summary>
public static class SkinBinSource
{
    // Rose build.py 的 GLOBAL_BORROW_SLOTS：Global.wad.client 里正常对局不会读的 TFT/Loot 槽位。
    private static readonly string[] GlobalBorrowSlots =
    {
        "ASSETS/UX/TFT/Mograph/Playbooks/Champions/Legend_FullScreen_AurelionSol_2048.tex",
        "ASSETS/UX/TFT/Mograph/Playbooks/Champions/Legend_FullScreen_TwistedFate_2048.tex",
        "ASSETS/UX/TFT/Mograph/Playbooks/Champions/Legend_FullScreen_TahmKench_2048.tex",
        "ASSETS/UX/TFT/Mograph/Playbooks/Champions/Legend_FullScreen_LeeSin_2048.tex",
        "ASSETS/UX/TFT/Mograph/Playbooks/Champions/Legend_FullScreen_Caitlyn_2048.tex",
        "ASSETS/Maps/Particles/TFT/Booms/UnboundLeblanc_Coven/PetStyleTwoLeblanc_Coven_Boom_AlterEgo.skn",
        "ASSETS/Maps/Particles/TFT/Booms/Chibi_Leesin_DragonFist/PetChibiLeeSin_DragonFist_Boom_ANM2.skn",
        "ASSETS/Maps/Particles/TFT/Zooms/Portal2_Worlds2025/TFT_Portal2_Worlds2025_Yunara_Ani_ZoomArrive.skn",
        "ASSETS/Loot/Companions/Ghosty/Loot_Ghosty_Sentinel_Sentinel1_Tier1.tex",
        "ASSETS/Loot/Companions/Buglet/Loot_Buglet_Sentinel_Sentinel1_Tier1.tex",
        "ASSETS/Loot/Companions/Gargoyle/Loot_Gargoyle_Sentinel_Sentinel1_Tier1.tex",
        "ASSETS/Loot/Companions/SGPig/Loot_SGPig_Lovestruck_Tier3.tex",
        "ASSETS/Loot/Companions/SGPig/Loot_SGPig_Firecracker_Tier3.tex",
        "ASSETS/Loot/Companions/SGPig/Loot_SGPig_Fuwa_Tier3.tex",
    };

    public static string? ResolveChampionWad(string gameDirectory, string championKey)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || string.IsNullOrWhiteSpace(championKey)) return null;
        string wad = Path.Combine(gameDirectory, "DATA", "FINAL", "Champions", championKey + ".wad.client");
        return File.Exists(wad) ? wad : null;
    }

    public static bool TryBuild(string gameDirectory, string championKey, int championId, int skinId, int chromaId,
        int slot, out SkinChannelBuild? build, out string error)
    {
        build = null;
        error = "";
        string? wadPath = ResolveChampionWad(gameDirectory, championKey);
        if (wadPath is null)
        {
            error = $"找不到英雄插件包：{championKey}.wad.client";
            return false;
        }
        string directory = championKey.ToLowerInvariant();
        if (slot <= 0)
        {
            error = "基础皮肤不需要补丁";
            return false;
        }
        string skin0Path = $"data/characters/{directory}/skins/skin0.bin";
        string sourcePath = $"data/characters/{directory}/skins/skin{slot}.bin";
        try
        {
            using var wad = GameWad.OpenRead(wadPath);
            if (!wad.TryFind(skin0Path, out var target))
            {
                error = $"缺少基础皮肤定义：{skin0Path}";
                return false;
            }
            if (!wad.TryFind(sourcePath, out var source))
            {
                error = $"客户端里没有 skin{slot}.bin（点击 id={skinId}，chromaId={chromaId}）；"
                    + "如果是炫彩/形态，当前引擎只能换父皮肤本体";
                return false;
            }
            if (target.Type != 3)
            {
                error = $"基础皮肤槽位是压缩类型 {target.Type}（不是 zstd），暂不支持原地写入";
                return false;
            }
            if (!source.IsSupported)
            {
                error = $"来源皮肤定义使用了暂不支持的压缩类型（{source.Type}）";
                return false;
            }
            byte[] sourceBin = wad.ReadDecompressed(source);

            // 1) 小外壳：直接塞进英雄自己的 skin0 槽位。
            byte[]? directPayload = null;
            try { directPayload = PropBin.BuildSkinPayload(sourceBin, championKey, slot, 0, target.UncompressedSize); }
            catch (InvalidDataException) { }
            if (directPayload is not null && TryAlign(directPayload, target, out byte[] stored, out _))
            {
                build = new SkinChannelBuild(championKey, directory, slot, skin0Path,
                    [new SkinChannelWrite(wadPath, skin0Path, target.Index, target.Offset,
                        target.CompressedSize, target.UncompressedSize, target.Checksum, stored)], false);
                return true;
            }

            // 2) 大外壳：Rose 的做法，外壳进 Global 空闲槽位，英雄槽位放 stub。
            return TryBuildBorrowed(gameDirectory, championKey, directory, slot, sourceBin, wadPath, skin0Path,
                target, out build, out error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = "读取皮肤定义失败：" + exception.Message;
            return false;
        }
    }

    private static bool TryBuildBorrowed(string gameDirectory, string championKey, string directory, int slot,
        byte[] sourceBin, string championWadPath, string skin0Path, GameWad.GameWadEntry target,
        out SkinChannelBuild? build, out string error)
    {
        build = null;
        error = "";
        string globalPath = Path.Combine(gameDirectory, "DATA", "FINAL", "Global.wad.client");
        if (!File.Exists(globalPath))
        {
            error = "换肤外壳放不进英雄槽位，且找不到 Global.wad.client";
            return false;
        }
        byte[] shell;
        try { shell = PropBin.BuildSkinShell(sourceBin, championKey, slot, 0); }
        catch (InvalidDataException exception)
        {
            error = "构造皮肤定义失败：" + exception.Message;
            return false;
        }
        try
        {
            using var global = GameWad.OpenRead(globalPath);
            var pool = BuildBorrowPool(global);
            if (pool.Count == 0)
            {
                error = "Global.wad.client 里没有可借用的空闲槽位";
                return false;
            }
            PropBin shellBin = PropBin.Parse(shell);
            int maxParts = Math.Max(1, Math.Min(4, shellBin.Objects.Count));
            for (int parts = 1; parts <= maxParts; parts++)
            {
                List<byte[]> split;
                try { split = shellBin.Split(parts); }
                catch (InvalidDataException) { continue; }
                var allocation = TryAllocate(pool, split, out string allocationError);
                if (allocation is null)
                {
                    if (string.IsNullOrEmpty(error)) error = allocationError;
                    continue;
                }
                var writes = new List<SkinChannelWrite>();
                var links = new List<string>();
                bool carried = true;
                for (int i = 0; i < split.Count; i++)
                {
                    var (path, entry) = allocation[i];
                    byte[] padded = PropBin.PadExact(split[i], entry.UncompressedSize, 100 + i * 100);
                    if (!TryAlign(padded, entry, out byte[] stored, out string alignError))
                    {
                        error = alignError;
                        carried = false;
                        break;
                    }
                    writes.Add(new SkinChannelWrite(globalPath, path, entry.Index, entry.Offset,
                        entry.CompressedSize, entry.UncompressedSize, entry.Checksum, stored));
                    links.Add(path);
                }
                if (!carried) continue;
                byte[] stub;
                try { stub = PropBin.BuildStub(links, target.UncompressedSize, 900); }
                catch (InvalidDataException exception)
                {
                    error = "构造 stub 失败：" + exception.Message;
                    return false;
                }
                if (!TryAlign(stub, target, out byte[] stubStored, out string stubError))
                {
                    error = stubError;
                    continue;
                }
                writes.Add(new SkinChannelWrite(championWadPath, skin0Path, target.Index, target.Offset,
                    target.CompressedSize, target.UncompressedSize, target.Checksum, stubStored));
                build = new SkinChannelBuild(championKey, directory, slot, skin0Path, writes, true);
                return true;
            }
            if (string.IsNullOrEmpty(error))
                error = $"皮肤定义外壳 {shell.Length} 字节，Global 空闲槽位里也放不下";
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = "读取 Global.wad.client 失败：" + exception.Message;
            return false;
        }
    }

    private static List<(string Path, GameWad.GameWadEntry Entry)> BuildBorrowPool(GameWad global)
    {
        // 同一个 off 被多个条目复用的槽位不能写（改了会同时影响其它条目）。
        var seen = new HashSet<uint>();
        var shared = new HashSet<uint>();
        foreach (var entry in global.Entries)
            if (!seen.Add(entry.Offset)) shared.Add(entry.Offset);
        var pool = new List<(string, GameWad.GameWadEntry)>();
        foreach (string candidate in GlobalBorrowSlots)
        {
            if (!global.TryFind(candidate, out var entry)) continue;
            if (entry.Type != 3) continue;
            if (((entry.Flags >> 8) & 0xFF) != 0) continue; // dup 标志
            if (shared.Contains(entry.Offset)) continue;
            pool.Add((candidate, entry));
        }
        return pool;
    }

    private static List<(string Path, GameWad.GameWadEntry Entry)>? TryAllocate(
        List<(string Path, GameWad.GameWadEntry Entry)> pool, List<byte[]> parts, out string error)
    {
        error = "";
        var used = new HashSet<int>();
        var result = new List<(string, GameWad.GameWadEntry)>(parts.Count);
        foreach (byte[] part in parts)
        {
            int minUsz = part.Length + 21; // 至少留一个 dummy 对象的填充空间
            int minCsz;
            using (var compressor = new ZstdSharp.Compressor(3))
                minCsz = compressor.Wrap(part).Length + 64;
            var pick = pool
                .Where(item => !used.Contains(item.Entry.Index)
                    && item.Entry.UncompressedSize >= minUsz
                    && Xxh3Align.PrefixBudget(item.Entry.CompressedSize) >= minCsz)
                .OrderBy(item => item.Entry.UncompressedSize)
                .ThenBy(item => item.Entry.CompressedSize)
                .FirstOrDefault();
            if (pick.Path is null)
            {
                error = $"Global 没有能放下第 {result.Count + 1} 份（{part.Length} 字节）的空闲槽位";
                return null;
            }
            used.Add(pick.Entry.Index);
            result.Add(pick);
        }
        return result;
    }

    /// <summary>把 payload 压成与槽位 csz/usz/xxh3 完全一致的字节；放不进就失败。</summary>
    private static bool TryAlign(byte[] payload, GameWad.GameWadEntry target, out byte[] stored, out string error)
    {
        stored = [];
        error = "";
        int budget = Xxh3Align.PrefixBudget(target.CompressedSize);
        if (budget <= 0)
        {
            error = $"槽位 csz={target.CompressedSize} 没有可用的对齐窗口";
            return false;
        }
        for (int level = 3; level <= 22; level++)
        {
            byte[] frame;
            using (var compressor = new ZstdSharp.Compressor(level))
                frame = compressor.Wrap(payload).ToArray();
            if (frame.Length + 8 > budget) continue;
            var prefix = new byte[frame.Length + 8];
            frame.CopyTo(prefix, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(frame.Length), 0x184D2A50);
            BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(frame.Length + 4),
                (uint)(target.CompressedSize - frame.Length - 8));
            var filler = new byte[target.CompressedSize - prefix.Length];
            byte[] candidate;
            try { candidate = Xxh3Align.SolveSuffix(prefix, target.CompressedSize, target.Checksum, filler); }
            catch (InvalidDataException exception)
            {
                error = "对齐失败：" + exception.Message;
                return false;
            }
            if (!Xxh3Align.Verify(candidate, target.Checksum)) continue;
            if (candidate.Length != target.CompressedSize) continue;
            byte[] back;
            try
            {
                using var decoder = new ZstdSharp.Decompressor();
                back = decoder.Unwrap(candidate, target.UncompressedSize).ToArray();
            }
            catch (Exception exception) when (exception is ZstdSharp.ZstdException or ArgumentException)
            {
                continue;
            }
            if (back.Length != payload.Length || !back.AsSpan().SequenceEqual(payload)) continue;
            stored = candidate;
            return true;
        }
        error = $"外壳 BIN 压缩后放不进槽位（csz={target.CompressedSize}，usz={target.UncompressedSize}，budget={budget}）";
        return false;
    }
}
