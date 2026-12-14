using System.Buffers.Binary;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>
/// League PROP v3 属性的最小读写（Rose <c>injection/wadalign/propbin.py</c> 的移植）。
/// 只保留皮肤替换需要的操作：对象路径哈希重映射、加依赖、剥到根对象、填 dummy 对象。
/// 对象 blob 除这些编辑外保持原样。
/// </summary>
internal sealed class PropBin
{
    public const int PropVersion = 3;
    private const int StringType = 16;
    public const uint NameHash = 0x2D78C328;
    public const uint DescriptionHash = 0x939E7B29;
    private const uint DummyClassHash = 0x45CD899F;
    private const uint DummyFieldHash = 0xECF1C6BC;
    private const uint DummyPathBase = 0x7F9A0001;
    public const int DummyStringMax = 65_500;
    public const int StringMax = 65_535;
    private const uint SkinCoreRootClass = 0x9B67E9F6;
    private const uint SkinCoreResolverClass = 0xEF3A0F33;

    private static readonly Dictionary<int, int> SimpleSizes = new()
    {
        [0] = 0, [1] = 1, [2] = 1, [3] = 1, [4] = 2, [5] = 2, [6] = 4, [7] = 4,
        [8] = 8, [9] = 8, [10] = 4, [11] = 8, [12] = 12, [13] = 16, [14] = 64,
        [15] = 4, [17] = 4, [18] = 8,
    };

    public int Version { get; }
    public List<byte[]> Dependencies { get; }
    public List<uint> Classes { get; }
    public List<byte[]> Objects { get; }

    private PropBin(int version, List<byte[]> dependencies, List<uint> classes, List<byte[]> objects)
    {
        Version = version;
        Dependencies = dependencies;
        Classes = classes;
        Objects = objects;
    }

