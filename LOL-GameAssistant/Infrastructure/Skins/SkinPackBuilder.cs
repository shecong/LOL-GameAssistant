using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using ZstdSharp;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 本地皮肤包生成器（C# 版，取代 build-skin-packs-fast.py）。
/// 清单 → 路径哈希 → 客户端 skin bin → zstd 解压 → 换两个入口键 → raw fantome → mod-tools import。
/// 打包仍交给 mod-tools：压缩参数与目录校验值由它计算。
/// </summary>
public static class SkinPackBuilder
{
    public sealed record Outcome(int Generated, int Skipped, int Failed);

    internal static bool IsSupportedChampionKey(string championKey) => championKey.Length is > 0 and <= 64 &&
        championKey.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>创建供 mod-tools 导入的原始包；不会写入游戏目录或覆盖层 WAD。</summary>
    internal static void WriteSlotArchive(string gamePath, string championKey, int sourceSlot, int targetSlot,
        string hashesPath, string archive, CancellationToken token)
    {
        if (!IsSupportedChampionKey(championKey) ||
            sourceSlot is <= 0 or >= 1000 || targetSlot is < 0 or >= 1000 || targetSlot == sourceSlot)
            throw new InvalidDataException("不支持该皮肤槽位组合");

        string championDir = championKey.ToLowerInvariant();
        string PathFor(int slot) => $"data/characters/{championDir}/skins/skin{slot}.bin";
        string sourcePath = PathFor(sourceSlot), targetPath = PathFor(targetSlot);
        var hashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(hashesPath))
        {
            token.ThrowIfCancellationRequested();
            if (line.Length < 18 || line[16] != ' ') continue;
            ReadOnlySpan<char> path = line.AsSpan(17).Trim();
            string? key = path.SequenceEqual(sourcePath) ? sourcePath : path.SequenceEqual(targetPath) ? targetPath : null;
            if (key is not null && ulong.TryParse(line.AsSpan(0, 16),
                    System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong hash))
            {
                hashes[key] = hash;
                if (hashes.Count == 2) break;
            }
        }

        string wadPath = Path.Combine(gamePath, "DATA", "FINAL", "Champions", championKey + ".wad.client");
        WadFile.Table table = WadFile.Read(wadPath);
        byte[] ReadBin(string path)
        {
            if (!hashes.TryGetValue(path, out ulong hash) || !table.ByHash.TryGetValue(hash, out var chunk))
                throw new InvalidDataException($"当前游戏资源中找不到 {path}");
            if (chunk.Size is 0 or > WadFile.MaxChunkSize || chunk.CompressedSize is 0 or > WadFile.MaxChunkSize)
                throw new InvalidDataException($"皮肤定义大小无效：{path}");
            byte[] payload = Extract(wadPath, chunk);
            return chunk.Type == 0 && chunk.CompressedSize == chunk.Size ? payload : Decompress(payload, chunk.Size);
        }

