using System.IO.Hashing;
using System.Security.Cryptography;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 选人页皮肤/炫彩解锁补丁：在本地客户端插件包里就地替换选人页 JS。
///
/// 客户端会校验每个 chunk 的 xxh3_64（存在 TOC 条目的最后 8 字节），
/// 所以替换后必须重算校验并重排后续偏移，否则启动会报
/// "WadFile chunk verification failed"。
///
/// 这里只认已知原版哈希：版本不匹配直接拒绝，绝不写坏别人的客户端。
///
/// 当前适配：Releases/16.24（Tencent patchline，2026-12-09 构建，插件包 2026-12-10 推送）。
/// 客户端插件包再更新时，用新 assets.wad 里的原版 JS 重跑同一组替换，
/// 再按 BuildPatchedWad 重算 OriginalSha256 / PatchedSha256 即可，替换点见 Assets/ClientUnlock。
/// </summary>
public static class ClientPluginUnlock
{
    public sealed record Target(string Plugin, string Title, ulong EntryHash,
        string OriginalSha256, string PatchedSha256, string ResourceName);

    public sealed record Outcome(string Plugin, string Title, bool Ok, string Message);

    public static readonly Target[] Targets =
    [
        new("rcp-fe-lol-champ-select", "选人页插件包", 0x3e2f7f1cfed3f682,
            "C706025F4AE6303018A4AF080558B1D27A514B65169FB215162E00328C00C6A8",
            "238F3E84C18BE0170F9E3581AAE8831F4FA46CF2F5C80C5B6150A18757B96204",
            "champ-select.js"),
        new("rcp-fe-lol-jade", "Jade 界面包", 0x63b1c7e55bed3614,
            "3441DA6E4B25FAE300D8E8B5A407809A358051C57E8026996908EE1348B7E18F",
            "E7AAA31AFB5D722CB5D15BF3C3705DF54B2098AC27123146BB3C148D788D2871",
            "jade.js")
    ];

