using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using LOL_GameAssistant.Infrastructure.Skins.Wad;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 本地皮肤包生成器（C# 版，取代 build-skin-packs-fast.py）。
/// 批量管线委托 PackAudit；单槽位导出保留原有独立路径。
/// 打包仍交给 mod-tools：压缩参数与目录校验值由它计算。
/// </summary>
public static partial class SkinPackBuilder
{
    public sealed record Outcome(int Generated, int Skipped, int Failed);

    internal static bool IsSupportedChampionKey(string championKey) => championKey.Length is > 0 and <= 64 &&
        championKey.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    // Imported archives are immutable. Only write inside the operation's temporary preset.
    internal static Dictionary<ulong, byte[]> WriteSlotArchive(string gamePath, string championKey, int sourceSlot,
        int targetSlot, string package, string hashesPath, string archive, CancellationToken token, List<FxAudit>? audits = null)
    {
        if (!IsSupportedChampionKey(championKey) || sourceSlot is <= 0 or >= 1000 ||
            targetSlot is < 0 or >= 1000 || sourceSlot == targetSlot)
            throw new InvalidDataException("不支持该皮肤槽位组合");
        token.ThrowIfCancellationRequested();
        string name = championKey + ".wad.client";
        string original = Path.Combine(gamePath, "DATA", "FINAL", "Champions", name);
        string incoming = package;
        if (!package.EndsWith(".wad.client", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(package);
            var payloads = zip.Entries.Where(e => e.Length > 0 && !e.FullName.StartsWith("META/", StringComparison.OrdinalIgnoreCase)).ToArray();
            // A legacy container can be named after an old champion alias. Verify the
            // main definition hash below rather than trusting the ZIP member name.
            if (payloads.Length != 1 || !payloads[0].FullName.StartsWith("WAD/", StringComparison.OrdinalIgnoreCase)
                || !payloads[0].Name.EndsWith(".wad.client", StringComparison.OrdinalIgnoreCase)
                || payloads[0].FullName[4..] != payloads[0].Name
                || payloads[0].Length > 256L * 1024 * 1024)
                throw new InvalidDataException("非默认槽位仅支持单英雄 WAD 包，未降级为单定义");
            incoming = archive + ".input";
            using var input = payloads[0].Open();
            using var output = File.Open(incoming, FileMode.CreateNew, FileAccess.Write);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Length + read > payloads[0].Length) throw new InvalidDataException("皮肤包长度异常");
                output.Write(buffer, 0, read);
            }
            if (output.Length != payloads[0].Length) throw new InvalidDataException("皮肤包不完整");
        }

