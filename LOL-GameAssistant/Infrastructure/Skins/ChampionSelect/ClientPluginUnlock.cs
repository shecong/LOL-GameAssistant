using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZstdSharp;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 选人页皮肤/炫彩解锁补丁：把客户端插件包换成**同尺寸**的补丁版，并在客户端更新后自动适配新版。
///
/// 两道校验都要过：
/// 1. 客户端 mount WadFile 时按 TOC 里的 xxh3_64 校验每个 chunk（校验值覆盖存储字节），
///    算错会报 "WadFile chunk verification failed"，所以替换后必须重算校验。
/// 2. 国服启动器（TinyDL）在拉起客户端前做 depot 校验：先比文件大小和 mtime（快检），
///    再比 md5。补丁包与官方文件**字节数完全一致**、mtime 写回官方值，快检直接放行。
///
/// 构建方式：
/// - 目标条目存 zstd（type 3，与官方一致）：已知版本用内嵌的 <c>Assets/ClientUnlock/*.zst</c>，
///   新版则在运行时解压出原版 JS、按锚点打补丁、再用 ZstdSharp 重新压缩；
/// - 重复区块只写一次（官方包本身有 dedup），其余条目逐字节拷贝；
/// - 末尾补零到官方文件长度；写入后把 mtime 回填成替换前的官方时间。
///
/// 客户端更新后如果锚点对不上，<see cref="Apply"/> 会拒绝写入并给出提示，需要人工更新锚点；
/// 每台机器的自动适配结果（官方哈希 / 补丁哈希）记录在 LocalApplicationData 的 state.json 里，
/// <see cref="Inspect"/> 和 <see cref="Restore"/> 靠它识别自动生成的补丁。
/// </summary>
public static class ClientPluginUnlock
{
    public sealed record Target(string Plugin, string Title, ulong EntryHash,
        string KnownOriginalSha256, string KnownPatchedSha256, string EmbeddedResource,
        int KnownPayloadLength, (string Old, string New)[] Anchors, string? LegacyPatchedSha256 = null);

    public sealed record Outcome(string Plugin, string Title, bool Ok, string Message);

    private sealed record BuildState(string Plugin, string ClientDirectory, string OfficialSha256,
        string PatchedSha256, int OfficialLength, int PayloadLength, DateTimeOffset BuiltAt,
        long OriginalCreationUtcTicks = 0, long OriginalLastWriteUtcTicks = 0, int OriginalAttributes = 0);

    private const int HeaderSize = 272;
    private const int EntrySize = 32;

    /// <summary>补丁特征串：打过的包里必须出现，没打过的包里不能出现。</summary>
    private const string UnlockMarker = "x.unlocked=!0,x.ownership";

    private const string UnlockSnippet =
        "(e||[]).forEach((x=>{x.unlocked=!0,x.ownership&&(x.ownership.owned=!0),"
        + "(x.childSkins||[]).forEach((y=>{y.unlocked=!0,y.ownership&&(y.ownership.owned=!0)}))}));";