        uint sourceLink = SkinPackKeys.FindLinkKey(ReadBin(sourcePath))
            ?? throw new InvalidDataException("实际槽位缺少特效表键");
        byte[] targetBin = ReadBin(targetPath);
        uint targetLink = SkinPackKeys.FindLinkKey(targetBin)
            ?? throw new InvalidDataException("目标皮肤缺少特效表键");
        byte[] packed = SkinPackKeys.SwapKeys(targetBin,
            SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(championDir, targetSlot)),
            SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(championDir, sourceSlot)),
            targetLink, sourceLink, out int pathHits, out int linkHits);
        if (pathHits == 0 || linkHits == 0)
            throw new InvalidDataException("目标皮肤缺少可匹配的入口键，不生成覆盖包");

        token.ThrowIfCancellationRequested();
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        using (var stream = zip.CreateEntry("raw/" + sourcePath, CompressionLevel.Fastest).Open())
            stream.Write(packed);
        using (var stream = zip.CreateEntry("META/info.json", CompressionLevel.Fastest).Open())
            JsonSerializer.Serialize(stream, new { Name = $"{championKey} skin{sourceSlot} to skin{targetSlot}", Author = "local", Version = "1.0" });
    }

    private sealed record Manifest(IReadOnlyList<ManifestEntry> Files);
    private sealed record ManifestEntry(string ChampionKey, int ChampionId, string SkinId, int SkinNum, string? ChromaId);

    private sealed record WorkItem(string ChampionKey, string WadName, string ChampionDir, int SkinNum, bool IsChroma,
        string TargetPath, ulong BinHash, uint NewKey1, uint NewKey2);

    public static async Task<Outcome> BuildAsync(string gamePath, Action<string>? report = null,
        Action<int, int>? progress = null, int parallelism = 3, CancellationToken token = default,
        Action<SkinPackGenerationProgress>? details = null, string? onlyChampion = null)
    {
        string hashesPath = FindTool("hashes.game.txt") ?? throw new FileNotFoundException("缺少 Tools\\Cslol\\hashes.game.txt");
        string modTools = FindTool("mod-tools.exe") ?? throw new FileNotFoundException("缺少 Tools\\Cslol\\mod-tools.exe");
        string manifestPath = FindManifest() ?? throw new FileNotFoundException("找不到资源清单 manifest.json");
        Manifest manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("清单解析失败");

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (ManifestEntry entry in manifest.Files)
        {
            string championDir = entry.ChampionKey.ToLowerInvariant();
            wanted.Add($"data/characters/{championDir}/skins/skin{entry.SkinNum}.bin");
            wanted.Add($"data/characters/{championDir}/skins/skin0.bin");
            if (int.TryParse(entry.ChromaId, out int chromaId))
            {
                int chromaNum = chromaId - entry.ChampionId * 1000;
                if (chromaNum > 0) wanted.Add($"data/characters/{championDir}/skins/skin{chromaNum}.bin");
            }
        }
        report?.Invoke($"清单 {manifest.Files.Count} 条，需要 {wanted.Count} 个皮肤定义");

        var hashes = new Dictionary<string, ulong>(wanted.Count, StringComparer.Ordinal);
        using (var reader = new StreamReader(hashesPath, Encoding.UTF8))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                token.ThrowIfCancellationRequested();
                if (line.Length < 18 || line[16] != ' ') continue;
                string path = line[17..].Trim();
                if (wanted.Contains(path)) hashes[path] = Convert.ToUInt64(line[..16], 16);
            }
        }
        report?.Invoke($"路径哈希就绪：{hashes.Count} 条");

        string championsDir = Path.Combine(gamePath, "DATA", "FINAL", "Champions");
        string packsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "Cslol", "local-packs");
        var groups = manifest.Files
            .Where(entry => onlyChampion is null || string.Equals(entry.ChampionKey, onlyChampion, StringComparison.OrdinalIgnoreCase))
            .GroupBy(entry => entry.ChampionKey, StringComparer.Ordinal).ToArray();
        var work = new List<WorkItem>();

        int skinTotal = 0, chromaTotal = 0, skinExisting = 0, chromaExisting = 0, skinSkipped = 0, chromaSkipped = 0;
        int skinGenerated = 0, chromaGenerated = 0, skinFailed = 0, chromaFailed = 0;
        int championsCompleted = 0;
        var sync = new object();

        void Emit(string stage, string champion)
        {
            if (details is null) return;
            SkinPackGenerationProgress snapshot;
            lock (sync)
            {
                snapshot = new SkinPackGenerationProgress
                {
                    Stage = stage,
                    Champion = champion,
                    OutputDirectory = packsRoot,
                    ChampionsCompleted = championsCompleted,
                    ChampionsTotal = groups.Length,
                    SkinTotal = skinTotal,
                    SkinGenerated = skinGenerated,
                    SkinExisting = skinExisting,
                    SkinSkipped = skinSkipped,
                    SkinFailed = skinFailed,
                    ChromaTotal = chromaTotal,
                    ChromaGenerated = chromaGenerated,
                    ChromaExisting = chromaExisting,
                    ChromaSkipped = chromaSkipped,
                    ChromaFailed = chromaFailed,
                };
            }
            details(snapshot);
        }

        foreach (IGrouping<string, ManifestEntry> group in groups)
        {
            token.ThrowIfCancellationRequested();
            string wadName = group.Key;
            string championDir = wadName.ToLowerInvariant();
            string wadPath = Path.Combine(championsDir, wadName + ".wad.client");
            if (File.Exists(wadPath))
            {
                WadFile.Table table;
                try { table = WadFile.Read(wadPath); }
                catch (Exception error) when (error is IOException or InvalidDataException) { table = null!; }
                if (table is not null &&
                    hashes.TryGetValue($"data/characters/{championDir}/skins/skin0.bin", out ulong baseHash) &&
                    table.ByHash.TryGetValue(baseHash, out WadFile.Entry baseEntry))
                {
                    uint newKey2 = 0;
                    try
                    {
                        byte[] baseBin = Decompress(Extract(wadPath, baseEntry), baseEntry.Size);
                        newKey2 = SkinPackKeys.FindLinkKey(baseBin) ?? 0;
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException) { }
                    if (newKey2 != 0)
                    {
                        uint newKey1 = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(championDir, 0));
                        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (ManifestEntry entry in group)
                        {
                            Plan(entry.SkinNum, entry.SkinId, false);
                            if (int.TryParse(entry.ChromaId, out int chromaId))
                            {
                                int chromaNum = chromaId - entry.ChampionId * 1000;
                                if (chromaNum > 0) Plan(chromaNum, chromaId.ToString(), true);
                            }
                        }

                        void Plan(int skinNum, string id, bool isChroma)
                        {
                            string target = Path.Combine(packsRoot, wadName, id, wadName + ".wad.client");
                            if (!planned.Add(target)) return;
                            if (isChroma) chromaTotal++; else skinTotal++;
                            if (File.Exists(target) && new FileInfo(target).Length > 1024)
                            {
                                if (isChroma) chromaExisting++; else skinExisting++;
                                return;
                            }
                            string binPath = $"data/characters/{championDir}/skins/skin{skinNum}.bin";
                            if (!hashes.TryGetValue(binPath, out ulong hash) || !table.ByHash.ContainsKey(hash))
                            {
                                if (isChroma) chromaSkipped++; else skinSkipped++;
                                return;
                            }
                            work.Add(new WorkItem(wadName, wadName, championDir, skinNum, isChroma, target, hash, newKey1, newKey2));
                            if (isChroma) { } else { }
                        }
                    }
                }
            }
            championsCompleted++;
            Emit("planning", wadName);
        }
        report?.Invoke($"待生成 {work.Count} 个皮肤包（已有 {skinExisting + chromaExisting}，缺 bin {skinSkipped + chromaSkipped}）");
        Emit("running", "");
        progress?.Invoke(0, work.Count);

        int done = 0, generated = 0, failed = 0;
        await Parallel.ForEachAsync(work,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism), CancellationToken = token },
            (item, ct) =>
            {
                try
                {
                    Build(item, gamePath, modTools, ct);
                    Interlocked.Increment(ref generated);
                    if (item.IsChroma) Interlocked.Increment(ref chromaGenerated);
                    else Interlocked.Increment(ref skinGenerated);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    Interlocked.Increment(ref failed);
                    if (item.IsChroma) Interlocked.Increment(ref chromaFailed);
                    else Interlocked.Increment(ref skinFailed);
                    report?.Invoke($"[{item.ChampionKey}] skin{item.SkinNum} 失败：{error.Message}");
                }
                finally
                {
                    int current = Interlocked.Increment(ref done);
                    progress?.Invoke(current, work.Count);
                    Emit("running", item.ChampionKey);
                }
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        Emit("finished", "");
        report?.Invoke($"完成：生成 {generated}，跳过 {skinSkipped + chromaSkipped}，失败 {failed}");
        return new Outcome(generated, skinSkipped + chromaSkipped, failed);
    }

    private static void Build(WorkItem item, string gamePath, string modTools, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string wadPath = Path.Combine(gamePath, "DATA", "FINAL", "Champions", item.WadName + ".wad.client");
        WadFile.Table table = WadFile.Read(wadPath);
        if (!table.ByHash.TryGetValue(item.BinHash, out WadFile.Entry chunk))
            throw new InvalidDataException("基座 WAD 里找不到皮肤定义");
        byte[] bin = Decompress(Extract(wadPath, chunk), chunk.Size);
        uint? oldKey2 = SkinPackKeys.FindLinkKey(bin);
        if (oldKey2 is null) throw new InvalidDataException("皮肤定义缺少特效表键");
        uint oldKey1 = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(item.ChampionDir, item.SkinNum));
        byte[] swapped = SkinPackKeys.SwapKeys(bin, oldKey1, item.NewKey1, oldKey2.Value, item.NewKey2, out _, out _);

        string temp = Path.Combine(Path.GetTempPath(), "skinpack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string project = Path.Combine(temp, "project");
            string rawDir = Path.Combine(project, "raw", "data", "characters", item.ChampionDir, "skins");
            Directory.CreateDirectory(rawDir);
            Directory.CreateDirectory(Path.Combine(project, "META"));
            File.WriteAllBytes(Path.Combine(rawDir, "skin0.bin"), swapped);
            File.WriteAllText(Path.Combine(project, "META", "info.json"),
                "{\"Name\":\"" + item.ChampionKey + " local\",\"Author\":\"local\",\"Version\":\"1.0\"}",
                new UTF8Encoding(false));
            string archive = Path.Combine(temp, "pack.zip");
            ZipFile.CreateFromDirectory(project, archive, CompressionLevel.Fastest, false);
            string output = Path.Combine(temp, "out");
            if (!RunModTools(modTools, ["import", archive, output, "--game:" + gamePath, "--noTFT"], token))
                throw new InvalidOperationException("mod-tools import 失败");
            string? produced = Directory.Exists(output)
                ? Directory.EnumerateFiles(output, "*.wad.client", SearchOption.AllDirectories).FirstOrDefault()
                : null;
            if (produced is null) throw new InvalidDataException("导入未生成 WAD");
            Directory.CreateDirectory(Path.GetDirectoryName(item.TargetPath)!);
            File.Copy(produced, item.TargetPath, true);
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static byte[] Extract(string wadPath, WadFile.Entry entry)
    {
        using var stream = new FileStream(wadPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var payload = new byte[entry.CompressedSize];
        stream.Position = entry.Offset;
        stream.ReadExactly(payload);
        return payload;
    }

    private static byte[] Decompress(byte[] payload, uint size)
    {
        var buffer = new byte[size];
        using var decompressor = new Decompressor();
        int written = decompressor.Unwrap(payload.AsSpan(), buffer.AsSpan());
        if (written != buffer.Length) throw new InvalidDataException("zstd 解压长度不符");
        return buffer;
    }

    private static bool RunModTools(string executable, IReadOnlyList<string> arguments, CancellationToken token)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        if (process is null) return false;
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        token.ThrowIfCancellationRequested();
        return process.ExitCode == 0;
    }

    /// <summary>从程序目录向上找 Tools\Cslol，兼容程序目录与仓库目录两种布局。</summary>
    private static string? FindTool(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 7 && directory is not null; depth++, directory = directory.Parent)
        {
            string direct = Path.Combine(directory.FullName, "Tools", "Cslol", fileName);
            if (File.Exists(direct)) return direct;
            string nested = Path.Combine(directory.FullName, "LOL-GameAssistant", "Tools", "Cslol", fileName);
            if (File.Exists(nested)) return nested;
        }
        return null;
    }

    private static string? FindManifest()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "FileSkinResources");
        if (!Directory.Exists(root)) return null;
        try { return Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories).FirstOrDefault(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