    internal static PropBin Parse(byte[] data)
    {
        if (data.Length < 12 || data[0] != 'P' || data[1] != 'R' || data[2] != 'O' || data[3] != 'P')
            throw new InvalidDataException("不是 PROP 文件");
        int version = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (version != PropVersion) throw new InvalidDataException($"不支持的 PROP 版本 {version}");
        int depCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        int pos = 12;
        var dependencies = new List<byte[]>();
        for (int i = 0; i < depCount; i++)
        {
            if (pos + 2 > data.Length) throw new InvalidDataException("依赖长度被截断");
            int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos));
            pos += 2;
            if (pos + length > data.Length) throw new InvalidDataException("依赖字符串被截断");
            dependencies.Add(data.AsSpan(pos, length).ToArray());
            pos += length;
        }
        if (pos + 4 > data.Length) throw new InvalidDataException("对象数量被截断");
        int objectCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
        pos += 4;
        if (objectCount is < 0 or > 100_000) throw new InvalidDataException($"对象数量异常 {objectCount}");
        if (pos + 4 * objectCount > data.Length) throw new InvalidDataException("类哈希表被截断");
        var classes = new List<uint>(objectCount);
        for (int i = 0; i < objectCount; i++)
        {
            classes.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos)));
            pos += 4;
        }
        var objects = new List<byte[]>(objectCount);
        for (int i = 0; i < objectCount; i++)
        {
            if (pos + 4 > data.Length) throw new InvalidDataException($"对象 {i} 的大小被截断");
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
            pos += 4;
            if (size < 6 || pos + size > data.Length) throw new InvalidDataException($"对象 {i} 的大小 {size} 越界");
            objects.Add(data.AsSpan(pos, size).ToArray());
            pos += size;
        }
        if (pos != data.Length) throw new InvalidDataException($"最后一个对象后面还有 {data.Length - pos} 字节");
        return new PropBin(version, dependencies, classes, objects);
    }

    internal byte[] ToBytes()
    {
        if (Classes.Count != Objects.Count) throw new InvalidDataException("类/对象数量不匹配");
        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes("PROP"));
        WriteInt(stream, Version);
        WriteInt(stream, Dependencies.Count);
        foreach (byte[] dep in Dependencies)
        {
            stream.WriteByte((byte)(dep.Length & 0xFF));
            stream.WriteByte((byte)((dep.Length >> 8) & 0xFF));
            stream.Write(dep);
        }
        WriteInt(stream, Classes.Count);
        foreach (uint value in Classes) WriteUInt(stream, value);
        foreach (byte[] blob in Objects)
        {
            WriteInt(stream, blob.Length);
            stream.Write(blob);
        }
        return stream.ToArray();
    }

    private static void WriteInt(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteUInt(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    internal uint ObjectPath(int index) => BinaryPrimitives.ReadUInt32LittleEndian(Objects[index]);

    internal int FindObject(uint pathHash)
    {
        for (int i = 0; i < Objects.Count; i++)
            if (ObjectPath(i) == pathHash) return i;
        throw new InvalidDataException($"找不到路径哈希 {pathHash:x8} 的对象");
    }

    private static int ValueEnd(byte[] blob, int offset, int type)
    {
        if (SimpleSizes.TryGetValue(type, out int size)) return offset + size;
        switch (type)
        {
            case 16:
                if (offset + 2 > blob.Length) throw new InvalidDataException("字符串长度被截断");
                return offset + 2 + BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(offset));
            case 128:
            case 129:
                if (offset + 9 > blob.Length) throw new InvalidDataException("列表头被截断");
                return offset + 9 + BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(offset + 1));
            case 130:
            case 131:
                if (offset + 8 > blob.Length) throw new InvalidDataException("内嵌头被截断");
                return offset + 8 + BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(offset + 4));
            case 132:
                return offset + 4;
            case 133:
                if (offset + 2 > blob.Length) throw new InvalidDataException("option 头被截断");
                return blob[offset + 1] != 0 ? ValueEnd(blob, offset + 2, blob[offset]) : offset + 2;
            case 134:
                if (offset + 10 > blob.Length) throw new InvalidDataException("map 头被截断");
                return offset + 10 + BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(offset + 2));
            case 135:
                return offset + 1;
            default:
                throw new InvalidDataException($"不支持的属性类型 {type}（偏移 {offset}）");
        }
    }

    private (int Type, int ValueOffset, int End) FindProperty(int objIndex, uint nameHash)
    {
        byte[] blob = Objects[objIndex];
        int propCount = BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(4));
        int pos = 6;
        for (int i = 0; i < propCount; i++)
        {
            if (pos + 5 > blob.Length) throw new InvalidDataException($"对象 {objIndex} 的属性头被截断");
            uint name = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(pos));
            int type = blob[pos + 4];
            int valueOffset = pos + 5;
            int end = ValueEnd(blob, valueOffset, type);
            if (end > blob.Length) throw new InvalidDataException($"对象 {objIndex} 的属性越界");
            if (name == nameHash) return (type, valueOffset, end);
            pos = end;
        }
        throw new InvalidDataException($"对象 {objIndex} 没有属性 {nameHash:x8}");
    }

    internal byte[] GetString(int objIndex, uint nameHash)
    {
        var (type, valueOffset, _) = FindProperty(objIndex, nameHash);
        if (type != StringType) throw new InvalidDataException($"属性 {nameHash:x8} 不是字符串类型");
        byte[] blob = Objects[objIndex];
        int length = BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(valueOffset));
        return blob.AsSpan(valueOffset + 2, length).ToArray();
    }

    internal void SetString(int objIndex, uint nameHash, byte[] value)
    {
        if (value.Length > StringMax) throw new InvalidDataException($"字符串 {value.Length} 字节超过 u16 上限");
        var (type, valueOffset, end) = FindProperty(objIndex, nameHash);
        if (type != StringType) throw new InvalidDataException($"属性 {nameHash:x8} 不是字符串类型");
        byte[] blob = Objects[objIndex];
        using var stream = new MemoryStream();
        stream.Write(blob, 0, valueOffset);
        stream.WriteByte((byte)(value.Length & 0xFF));
        stream.WriteByte((byte)((value.Length >> 8) & 0xFF));
        stream.Write(value);
        stream.Write(blob, end, blob.Length - end);
        Objects[objIndex] = stream.ToArray();
    }

    internal int ReplacePathHash(uint oldHash, uint newHash)
    {
        var oldBytes = new byte[4];
        var newBytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(oldBytes, oldHash);
        BinaryPrimitives.WriteUInt32LittleEndian(newBytes, newHash);
        int changed = 0;
        for (int index = 0; index < Objects.Count; index++)
        {
            byte[] blob = Objects[index];
            byte[]? replaced = ReplaceBytes(blob, oldBytes, newBytes);
            if (replaced == null || replaced.AsSpan().SequenceEqual(blob)) continue;
            Objects[index] = replaced;
            changed++;
        }
        return changed;
    }

    private static byte[]? ReplaceBytes(byte[] data, byte[] oldValue, byte[] newValue)
    {
        // 与 Python bytes.replace 一致：从左往右、不重叠替换全部匹配。
        int first = IndexOf(data, oldValue, 0);
        if (first < 0) return null;
        using var stream = new MemoryStream(data.Length);
        int position = 0;
        while (true)
        {
            int found = IndexOf(data, oldValue, position);
            if (found < 0) break;
            stream.Write(data, position, found - position);
            stream.Write(newValue);
            position = found + oldValue.Length;
        }
        stream.Write(data, position, data.Length - position);
        return stream.ToArray();
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start)
    {
        for (int i = start; i <= haystack.Length - needle.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    internal bool AddDependency(string path)
    {
        byte[] dep = Encoding.UTF8.GetBytes(path);
        if (dep.Length > StringMax) throw new InvalidDataException("依赖路径超过 u16 上限");
        foreach (byte[] existing in Dependencies)
            if (existing.AsSpan().SequenceEqual(dep)) return false;
        Dependencies.Add(dep);
        return true;
    }

    internal bool StripToSkinCore(string dependency, uint rootHash, uint resolverHash)
    {
        var keep = new List<int>();
        for (int i = 0; i < Classes.Count; i++)
        {
            uint path = ObjectPath(i);
            if (Classes[i] is SkinCoreRootClass or SkinCoreResolverClass || path == rootHash || path == resolverHash)
                keep.Add(i);
        }
        if (keep.Count == 0) return false;
        var objects = new List<byte[]>(keep.Count);
        var classes = new List<uint>(keep.Count);
        foreach (int index in keep)
        {
            objects.Add(Objects[index]);
            classes.Add(Classes[index]);
        }
        Objects.Clear();
        Objects.AddRange(objects);
        Classes.Clear();
        Classes.AddRange(classes);
        Dependencies.Clear();
        Dependencies.Add(Encoding.UTF8.GetBytes(dependency));
        return true;
    }

    internal void AppendDummy(int stringLength, int pathIndex)
    {
        uint pathHash = DummyPathBase + (uint)pathIndex;
        foreach (byte[] blob in Objects)
            if (BinaryPrimitives.ReadUInt32LittleEndian(blob) == pathHash)
                throw new InvalidDataException($"dummy 路径哈希 {pathHash:x8} 已存在");
        using var stream = new MemoryStream(13 + stringLength);
        WriteUInt(stream, pathHash);
        stream.WriteByte(1); stream.WriteByte(0);
        WriteUInt(stream, DummyFieldHash);
        stream.WriteByte(StringType);
        stream.WriteByte((byte)(stringLength & 0xFF));
        stream.WriteByte((byte)((stringLength >> 8) & 0xFF));
        var filler = new byte[stringLength];
        Array.Fill(filler, (byte)'a');
        stream.Write(filler);
        Objects.Add(stream.ToArray());
        Classes.Add(DummyClassHash);
    }

    internal void AppendDummyCount(int count, int stringLength)
    {
        for (int i = 0; i < count; i++) AppendDummy(stringLength, i);
    }

    internal static uint Fnv1a32(string text)
    {
        uint hash = 0x811C9DC5;
        foreach (byte b in Encoding.UTF8.GetBytes(text.ToLowerInvariant()))
        {
            hash ^= b;
            hash *= 0x01000193;
        }
        return hash;
    }

    internal static (uint Root, uint Resources) SkinRootHashes(string champion, int skin)
    {
        string root = $"Characters/{champion}/Skins/Skin{skin}";
        return (Fnv1a32(root), Fnv1a32(root + "/Resources"));
    }

    internal static string SkinDependency(string champion, int skin) =>
        $"DATA/Characters/{champion}/Skins/Skin{skin}.bin";

    /// <summary>Rose 包里那种"翻译层"外形：路径哈希改成目标皮肤，加官方 SkinN.bin 依赖，只留 root/resolver。</summary>
    internal static byte[] BuildSkinShell(byte[] sourceBin, string champion, int fromSkin, int toSkin)
    {
        PropBin pb = Parse(sourceBin);
        var (oldRoot, oldRes) = SkinRootHashes(champion, fromSkin);
        var (newRoot, newRes) = SkinRootHashes(champion, toSkin);
        pb.ReplacePathHash(oldRoot, newRoot);
        pb.ReplacePathHash(oldRes, newRes);
        string dependency = SkinDependency(champion, fromSkin);
        pb.AddDependency(dependency);
        if (!pb.StripToSkinCore(dependency, newRoot, newRes))
            throw new InvalidDataException("皮肤 BIN 里没有可保留的 root/resolver 对象");
        return pb.ToBytes();
    }

    /// <summary>Rose <c>pad_prop_exact</c>：用带长字符串的 dummy 对象把 PROP 精确填到 targetSize。</summary>
    internal static byte[] PadExact(byte[] raw, int targetSize, int dummyIndex = 100)
    {
        if (raw.Length == targetSize) return raw;
        if (raw.Length > targetSize)
            throw new InvalidDataException($"PROP ({raw.Length} B) 超过槽位 usz ({targetSize} B)");
        PropBin pb = Parse(raw);
        int need = targetSize - pb.ToBytes().Length;
        const int overhead = 21; // 4+4+4+2+5+2：对象头、类哈希、字段头
        if (need < overhead)
            throw new InvalidDataException($"PROP 还差 {need} B 需要填充，最小 dummy 也要 {overhead} B");
        const int maxString = DummyStringMax;
        int maxPer = overhead + maxString;
        int count = (need + maxPer - 1) / maxPer;
        int remaining = need - overhead * count;
        for (int i = 0; i < count; i++)
        {
            int length = Math.Min(maxString, remaining);
            remaining -= length;
            pb.AppendDummy(length, dummyIndex + i);
        }
        byte[] output = pb.ToBytes();
        if (output.Length != targetSize)
            throw new InvalidDataException($"填充后 {output.Length} B，目标 {targetSize} B");
        return output;
    }

    /// <summary>Rose <c>split_prop</c>：把对象按大小基本均衡地拆成 parts 个 PROP，第一份保留依赖。</summary>
    internal List<byte[]> Split(int parts)
    {
        if (parts == 1) return [ToBytes()];
        if (Objects.Count < parts)
            throw new InvalidDataException($"{Objects.Count} 个对象拆不出 {parts} 份");
        var sizes = new List<int>(Objects.Count);
        foreach (byte[] blob in Objects) sizes.Add(blob.Length + 8);
        long total = sizes.Sum();
        var cuts = new List<int> { 0 };
        long run = 0;
        int k = 1;
        for (int i = 0; i < sizes.Count; i++)
        {
            if (k < parts && run >= total * k / parts && i > cuts[^1])
            {
                cuts.Add(i);
                k++;
            }
            run += sizes[i];
        }
        while (cuts.Count < parts)
            cuts.Add(Math.Max(cuts[^1] + 1, Objects.Count - (parts - cuts.Count)));
        cuts.Add(Objects.Count);
        var result = new List<byte[]>(parts);
        for (int n = 0; n < parts; n++)
        {
            int a = cuts[n], b = cuts[n + 1];
            var part = new PropBin(Version,
                n == 0 ? Dependencies.Select(item => item.ToArray()).ToList() : new List<byte[]>(),
                Classes.GetRange(a, b - a),
                Objects.GetRange(a, b - a));
            result.Add(part.ToBytes());
        }
        return result;
    }

    /// <summary>Rose <c>stub</c>：把被拆到 Global 的几份按顺序列成依赖，自己 0 个对象。</summary>
    internal static byte[] BuildStub(IReadOnlyList<string> links, int targetSize, int dummyIndex = 100)
    {
        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes("PROP"));
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)PropVersion);
        stream.Write(buffer);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)links.Count);
        stream.Write(buffer);
        foreach (string link in links)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(link);
            if (bytes.Length > StringMax) throw new InvalidDataException("stub 链接路径超过 u16 上限");
            stream.WriteByte((byte)(bytes.Length & 0xFF));
            stream.WriteByte((byte)((bytes.Length >> 8) & 0xFF));
            stream.Write(bytes);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0);
        stream.Write(buffer);
        return PadExact(stream.ToArray(), targetSize, dummyIndex);
    }

    /// <summary>
    /// 把官方 skinN.bin 变成目标槽位使用的 shell（Rose <c>build_skin_payload</c>）：
    /// 路径哈希 SkinN→Skin0、加对官方 SkinN.bin 的依赖、只保留 root/resolver 两个对象、填充到槽位 usz。
    /// </summary>
    internal static byte[] BuildSkinPayload(byte[] sourceBin, string champion, int fromSkin, int toSkin, int targetSize)
    {
        PropBin pb = Parse(sourceBin);
        var (oldRoot, oldRes) = SkinRootHashes(champion, fromSkin);
        var (newRoot, newRes) = SkinRootHashes(champion, toSkin);
        pb.ReplacePathHash(oldRoot, newRoot);
        pb.ReplacePathHash(oldRes, newRes);
        string dependency = SkinDependency(champion, fromSkin);
        pb.AddDependency(dependency);

        if (pb.ToBytes().Length > targetSize)
        {
            if (!pb.StripToSkinCore(dependency, newRoot, newRes))
                throw new InvalidDataException("皮肤 BIN 里没有可保留的 root/resolver 对象");
        }
        int root = pb.FindObject(newRoot);

        byte[]? description = null;
        try { description = pb.GetString(root, DescriptionHash); }
        catch (InvalidDataException) { }

        int extra = targetSize - pb.ToBytes().Length;
        if (extra < 0) throw new InvalidDataException($"皮肤 BIN 重写后 {pb.ToBytes().Length} 字节，超过槽位 {targetSize} 字节");

        int dummyCost = 21 + DummyStringMax;
        int descRoom = description is null ? 0 : StringMax - description.Length;
        int dummyCount;
        int descPad;
        if (extra <= descRoom)
        {
            dummyCount = 0;
            descPad = extra;
        }
        else
        {
            if (descRoom < 0) throw new InvalidDataException("皮肤描述字符串超过 u16 上限");
            dummyCount = (extra - descRoom + dummyCost - 1) / dummyCost;
            descPad = extra - dummyCount * dummyCost;
            if (descPad < 0)
            {
                dummyCount++;
                descPad = extra - dummyCount * dummyCost;
            }
            if (descPad < 0 || descPad > descRoom)
                throw new InvalidDataException($"无法用 dummy 对象填充 {extra} 字节");
        }
        if (descPad > 0)
        {
            if (description is null) throw new InvalidDataException("需要填充但根对象没有 description");
            var padded = new byte[description.Length + descPad];
            description.CopyTo(padded, 0);
            for (int i = description.Length; i < padded.Length; i++) padded[i] = (byte)' ';
            pb.SetString(root, DescriptionHash, padded);
        }
        if (dummyCount > 0) pb.AppendDummyCount(dummyCount, DummyStringMax);

        byte[] payload = pb.ToBytes();
        if (payload.Length != targetSize)
            throw new InvalidDataException($"填充后 {payload.Length} 字节，目标 {targetSize} 字节");
        return payload;
    }
}