    private static readonly (string Old, string New)[] ChampSelectAnchors =
    [
        (@"(function(){return!1===this.get(""session.allowSkinSelection"")||this.get(""viewSkin.unlocked"")}))",
            @"(function(){return!0}))"),
        (@"(function(){return!this.get(""viewSkin.unlocked"")&&!this.get(""viewSkin.isBase"")}))",
            @"(function(){return!1}))"),
        (@"handleSkinCarouselSkins:function(e){const t=this.get(""championAssetSubstitution"")",
            @"handleSkinCarouselSkins:function(e){" + UnlockSnippet + @"const t=this.get(""championAssetSubstitution"")"),
        (@"requestSetSkin:function(e){i.default.ajax({url:""/lol-champ-select/v1/session/my-selection""",
            @"requestSetSkin:function(e){var _t=this;try{localStorage.setItem(""_sc_intent"","
            + @"JSON.stringify({t:Date.now(),c:e.championId||0,s:e.id||0,p:e.parentSkinId||0}))}catch(_){}"
            + @"try{this.set(""selectedSkinId"",e.id)}catch(_){}"
            + @"try{i.default.ajax({url:""/lol-champ-select/v1/session/my-selection"""),
        (@"method:""PATCH"",errorMessage:""error_could_not_set_skin""}).then((()=>{"
            + @"this.recordDidRequestSucceed&&this.recordDidRequestSucceed(!0),"
            + @"a.Telemetry.endTracingEvent(""champ-select-skin-select""),"
            + @"a.datadogRum.stopOperationWithOk(a.datadogRum.XP_CGL_PREGAME_SKIN_SELECT)})).catch((e=>{"
            + @"this.recordDidRequestSucceed&&this.recordDidRequestSucceed(!1,e),"
            + @"a.datadogRum.stopOperationWithError(a.datadogRum.XP_CGL_PREGAME_SKIN_SELECT,e)}))}",
            @"method:""PATCH""}).then((function(){_t.recordDidRequestSucceed&&"
            + @"_t.recordDidRequestSucceed(!0)})).catch((function(){}))}catch(_){}}"),
        (@"handleSkinCarouselSkins(e){const t=(e||[]).filter((e=>!e.disabled))",
            @"handleSkinCarouselSkins(e){" + UnlockSnippet + @"const t=(e||[]).filter((e=>!e.disabled))"),
        (@"e?.unlocked&&this.requestSetSkin(e)", @"this.requestSetSkin(e)"),
    ];

    private static readonly (string Old, string New)[] JadeAnchors =
    [
        (@"handleSkinCarouselSkins(e){const t=(e||[]).filter((e=>!e.disabled))",
            @"handleSkinCarouselSkins(e){" + UnlockSnippet + @"const t=(e||[]).filter((e=>!e.disabled))"),
    ];

    public static readonly Target[] Targets =
    [
        new("rcp-fe-lol-champ-select", "选人页插件包", 0x3e2f7f1cfed3f682,
            "C706025F4AE6303018A4AF080558B1D27A514B65169FB215162E00328C00C6A8",
            "CF77B7EAFC921B86899F8343D532394BDFCE4B84D860DA3EB2E8CB401791C18F",
            "champ-select.zst", 1_723_384, ChampSelectAnchors,
            "DBE362DC5F945BBED82D4A65D74AD17065276FEEACF011F532C1AEBC7D07D718"),
        new("rcp-fe-lol-jade", "Jade 界面包", 0x63b1c7e55bed3614,
            "3441DA6E4B25FAE300D8E8B5A407809A358051C57E8026996908EE1348B7E18F",
            "64ED16CE2257361BFE96F63569D5CBFFF9C700D84FD10BC6756C7C923BA1580B",
            "jade.zst", 1_040_016, JadeAnchors,
            "E83D1EBCBB562B0089289855237A736A1DD189D32CB5193B6273B9CA2573E26A")
    ];

    private static readonly object StateGate = new();