        var game = WadFile.Read(original).ByHash;
        Dictionary<ulong, WadFile.Entry> items;
        try { items = WadFile.Read(incoming).ByHash; }
        catch (ArgumentException error) { throw new InvalidDataException("资源包包含重复的 WAD 路径，无法唯一适配", error); }
        if (items.Count > 8192 || items.Values.Sum(e => (long)e.Size) > 512L * 1024 * 1024)
            throw new InvalidDataException("皮肤包解压量超限");
        var available = game.Keys.Concat(items.Keys).ToHashSet();
        audits ??= [];
        byte[]? LoadDependency(string path, bool target)
        {
            token.ThrowIfCancellationRequested();
            ulong key = Hash(path);
            if (target && items.TryGetValue(key, out var embedded))
                return PackAudit.Read(incoming, embedded, importedArchive: incoming != package);
            return game.TryGetValue(key, out var external) ? PackAudit.Read(original, external) : null;
        }
        var names = new Dictionary<ulong, string>();
        string hero = championKey.ToLowerInvariant();
        // Most packs contain only these four paths. No dictionary scan for the common case.
        foreach (string actor in new[] { hero, "jade_" + hero, hero + "ult", "jade_" + hero + "ult" })
        foreach (string part in new[] { "skins", "animations" })
        {
            string path = $"data/characters/{actor}/{part}/skin0.bin";
            if (items.ContainsKey(Hash(path))) names.Add(Hash(path), path);
        }
        if (names.Count < items.Count)
        {
            foreach (string line in File.ReadLines(hashesPath))
            {
                token.ThrowIfCancellationRequested();
                if (line.Length < 18 || !ulong.TryParse(line.AsSpan(0, 16), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var hash) || !items.ContainsKey(hash)) continue;
                string path = line[17..].Trim().ToLowerInvariant();
                if (Hash(path) != hash || path.Contains('\\') || path.Contains(':') || path.Split('/').Any(s => s is "" or "." or ".."))
                    throw new InvalidDataException("无效资源路径");
                names[hash] = path;
                if (names.Count == items.Count) break;
            }
        }
        // Some companions have numbered animation slots but no catalogued default slot.
        // Accept the synthetic default path only when its full 64-bit hash is in the package.
        foreach (var known in names.Values.ToArray())
        {
            if (known.Split('/') is not ["data", "characters", var companion, "skins", "skin0.bin"]) continue;
            string animation = $"data/characters/{companion}/animations/skin0.bin";
            ulong id = Hash(animation);
            if (items.ContainsKey(id)) names.TryAdd(id, animation);
        }
        if (!items.ContainsKey(Hash($"data/characters/{hero}/skins/skin0.bin")))
            throw new InvalidDataException("未识别全部包内路径或缺少英雄主定义，未生成部分覆盖");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var opaque = new Dictionary<ulong, byte[]>();
        var expected = new Dictionary<ulong, byte[]>();
        foreach (var (hash, entry) in items)
        {
            token.ThrowIfCancellationRequested();
            byte[] raw = PackAudit.Read(incoming, entry, importedArchive: incoming != package);
            if (!names.TryGetValue(hash, out string? path))
            {
                // Only carry forward identifiable non-PROP payloads at existing paths.
                if (!game.ContainsKey(hash) || !(raw.AsSpan().StartsWith("r3d2canm"u8) || raw.AsSpan().StartsWith("BKHD"u8)))
                    throw new InvalidDataException($"未解析的关联资源 {hash:x16}，未生成部分覆盖");
                opaque.Add(hash, raw);
                expected.Add(hash, System.Security.Cryptography.SHA256.HashData(raw));
                continue;
            }
            if (path.Split('/') is ["data", "characters", var actor, "skins" or "animations", "skin0.bin"])
            {
                bool skin = path.EndsWith("/skins/skin0.bin", StringComparison.Ordinal);
                string destination = path[..^5] + sourceSlot + ".bin";
                if (!game.TryGetValue(Hash(destination), out var source))
                {
                    // Some companions have no matching numbered slot. Keep the original package
                    // entry only when its original path actually exists. Never invent a slot.
                    if ((actor == hero && skin) || !game.ContainsKey(hash))
                        throw new InvalidDataException($"当前槽位缺少关联资源：{destination}");
                    PackAudit.Inspect(raw, available);
                    files.Add(path, raw);
                    expected.Add(hash, System.Security.Cryptography.SHA256.HashData(raw));
                    continue;
                }
                byte[] reference = PackAudit.Read(original, source);
                var keys = PackAudit.Inspect(raw, available);
                var originalKeys = PackAudit.Inspect(reference, available);
                if (!skin && (keys.Length != 1 || originalKeys.Length != 1))
                    throw new InvalidDataException("复杂动画定义暂不支持：" + path);
                uint from = skin ? SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(actor, 0)) : keys.Single();
                uint to = skin ? SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(actor, sourceSlot)) : originalKeys.Single();
                if (!keys.Contains(from) || !originalKeys.Contains(to))
                    throw new InvalidDataException("定义入口不匹配：" + path);
                uint oldFx = skin ? SkinPackKeys.FindLinkKey(raw) ?? 0 : 0;
                uint newFx = skin ? SkinPackKeys.FindLinkKey(reference) ?? 0 : 0;
                bool localFx = oldFx != 0 && keys.Contains(oldFx);
                if (localFx && (newFx == 0 || (newFx != oldFx && !originalKeys.Contains(newFx))))
                    throw new InvalidDataException("无法确定当前槽位的特效表：" + destination);
                raw = SkinPackKeys.SwapKeys(raw, from, to, localFx ? oldFx : from, localFx ? newFx : to, out _, out _);
                // Some imported packages moved the entry to skin0 but retained the
                // target's own name. Only normalize that field, never particle references.
                string part = skin ? "skins" : "animations";
                uint packagedName = SkinPackKeys.Fnv1a32($"characters/{actor}/{part}/skin{targetSlot}");
                NormalizeObjectName(raw, reference, to, packagedName);
                if (skin && localFx && originalKeys.Contains(newFx))
                {
                    int firstAudit = audits.Count;
                    try
                    {
                        raw = MergeSlotEffects(raw, reference, newFx, available,
                            (incomingMap, targetMap) => FindAliases(actor, reference, raw, incomingMap, targetMap,
                                LoadDependency, available, audits, token));
                    }
                    catch (InvalidDataException error)
                    {
                        // A non-standard resolver is not evidence of a match. Preserve the original package.
                        audits.RemoveRange(firstAudit, audits.Count - firstAudit);
                        audits.Add(new(actor, 0, [], [], error.Message));
                    }
                }
                else if (skin) audits.Add(new(actor, 0, [], [], "未发现可编辑的本地特效表"));
                var mapped = PackAudit.Inspect(raw, available);
                if (!mapped.Contains(to) || mapped.Distinct().Count() != mapped.Length ||
                    (localFx && (!mapped.Contains(newFx) || SkinPackKeys.FindLinkKey(raw) != newFx)))
                    throw new InvalidDataException("映射后资源引用不完整：" + destination);
                path = destination;
            }
            files.Add(path, raw);
            expected.Add(Hash(path), System.Security.Cryptography.SHA256.HashData(raw));
        }
        // Rewrite only explicit PROP links to files moved by this package. Native target
        // links (e.g. Animations/Skin25.bin) and all particle asset names stay intact.
        var moved = names.Values.Where(path => !files.ContainsKey(path))
            .ToDictionary(path => path, path => path[..^5] + sourceSlot + ".bin", StringComparer.OrdinalIgnoreCase);
        foreach (string path in files.Keys.Where(p => p.EndsWith(".bin", StringComparison.Ordinal)).ToArray())
        {
            token.ThrowIfCancellationRequested();
            var updated = RemapLinks(files[path], moved, available);
            if (ReferenceEquals(updated, files[path])) continue;
            files[path] = updated;
            expected[Hash(path)] = System.Security.Cryptography.SHA256.HashData(updated);
        }
        using var result = ZipFile.Open(archive, ZipArchiveMode.Create);
        // Keep long shared-definition names inside the WAD table. Extracting RAW paths
        // to NTFS fails when a single component exceeds 255 characters.
        using (var writer = new BinaryWriter(result.CreateEntry("WAD/" + name, CompressionLevel.Fastest).Open()))
        {
            var sorted = files.Select(x => KeyValuePair.Create(Hash(x.Key), x.Value)).Concat(opaque).OrderBy(x => x.Key).ToArray();
            writer.Write(new byte[] { (byte)'R', (byte)'W', 3, 4 });
            writer.Write(new byte[WadFile.TocCountOffset - 4]);
            writer.Write(sorted.Length);
            int offset = WadFile.TocStart + sorted.Length * WadFile.EntrySize;
            foreach (var (hash, payload) in sorted)
            {
                writer.Write(hash);
                writer.Write(offset);
                writer.Write(payload.Length);
                writer.Write(payload.Length);
                writer.Write(0);
                writer.Write(System.IO.Hashing.XxHash3.HashToUInt64(payload));
                offset = checked(offset + payload.Length);
            }
            foreach (var file in sorted)
            {
                token.ThrowIfCancellationRequested();
                writer.Write(file.Value);
            }
        }
        using (var stream = result.CreateEntry("META/info.json").Open())
            JsonSerializer.Serialize(stream, new { Name = $"{championKey} skin{sourceSlot}", Author = "local", Version = "2.0" });
        return expected;
    }

    private static ulong Hash(string path) => System.IO.Hashing.XxHash64.HashToUInt64(System.Text.Encoding.UTF8.GetBytes(path));

    internal static byte[] MergeSlotEffects(byte[] package, byte[] source, uint resolver, HashSet<ulong> available,
        Func<Dictionary<uint, uint>, Dictionary<uint, uint>, Dictionary<uint, uint>> plan)
    {
        const uint resolverType = 0xef3a0f33;
        static uint U(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
        static (int CountOffset, Dictionary<uint, (uint Type, byte[] Body)> Records) Parse(byte[] bytes, HashSet<ulong> pool)
        {
            var keys = PackAudit.Inspect(bytes, pool);
            int pos = 12;
            for (int i = 0; i < U(bytes, 8); i++)
                pos += 2 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos));
            int cursor = pos + 4 + keys.Length * 4;
            var rows = new Dictionary<uint, (uint, byte[])>();
            for (int i = 0; i < keys.Length; i++)
            {
                int end = checked(cursor + 4 + (int)U(bytes, cursor));
                if (!rows.TryAdd(keys[i], (U(bytes, pos + 4 + i * 4), bytes[cursor..end])))
                    throw new InvalidDataException("特效定义存在重复对象");
                cursor = end;
            }
            return (pos, rows);
        }
        Dictionary<uint, uint> Bindings(Dictionary<uint, (uint Type, byte[] Body)> records)
        {
            if (!records.TryGetValue(resolver, out var row) || row.Type != resolverType)
                throw new InvalidDataException("未找到当前槽位的特效表");
            var b = row.Body;
            if (b.Length < 25 || !b.AsSpan(8, 9).SequenceEqual(new byte[] { 1, 0, 0x21, 0x87, 0xf5, 0xd2, 0x86, 0x11, 0x84 }) ||
                U(b, 17) != b.Length - 21 || (b.Length - 25) % 8 != 0 || U(b, 21) != (b.Length - 25) / 8)
                throw new InvalidDataException("不支持的特效表结构");
            var map = new Dictionary<uint, uint>();
            for (int i = 25; i < b.Length; i += 8)
                if (!map.TryAdd(U(b, i), U(b, i + 4))) throw new InvalidDataException("重复特效绑定");
            return map;
        }
        var (countOffset, rows) = Parse(package, available);
        var native = Parse(source, available).Records;
        var bindings = Bindings(rows);
        var incoming = Bindings(native);
        var aliases = plan(incoming, bindings);
        var extra = new Dictionary<uint, uint>();
        foreach (var (key, destination) in aliases)
        {
            if (!incoming.ContainsKey(key) || !bindings.TryGetValue(destination, out uint id) || id == 0)
                throw new InvalidDataException("目标特效映射与当前资源版本不匹配");
            if (bindings.TryGetValue(key, out uint existing))
            {
                if (existing != id) throw new InvalidDataException("目标皮肤已有其他绑定，未强制替换");
                continue;
            }
            extra.Add(key, id);
        }
        if (extra.Count == 0) return package;
        foreach (var (key, id) in extra) bindings.Add(key, id);
        var body = rows[resolver].Body;
        int start = body.Length;
        Array.Resize(ref body, checked(start + 8 * extra.Count));
        BinaryPrimitives.WriteInt32LittleEndian(body, body.Length - 4);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17), body.Length - 21);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21), bindings.Count);
        foreach (var (key, id) in extra)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(start), key);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(start + 4), id);
            start += 8;
        }
        rows[resolver] = (resolverType, body);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(package, 0, countOffset);
        writer.Write(rows.Count);
        foreach (var row in rows.Values) writer.Write(row.Type);
        foreach (var row in rows.Values) writer.Write(row.Body);
        byte[] result = output.ToArray();
        var verified = Bindings(Parse(result, available).Records);
        if (bindings.Count != verified.Count || bindings.Any(pair => !verified.TryGetValue(pair.Key, out var id) || id != pair.Value))
            throw new InvalidDataException("合并后的特效表回读失败");
        return result;
    }

    // Both PROP envelopes have passed PackAudit.Inspect before this method is called.
    internal static void NormalizeObjectName(byte[] mapped, byte[] reference, uint slotKey, uint packagedName)
    {
        static int NameOffset(byte[] data, uint key)
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            reader.BaseStream.Position = 8;
            int links = reader.ReadInt32();
            for (int i = 0; i < links; i++) reader.BaseStream.Seek(reader.ReadUInt16(), SeekOrigin.Current);
            int count = reader.ReadInt32();
            reader.BaseStream.Seek(4L * count, SeekOrigin.Current);
            for (int i = 0; i < count; i++)
            {
                int length = reader.ReadInt32();
                int end = checked((int)reader.BaseStream.Position + length);
                if (reader.ReadUInt32() == key)
                {
                    if (length < 15 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(end - 9)) != 0x1d369c29 ||
                        data[end - 5] != 0x11) return -1;
                    return end - 4;
                }
                reader.BaseStream.Position = end;
            }
            return -1;
        }
        int offset = NameOffset(mapped, slotKey);
        if (offset < 0 || BinaryPrimitives.ReadUInt32LittleEndian(mapped.AsSpan(offset)) != packagedName) return;
        int source = NameOffset(reference, slotKey);
        if (source < 0 || BinaryPrimitives.ReadUInt32LittleEndian(reference.AsSpan(source)) != slotKey)
            throw new InvalidDataException("原槽位没有可确认的对象自身标识，未改写");
        BinaryPrimitives.WriteUInt32LittleEndian(mapped.AsSpan(offset), slotKey);
    }

    internal static byte[] RemapLinks(byte[] raw, Dictionary<string, string> moved, HashSet<ulong> available)
    {
        var keys = PackAudit.Inspect(raw, available);
        using var reader = new BinaryReader(new MemoryStream(raw));
        reader.BaseStream.Position = 8;
        int count = reader.ReadInt32();
        if (count == 0) return raw;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(raw, 0, 12);
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            byte[] text = reader.ReadBytes(reader.ReadUInt16());
            if (moved.TryGetValue(System.Text.Encoding.UTF8.GetString(text), out var replacement))
            {
                text = System.Text.Encoding.UTF8.GetBytes(replacement);
                changed = true;
            }
            writer.Write(checked((ushort)text.Length));
            writer.Write(text);
        }
        if (!changed) return raw;
        writer.Write(raw.AsSpan((int)reader.BaseStream.Position));
        var result = output.ToArray();
        if (!keys.SequenceEqual(PackAudit.Inspect(result, available)))
            throw new InvalidDataException("资源链接复核失败");
        return result;
    }

    internal static void VerifySlot(string wad, Dictionary<ulong, byte[]> expected, CancellationToken token)
    {
        var table = WadFile.Read(wad);
        foreach (var (key, digest) in expected)
        {
            token.ThrowIfCancellationRequested();
            if (!table.ByHash.TryGetValue(key, out var entry) ||
                !System.Security.Cryptography.SHA256.HashData(PackAudit.Read(wad, entry)).AsSpan().SequenceEqual(digest))
                throw new InvalidDataException($"覆盖层与适配包不一致：{key:x16}");
        }
    }

    public static async Task<Outcome> BuildAsync(string gamePath, Action<string>? report = null,
        Action<int, int>? progress = null, int parallelism = 3, CancellationToken token = default,
        Action<SkinPackGenerationProgress>? details = null, string? onlyChampion = null, bool force = false)
    {
        bool reused = false;
        string run = await Task.Run(() => PackAudit.Run(gamePath, report ?? (_ => { }), progress, token, force,
            details: value => { reused = value.Stage == "cached"; details?.Invoke(value); }, publish: true, rebuildChampion: onlyChampion, parallelism: parallelism), token).ConfigureAwait(false);
        var rows = JsonSerializer.Deserialize<PackAudit.Result[]>(File.ReadAllText(Path.Combine(run, "report.json")))!;
        if (reused) return new(0, rows.Length, 0);
        return new(rows.Count(x => x.State == "offline" && x.Reason != "cached"),
            rows.Count(x => x.State is "native" or "isolated" or "alias" or "variant" || x.Reason == "cached"), rows.Count(x => x.State == "failed"));
    }
}