    public static string? ResolveClientDirectory(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return null;
        string path = Path.GetFullPath(gamePath);
        // 传进来的可能是游戏目录（…\Game）或客户端目录本身。
        if (Directory.Exists(Path.Combine(path, "Plugins"))) return path;
        string parent = Path.GetFullPath(Path.Combine(path, ".."));
        string client = Path.Combine(parent, "LeagueClient");
        if (Directory.Exists(Path.Combine(client, "Plugins"))) return client;
        if (Directory.Exists(Path.Combine(path, "LeagueClient", "Plugins"))) return Path.Combine(path, "LeagueClient");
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

    /// <summary>状态：patched / original / unknown / missing。</summary>
    public static IReadOnlyList<(Target Target, string State, string Sha256)> Inspect(string clientDirectory)
    {
        var result = new List<(Target, string, string)>(Targets.Length);
        foreach (Target target in Targets)
        {
            string path = WadPath(clientDirectory, target);
            if (!File.Exists(path))
            {
                result.Add((target, "missing", ""));
                continue;
            }
            string sha = HashFile(path);
            string state = string.Equals(sha, target.PatchedSha256, StringComparison.OrdinalIgnoreCase) ? "patched"
                : string.Equals(sha, target.OriginalSha256, StringComparison.OrdinalIgnoreCase) ? "original"
                : "unknown";
            result.Add((target, state, sha));
        }
        return result;
    }

    /// <summary>写入补丁；客户端必须已退出。返回每个包的结果。</summary>
    public static IReadOnlyList<Outcome> Apply(string clientDirectory, Action<string>? progress = null)
    {
        var outcomes = new List<Outcome>(Targets.Length);
        CleanLegacyFiles(clientDirectory);
        foreach (Target target in Targets)
        {
            string path = WadPath(clientDirectory, target);
            if (!File.Exists(path))
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, false, "找不到插件包：" + path));
                continue;
            }
            progress?.Invoke($"正在检查 {target.Title}…");
            string sha = HashFile(path);
            if (string.Equals(sha, target.PatchedSha256, StringComparison.OrdinalIgnoreCase))
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, true, "已是最新补丁"));
                continue;
            }
            if (!string.Equals(sha, target.OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, false,
                    $"版本不匹配（{sha[..16]}），当前客户端不是补丁适配版本"));
                continue;
            }
            try
            {
                progress?.Invoke($"正在写入 {target.Title}…");
                byte[] replacement = ReadResource(target.ResourceName);
                string temp = TempPath(target);
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                BuildPatchedWad(path, temp, target.EntryHash, replacement);
                string resultSha = HashFile(temp);
                if (!string.Equals(resultSha, target.PatchedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(temp);
                    outcomes.Add(new Outcome(target.Plugin, target.Title, false,
                        $"生成结果校验失败（{resultSha[..16]}）"));
                    continue;
                }
                string backup = BackupPath(clientDirectory, target);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                // 客户端更新后原版包会变：旧备份留着会让“还原原版”校验不过，必须按当前版本刷新。
                if (!File.Exists(backup) ||
                    !string.Equals(HashFile(backup), target.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, backup, overwrite: true);
                File.Move(temp, path, overwrite: true);
                outcomes.Add(new Outcome(target.Plugin, target.Title, true, "已写入补丁"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                outcomes.Add(new Outcome(target.Plugin, target.Title, false, error.Message));
            }
        }
        return outcomes;
    }

    /// <summary>从备份还原原版。</summary>
    public static IReadOnlyList<Outcome> Restore(string clientDirectory)
    {
        var outcomes = new List<Outcome>(Targets.Length);
        foreach (Target target in Targets)
            outcomes.Add(RestoreTarget(WadPath(clientDirectory, target), BackupPath(clientDirectory, target), target));
        return outcomes;
    }

    internal static Outcome RestoreTarget(string path, string backup, Target target)
    {
        string legacyBackup = path + ".sc-original";
        string legacyTemp = path + ".sc-temp";
        Outcome Result(bool ok, string message) => new(target.Plugin, target.Title, ok, message);
        bool Matches(string sha, string expected) => string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return Result(false, "插件包缺失，请在 WeGame 中修复游戏");
            string current = HashFile(path);
            bool alreadyOriginal = Matches(current, target.OriginalSha256);
            if (!alreadyOriginal)
            {
                if (!Matches(current, target.PatchedSha256))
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
                        if (!Matches(HashFile(temp), target.OriginalSha256)) continue;
                        verified = true;
                        break;
                    }
                    if (!verified) return Result(false,
                        "原版备份对应旧客户端版本；请用 WeGame 修复游戏后重新解锁");
                    if (!Matches(HashFile(path), target.PatchedSha256))
                        return Result(false, "还原期间插件包发生变化，未覆盖；请重新检查");
                    File.Move(temp, path, overwrite: true);
                }
                finally { File.Delete(temp); }

                if (!Matches(HashFile(path), target.OriginalSha256))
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

    /// <summary>按原 TOC 顺序重建 WAD：替换目标条目、重算 xxh3、重排偏移、16 字节对齐。</summary>
    private static void BuildPatchedWad(string sourcePath, string outputPath, ulong entryHash, byte[] replacement)
    {
        byte[] source = File.ReadAllBytes(sourcePath);
        if (source.Length < 272) throw new InvalidDataException("WAD 头部不完整");
        int count = BitConverter.ToInt32(source, 268);
        if (count <= 0 || count > 100_000) throw new InvalidDataException($"WAD 条目数异常：{count}");
        const int HeaderSize = 272;
        const int EntrySize = 32;
        long payloadStart = HeaderSize + (long)count * EntrySize;
        if (payloadStart % 16 != 0) payloadStart += 16 - payloadStart % 16;
        if (payloadStart > source.Length) throw new InvalidDataException("WAD 目录越界");

        var hashes = new ulong[count];
        var offsets = new long[count];
        var sizes = new int[count];
        var replaced = new bool[count];
        bool anyReplaced = false;

        for (int index = 0; index < count; index++)
        {
            int entry = HeaderSize + index * EntrySize;
            hashes[index] = BitConverter.ToUInt64(source, entry);
            long offset = BitConverter.ToUInt32(source, entry + 8);
            int size = BitConverter.ToInt32(source, entry + 12);
            if (offset < 0 || size < 0 || offset + size > source.Length)
                throw new InvalidDataException($"WAD 条目越界：index={index}");
            offsets[index] = offset;
            sizes[index] = size;
            if (hashes[index] == entryHash)
            {
                replaced[index] = true;
                sizes[index] = replacement.Length;
                anyReplaced = true;
            }
        }
        if (!anyReplaced) throw new InvalidDataException("目标条目不存在，客户端版本可能已变化");

        var toc = new byte[count * EntrySize];
        var newOffsets = new long[count];
        long cursor = payloadStart;
        for (int index = 0; index < count; index++)
        {
            ReadOnlySpan<byte> blob = replaced[index]
                ? replacement
                : source.AsSpan((int)offsets[index], sizes[index]);
            ulong checksum = XxHash3.HashToUInt64(blob);
            newOffsets[index] = cursor;
            cursor += sizes[index];

            int entry = index * EntrySize;
            BitConverter.TryWriteBytes(toc.AsSpan(entry, 8), hashes[index]);
            BitConverter.TryWriteBytes(toc.AsSpan(entry + 8, 4), (uint)newOffsets[index]);
            BitConverter.TryWriteBytes(toc.AsSpan(entry + 12, 4), (uint)sizes[index]);
            // 原始 meta：uncompressed(u32) + type(u32) + checksum(u64)
            Buffer.BlockCopy(source, HeaderSize + entry + 16, toc, entry + 16, 16);
            if (replaced[index])
            {
                BitConverter.TryWriteBytes(toc.AsSpan(entry + 16, 4), (uint)replacement.Length);
                BitConverter.TryWriteBytes(toc.AsSpan(entry + 20, 4), 0u); // type = 0（存储）
            }
            BitConverter.TryWriteBytes(toc.AsSpan(entry + 24, 8), checksum);
        }

        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        output.Write(source, 0, HeaderSize);
        output.Write(toc, 0, toc.Length);
        long missing = payloadStart - (HeaderSize + (long)count * EntrySize);
        if (missing > 0) output.Write(new byte[missing], 0, (int)missing);
        for (int index = 0; index < count; index++)
        {
            if (replaced[index]) output.Write(replacement, 0, replacement.Length);
            else output.Write(source, (int)offsets[index], sizes[index]);
        }
    }
}