    public static string? ResolveClientDirectory(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return null;
        string current;
        try { current = Path.GetFullPath(gamePath); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (File.Exists(current)) current = Path.GetDirectoryName(current) ?? "";
        // 国服：安装根\LeagueClient\Plugins；外服：安装根\Plugins；也接受 Game 目录或 exe 路径。
        for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(current); depth++)
        {
            if (Directory.Exists(Path.Combine(current, "Plugins"))) return current;
            string client = Path.Combine(current, "LeagueClient");
            if (Directory.Exists(Path.Combine(client, "Plugins"))) return client;
            current = Path.GetDirectoryName(current) ?? "";
        }
        return null;
    }
    public static bool IsClientRunning()
    {
        foreach (string name in new[] { "LeagueClient", "LeagueClientUx", "LeagueClientUxRender" })
        {
            var processes = System.Diagnostics.Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length > 0) return true;
        }
        return false;
    }

    public static string WadPath(string clientDirectory, Target target) =>
        Path.Combine(clientDirectory, "Plugins", target.Plugin, "assets.wad");

    /// <summary>备份放在程序自己的目录：客户端目录里多出任何文件都会被 WeGame 判成“文件损坏”。</summary>
    public static string BackupPath(string clientDirectory, Target target) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "ClientUnlock", target.Plugin, "assets.wad.sc-original");

    private static string StateFile() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "ClientUnlock", "state.json");

    private static string StateKey(string clientDirectory, Target target) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientDirectory)).ToLowerInvariant() + "|" + target.Plugin;

    private static string TempPath(Target target) =>
        Path.Combine(Path.GetDirectoryName(BackupPath("", target))!, "assets.wad.sc-temp");

    /// <summary>清理旧版本放在客户端目录里的备份/临时文件。</summary>
    public static void CleanLegacyFiles(string clientDirectory)
    {
        foreach (Target target in Targets)
        {
            string wad = WadPath(clientDirectory, target);
            foreach (string suffix in new[] { ".sc-original", ".sc-temp" })
            {
                try
                {
                    string legacy = wad + suffix;
                    if (File.Exists(legacy)) File.Delete(legacy);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>状态：patched / original / unknown / missing。自动适配过的包靠 state.json 识别。</summary>
    public static IReadOnlyList<(Target Target, string State, string Sha256)> Inspect(string clientDirectory)
    {
        var result = new List<(Target, string, string)>(Targets.Length);
        var state = ReadState();
        foreach (Target target in Targets)
        {
            string path = WadPath(clientDirectory, target);
            if (!File.Exists(path))
            {
                result.Add((target, "missing", ""));
                continue;
            }
            string sha = HashFile(path);
            state.TryGetValue(StateKey(clientDirectory, target), out BuildState? saved);
            bool legacyPatched = target.LegacyPatchedSha256 is { } legacy && Matches(sha, legacy);
            string stateName =
                Matches(sha, target.KnownPatchedSha256) || legacyPatched
                    || (saved != null && Matches(sha, saved.PatchedSha256)) ? "patched"
                : Matches(sha, target.KnownOriginalSha256) || (saved != null && Matches(sha, saved.OfficialSha256)) ? "original"
                : "unknown";
            result.Add((target, stateName, sha));
        }
        return result;
    }

    /// <summary>
    /// 写入同尺寸补丁；客户端必须已退出。返回每个包的结果。
    /// 已知版本直接用内嵌载荷；客户端更新后自动解压原版 JS、按锚点打补丁、重新压缩并重建。
    /// </summary>
    public static IReadOnlyList<Outcome> Apply(string clientDirectory, Action<string>? progress = null)
    {
        var outcomes = new List<Outcome>(Targets.Length);
        CleanLegacyFiles(clientDirectory);
        var state = ReadState();
        foreach (Target target in Targets)
        {
            string path = WadPath(clientDirectory, target);
            if (!File.Exists(path))
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, false, "找不到插件包：" + path));
                continue;
            }
            progress?.Invoke($"正在检查 {target.Title}…");
            byte[] source = File.ReadAllBytes(path);
            string sha = Convert.ToHexString(SHA256.HashData(source));
            state.TryGetValue(StateKey(clientDirectory, target), out BuildState? saved);
            // 旧版补丁（头部校验没重算，客户端挂载会失败）：先按旧哈希还原成官方包，再重新构建。
            if (target.LegacyPatchedSha256 is { } legacyPatched && Matches(sha, legacyPatched))
            {
                var restored = RestoreTarget(path, BackupPath(clientDirectory, target), target, null, legacyPatched,
                    originalCreationUtc: ToUtc(saved?.OriginalCreationUtcTicks),
                    originalLastWriteUtc: ToUtc(saved?.OriginalLastWriteUtcTicks),
                    originalAttributes: saved is { OriginalAttributes: > 0 } ? (FileAttributes)saved.OriginalAttributes : null);
                if (!restored.Ok)
                {
                    outcomes.Add(restored);
                    continue;
                }
                source = File.ReadAllBytes(path);
                sha = Convert.ToHexString(SHA256.HashData(source));
            }
            if (Matches(sha, target.KnownPatchedSha256) || (saved != null && Matches(sha, saved.PatchedSha256)))
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, true, "已是最新补丁"));
                continue;
            }

            try
            {
                progress?.Invoke($"正在写入 {target.Title}…");
                bool known = Matches(sha, target.KnownOriginalSha256);
                byte[] blob;
                int payloadLength;
                byte[]? expected = null;
                if (known)
                {
                    blob = ReadResource(target.EmbeddedResource);
                    payloadLength = target.KnownPayloadLength;
                }
                else
                {
                    var prepared = PreparePayload(source, target);
                    blob = prepared.Blob;
                    payloadLength = prepared.PayloadLength;
                    expected = prepared.Patched;
                }

                string temp = TempPath(target);
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                BuildSameSizeWad(source, temp, target, blob, payloadLength);
                string resultSha = HashFile(temp);
                if (known && !Matches(resultSha, target.KnownPatchedSha256))
                {
                    File.Delete(temp);
                    outcomes.Add(new Outcome(target.Plugin, target.Title, false,
                        $"生成结果校验失败（{Short(resultSha)}）"));
                    continue;
                }
                if (expected != null && !ReadPayload(File.ReadAllBytes(temp), target).AsSpan().SequenceEqual(expected))
                {
                    File.Delete(temp);
                    outcomes.Add(new Outcome(target.Plugin, target.Title, false, "自动适配结果自检失败，未写入"));
                    continue;
                }

                string backup = BackupPath(clientDirectory, target);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                // 客户端更新后原版包会变：旧备份留着会让“还原原版”校验不过，必须按当前版本刷新。
                if (!File.Exists(backup) || !Matches(HashFile(backup), sha))
                    File.Copy(path, backup, overwrite: true);
                // 启动器快检会比对官方 mtime；替换文件会把它刷新成“现在”，必须写回原值。
                // 原地覆盖保留文件 ID、创建时间和属性，比先写临时文件再替换更少元数据痕迹。
                DateTime officialTime = File.GetLastWriteTimeUtc(path);
                DateTime creationTime = File.GetCreationTimeUtc(path);
                FileAttributes attributes = File.GetAttributes(path);
                byte[] replacement = File.ReadAllBytes(temp);
                try
                {
                    WriteInPlace(path, replacement, officialTime, creationTime, attributes);
                }
                catch
                {
                    // 原地写不是原子的：失败时把内存里的官方源字节写回去，避免插件包留下半截内容。
                    try { WriteInPlace(path, source, officialTime, creationTime, attributes); } catch { }
                    throw;
                }
                File.Delete(temp);

                state[StateKey(clientDirectory, target)] = new BuildState(target.Plugin,
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientDirectory)), sha, resultSha,
                    source.Length, payloadLength, DateTimeOffset.Now,
                    creationTime.Ticks, officialTime.Ticks, (int)attributes);
                SaveState(state);
                outcomes.Add(new Outcome(target.Plugin, target.Title, true,
                    known ? "已写入同尺寸补丁" : "客户端已更新，已按新版自动重建补丁"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or InvalidDataException or InvalidOperationException)
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, false, error.Message));
            }
        }
        if (outcomes.Any(item => item.Ok)) RecordApplied(clientDirectory);
        return outcomes;
    }

    /// <summary>从备份还原原版。</summary>
    public static IReadOnlyList<Outcome> Restore(string clientDirectory)
    {
        var outcomes = new List<Outcome>(Targets.Length);
        var state = ReadState();
        foreach (Target target in Targets)
        {
            string key = StateKey(clientDirectory, target);
            state.TryGetValue(key, out BuildState? saved);
            Outcome outcome = RestoreTarget(WadPath(clientDirectory, target), BackupPath(clientDirectory, target),
                target, saved?.OfficialSha256, saved?.PatchedSha256, target.LegacyPatchedSha256,
                originalCreationUtc: ToUtc(saved?.OriginalCreationUtcTicks),
                originalLastWriteUtc: ToUtc(saved?.OriginalLastWriteUtcTicks),
                originalAttributes: saved is { OriginalAttributes: > 0 } ? (FileAttributes)saved.OriginalAttributes : null);
            outcomes.Add(outcome);
            if (outcome.Ok && saved != null)
            {
                state.Remove(key);
                SaveState(state);
            }
        }
        return outcomes;
    }

    internal static Outcome RestoreTarget(string path, string backup, Target target,
        string? expectedOriginalSha = null, string? expectedPatchedSha = null, string? legacyPatchedSha = null,
        DateTime? originalCreationUtc = null, DateTime? originalLastWriteUtc = null, FileAttributes? originalAttributes = null)
    {
        string legacyBackup = path + ".sc-original";
        string legacyTemp = path + ".sc-temp";
        string original = expectedOriginalSha ?? target.KnownOriginalSha256;
        string patched = expectedPatchedSha ?? target.KnownPatchedSha256;
        Outcome Result(bool ok, string message) => new(target.Plugin, target.Title, ok, message);
        bool Matches(string sha, string expected) => string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return Result(false, "插件包缺失，请在 WeGame 中修复游戏");
            string current = HashFile(path);
            bool alreadyOriginal = Matches(current, original);
            if (!alreadyOriginal)
            {
                if (!Matches(current, patched) && (legacyPatchedSha is null || !Matches(current, legacyPatchedSha)))
                    return Result(false, "当前包不是已知补丁版，未覆盖；请在 WeGame 中修复游戏");

                // 应用目录和客户端可能不在同一卷；校验同目录副本，再一次性替换目标。
                string temp = path + ".sc-restore-" + Guid.NewGuid().ToString("N");
                try
                {
                    bool verified = false;
                    foreach (string candidate in new[] { backup, legacyBackup })
                    {
                        if (!File.Exists(candidate)) continue;
                        File.Copy(candidate, temp, overwrite: true);
                        if (!Matches(HashFile(temp), original)) continue;
                        verified = true;
                        break;
                    }
                    if (!verified) return Result(false,
                        "原版备份对应旧客户端版本；请用 WeGame 修复游戏后重新解锁");
                    string after = HashFile(path);
                    if (!Matches(after, patched) && (legacyPatchedSha is null || !Matches(after, legacyPatchedSha)))
                        return Result(false, "还原期间插件包发生变化，未覆盖；请重新检查");
                    DateTime lastWrite = originalLastWriteUtc ?? File.GetLastWriteTimeUtc(path);
                    DateTime creation = originalCreationUtc ?? File.GetCreationTimeUtc(path);
                    FileAttributes attributes = originalAttributes ?? File.GetAttributes(path);
                    byte[] replacement = File.ReadAllBytes(temp);
                    WriteInPlace(path, replacement, lastWrite, creation, attributes);
                }
                finally { File.Delete(temp); }

                if (!Matches(HashFile(path), original))
                    return Result(false, "还原后 SHA-256 不符；请在 WeGame 中修复游戏");
            }

            try
            {
                File.Delete(legacyTemp);
                File.Delete(legacyBackup);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Result(false, "原版 SHA-256 已核对，但旧补丁文件清理失败：" + error.Message);
            }
            return Result(true, alreadyOriginal ? "已是原版（SHA-256 一致）" : "已还原原版（SHA-256 一致）");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result(false, "还原未完成：" + error.Message);
        }
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 64 * 1024, options: FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool Matches(string sha, string expected) =>
        string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase);

    private static string Short(string sha) => sha.Length >= 16 ? sha[..16] : sha;

    private static DateTime? ToUtc(long? ticks) =>
        ticks is > 0 ? new DateTime(ticks.Value, DateTimeKind.Utc) : null;

    /// <summary>Overwrite the existing file in place, preserving its identity, then restore the original times and attributes.</summary>
    private static void WriteInPlace(string path, byte[] contents, DateTime lastWriteUtc, DateTime creationUtc, FileAttributes attributes)
    {
        using (var target = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.WriteThrough))
        {
            if (target.Length != contents.Length)
                throw new InvalidDataException("原地写入长度与官方文件不一致");
            target.Position = 0;
            target.Write(contents, 0, contents.Length);
            target.Flush(true);
        }
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        File.SetCreationTimeUtc(path, creationUtc);
        File.SetAttributes(path, attributes);
    }

    private static byte[] ReadResource(string name)
    {
        var assembly = typeof(ClientPluginUnlock).Assembly;
        string? full = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.EndsWith(name, StringComparison.OrdinalIgnoreCase));
        if (full is null) throw new InvalidOperationException("缺少内嵌补丁资源：" + name);
        using Stream stream = assembly.GetManifestResourceStream(full)
            ?? throw new InvalidOperationException("无法读取内嵌补丁资源：" + name);
        using var buffer = new MemoryStream((int)stream.Length);
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>客户端更新后：解出原版 JS → 按锚点打补丁 → 重新压缩成 zstd 载荷。</summary>
    private static (byte[] Blob, int PayloadLength, byte[] Patched) PreparePayload(byte[] source, Target target)
    {
        byte[] official = ReadPayload(source, target);
        if (IndexOf(official, Encoding.UTF8.GetBytes(UnlockMarker)) >= 0)
            throw new InvalidDataException("当前包已经是补丁版；请先关闭开关还原官方原版，再重新写入");
        byte[] patched = ApplyAnchors(official, target.Anchors);
        using var compressor = new Compressor(22);
        byte[] blob = compressor.Wrap(patched).ToArray();
        return (blob, patched.Length, patched);
    }

    /// <summary>从 WAD 里解出目标条目的原始 JS。</summary>
    private static byte[] ReadPayload(byte[] source, Target target)
    {
        if (source.Length < HeaderSize) throw new InvalidDataException("WAD 头部不完整");
        int count = BitConverter.ToInt32(source, 268);
        if (count <= 0 || count > 100_000) throw new InvalidDataException($"WAD 条目数异常：{count}");
        for (int index = 0; index < count; index++)
        {
            int entry = HeaderSize + index * EntrySize;
            if (BitConverter.ToUInt64(source, entry) != target.EntryHash) continue;
            uint offset = BitConverter.ToUInt32(source, entry + 8);
            int size = BitConverter.ToInt32(source, entry + 12);
            uint uncompressed = BitConverter.ToUInt32(source, entry + 16);
            uint type = BitConverter.ToUInt32(source, entry + 20);
            if (offset + (long)size > source.Length) throw new InvalidDataException("目标条目越界");
            if (type != 3) throw new InvalidDataException($"目标条目不是 zstd 块（type={type}），需要人工适配");
            if (uncompressed is 0 or > 64 * 1024 * 1024) throw new InvalidDataException("目标条目解压尺寸异常");
            byte[] output = new byte[uncompressed];
            using var decoder = new Decompressor();
            int written = decoder.Unwrap(source.AsSpan((int)offset, size), output.AsSpan());
            if (written != output.Length)
                throw new InvalidDataException($"目标条目解压长度不符：{written} != {output.Length}");
            return output;
        }
        throw new InvalidDataException("目标条目不存在，客户端结构可能已变化");
    }

    /// <summary>逐个应用补丁锚点：每个锚点必须恰好命中一次，否则拒绝（客户端大改时锚点会漂）。</summary>
    private static byte[] ApplyAnchors(byte[] js, (string Old, string New)[] anchors)
    {
        byte[] result = js;
        for (int i = 0; i < anchors.Length; i++)
        {
            byte[] oldBytes = Encoding.UTF8.GetBytes(anchors[i].Old);
            byte[] newBytes = Encoding.UTF8.GetBytes(anchors[i].New);
            int index = IndexOf(result, oldBytes);
            if (index < 0)
                throw new InvalidDataException($"补丁锚点 #{i + 1} 在新版 JS 里找不到，需要人工适配");
            if (IndexOf(result.AsSpan(index + 1), oldBytes) >= 0)
                throw new InvalidDataException($"补丁锚点 #{i + 1} 命中多次，拒绝写入");
            byte[] next = new byte[result.Length - oldBytes.Length + newBytes.Length];
            Array.Copy(result, 0, next, 0, index);
            Array.Copy(newBytes, 0, next, index, newBytes.Length);
            Array.Copy(result, index + oldBytes.Length, next, index + newBytes.Length, result.Length - index - oldBytes.Length);
            result = next;
        }
        if (IndexOf(result, Encoding.UTF8.GetBytes(UnlockMarker)) < 0)
            throw new InvalidDataException("补丁结果缺少解锁片段，拒绝写入");
        return result;
    }

    private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.Length == 0) return 0;
        int last = haystack.Length - needle.Length;
        for (int i = 0; i <= last; i++)
            if (haystack.Slice(i, needle.Length).SequenceEqual(needle)) return i;
        return -1;
    }

    /// <summary>
    /// 按原 TOC 顺序重建**同尺寸**补丁包。
    ///
    /// - 目标条目换成传入的 zstd 载荷（type=3），uncompressed 取 payloadLength；
    /// - 其余条目逐字节拷贝，重复区块只落盘一次（官方包本身带 dedup）；
    /// - 每个 chunk 现算 xxh3_64（覆盖存储字节），末尾补零到官方长度。
    /// </summary>
    private static void BuildSameSizeWad(byte[] source, string outputPath, Target target, byte[] compressed, int payloadLength)
    {
        if (source.Length < HeaderSize) throw new InvalidDataException("WAD 头部不完整");
        int count = BitConverter.ToInt32(source, 268);
        if (count <= 0 || count > 100_000) throw new InvalidDataException($"WAD 条目数异常：{count}");
        long payloadStart = HeaderSize + (long)count * EntrySize;
        if (payloadStart % 16 != 0) payloadStart += 16 - payloadStart % 16;
        if (payloadStart > source.Length) throw new InvalidDataException("WAD 目录越界");

        var toc = new byte[count * EntrySize];
        var reuse = new Dictionary<(uint Offset, int Size), long>();
        var writes = new List<(long Offset, int SourceOffset, int Length)>(count);
        long targetOffset = -1;
        long cursor = payloadStart;

        for (int index = 0; index < count; index++)
        {
            int entry = HeaderSize + index * EntrySize;
            ulong hash = BitConverter.ToUInt64(source, entry);
            uint offset = BitConverter.ToUInt32(source, entry + 8);
            int size = BitConverter.ToInt32(source, entry + 12);
            uint uncompressed = BitConverter.ToUInt32(source, entry + 16);
            uint type = BitConverter.ToUInt32(source, entry + 20);
            if (offset + (long)size > source.Length)
                throw new InvalidDataException($"WAD 条目越界：index={index}");

            long newOffset;
            int newSize = size;
            ulong checksum;
            if (hash == target.EntryHash)
            {
                if (targetOffset >= 0) throw new InvalidDataException("目标条目在 TOC 出现多次");
                newOffset = cursor;
                targetOffset = newOffset;
                newSize = compressed.Length;
                uncompressed = (uint)payloadLength;
                type = 3;
                checksum = XxHash3.HashToUInt64(compressed);
                cursor += newSize;
            }
            else if (reuse.TryGetValue((offset, size), out long existing))
            {
                newOffset = existing;
                checksum = XxHash3.HashToUInt64(source.AsSpan((int)offset, size));
            }
            else
            {
                newOffset = cursor;
                reuse[(offset, size)] = newOffset;
                checksum = XxHash3.HashToUInt64(source.AsSpan((int)offset, size));
                writes.Add((newOffset, (int)offset, size));
                cursor += size;
            }

            int baseOffset = index * EntrySize;
            BitConverter.TryWriteBytes(toc.AsSpan(baseOffset, 8), hash);
            BitConverter.TryWriteBytes(toc.AsSpan(baseOffset + 8, 4), (uint)newOffset);
            BitConverter.TryWriteBytes(toc.AsSpan(baseOffset + 12, 4), (uint)newSize);
            BitConverter.TryWriteBytes(toc.AsSpan(baseOffset + 16, 4), uncompressed);
            BitConverter.TryWriteBytes(toc.AsSpan(baseOffset + 20, 4), type);
            BitConverter.TryWriteBytes(toc.AsSpan(baseOffset + 24, 8), checksum);
        }
        if (targetOffset < 0) throw new InvalidDataException("目标条目不存在，客户端版本可能已变化");
        if (cursor > source.Length)
            throw new InvalidDataException($"重建结果比官方包大 {cursor - source.Length} 字节，无法保持同尺寸；需要人工适配");

        // 先分配零填充的输出，再按新偏移落盘：末尾的 padding 天然就是 0。
        byte[] output = new byte[source.Length];
        Array.Copy(source, 0, output, 0, HeaderSize);
        Array.Copy(toc, 0, output, HeaderSize, toc.Length);
        // 客户端挂载 WAD 时会校验头部校验和：按数据偏移升序拼接 32 字节条目后取 xxh64。
        // 目标 chunk 的校验和变了，头部校验必须跟着重算，否则客户端直接 "Could not mount WadFile"。
        var order = new int[count];
        for (int index = 0; index < count; index++) order[index] = index;
        Array.Sort(order, (left, right) =>
        {
            uint leftOffset = BitConverter.ToUInt32(toc, left * EntrySize + 8);
            uint rightOffset = BitConverter.ToUInt32(toc, right * EntrySize + 8);
            return leftOffset != rightOffset ? leftOffset.CompareTo(rightOffset) : left.CompareTo(right);
        });
        var orderedToc = new byte[count * EntrySize];
        for (int index = 0; index < count; index++)
            Array.Copy(toc, order[index] * EntrySize, orderedToc, index * EntrySize, EntrySize);
        BitConverter.TryWriteBytes(output.AsSpan(260, 8), XxHash64.HashToUInt64(orderedToc));
        foreach (var (offset, sourceOffset, length) in writes)
            Array.Copy(source, sourceOffset, output, (int)offset, length);
        Array.Copy(compressed, 0, output, (int)targetOffset, compressed.Length);
        File.WriteAllBytes(outputPath, output);
    }

    private static Dictionary<string, BuildState> ReadState()
    {
        lock (StateGate)
        {
            var empty = new Dictionary<string, BuildState>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string file = StateFile();
                if (!File.Exists(file)) return empty;
                if (new FileInfo(file).Length > 64 * 1024) return empty;
                var saved = JsonSerializer.Deserialize<Dictionary<string, BuildState>>(File.ReadAllText(file));
                return saved is null ? empty : new Dictionary<string, BuildState>(saved, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return empty;
            }
        }
    }

    /// <summary>最近一次写入补丁的时间，用来判断运行中的客户端是不是在写入之前启动的。</summary>
    public sealed record AppliedRecord(DateTimeOffset AppliedAt, string ClientDirectory);

    public static void RecordApplied(string clientDirectory)
    {
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(StateFile())!, "applied.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(
                    new AppliedRecord(DateTimeOffset.Now, Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientDirectory))),
                    new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, file, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public static DateTimeOffset? TryGetLastApplied(string clientDirectory)
    {
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(StateFile())!, "applied.json");
            if (!File.Exists(file)) return null;
            var record = JsonSerializer.Deserialize<AppliedRecord>(File.ReadAllText(file));
            if (record is null) return null;
            string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientDirectory));
            return string.Equals(record.ClientDirectory, directory, StringComparison.OrdinalIgnoreCase)
                ? record.AppliedAt
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>正在运行的客户端里最早的那个进程启动时间（UTC）。</summary>
    public static bool TryGetClientStartTime(out DateTime startUtc)
    {
        DateTime earliest = DateTime.MaxValue;
        foreach (string name in new[] { "LeagueClient", "LeagueClientUx", "LeagueClientUxRender" })
        {
            var processes = System.Diagnostics.Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        DateTime start = process.StartTime.ToUniversalTime();
                        if (start < earliest) earliest = start;
                    }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        startUtc = earliest;
        return earliest != DateTime.MaxValue;
    }

    private static void SaveState(Dictionary<string, BuildState> state)
    {
        lock (StateGate)
        {
            string file = StateFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, file, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
