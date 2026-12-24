using System.Diagnostics;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using ZstdSharp;

namespace LOL_GameAssistant.Infrastructure.Skins;

public static class PackAudit
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOL-GameAssistant", "Cslol");
    public static string Library => Path.Combine(Root, "verified-packs");
    const string Engine = "bin-2.rules-2";
    // Version the release decision separately: a visual regression does not invalidate the byte cache.
    const int ReviewRevision = 1;
    internal static string? VisualFailure(string version, string hero, string id, string sha) =>
        version == "16.24.847.876" && hero.Equals("Vayne", StringComparison.OrdinalIgnoreCase) &&
        id == "67011" && string.Equals(sha, "8A1C4E3A947093C4CB26AF3B3E99FB366A2FA9F5B1A30C10B8BE2EDA79E1DFE4", StringComparison.OrdinalIgnoreCase)
            ? "实机反馈：源计划薇恩开启 R 后座舱缺失（模型、普攻、QWE 正常），待复测"
            : null;

    internal static Result Review(string version, Result row) =>
        row.State == "offline" && VisualFailure(version, row.Hero, row.Id, row.Sha256) is string reason
            ? row with { State = "isolated", Reason = reason } : row;
    record Catalog(string Patch, Item[] Files);
    record Item(string ChampionKey, int ChampionId, JsonElement SkinId, int SkinNum, JsonElement ChromaId, string Kind)
    {
        public string Id => ChromaId.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? SkinId.ToString() : ChromaId.ToString();
        public int Slot => Kind == "skin" ? SkinNum : int.TryParse(Id, out int id) ? id - ChampionId * 1000 : -1;
    }
    public record Result(string Hero, string Id, string Kind, string State, string Reason, string[] Paths,
        string[] Added, string[] Missing, string Sha256, string SkinId);
    static ulong Hash(string path) => XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
    static string Sha(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        if (stream.Length < 1024 * 1024) return Convert.ToHexString(SHA256.HashData(stream));
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(512 * 1024);
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int read;
            while ((read = stream.Read(buffer)) > 0) sha.AppendData(buffer, 0, read);
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
    static void Save(string path, object data)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(data));
        File.Move(path + ".tmp", path, true);
    }
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }
    internal static byte[] Read(string path, WadFile.Entry e, bool importedArchive = false)
    {
        using var stream = File.OpenRead(path);
        Require(e.CompressedSize is > 0 and <= 33554432 && e.Size is > 0 and <= 33554432 &&
            (long)e.Offset + e.CompressedSize <= stream.Length, "WAD bounds");
        stream.Position = e.Offset;
        var data = new byte[e.CompressedSize];
        stream.ReadExactly(data);
        // Sunshine Builder 1.0 stores the first eight SHA-256 bytes on plain chunks.
        Require(XxHash3.HashToUInt64(data) == e.Checksum ||
            (importedArchive && (e.Type & 15) == 0 &&
             System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(data)) == e.Checksum),
            "WAD checksum: " + e.Hash.ToString("x16"));
        if ((e.Type & 15) == 0 && e.Size == data.Length) return data;
        Require((e.Type & 15) == 3, "Unsupported compression");
        using var decoder = new Decompressor();
        var raw = new byte[e.Size];
        Require(decoder.Unwrap(data.AsSpan(), raw.AsSpan()) == raw.Length, "Decoded size");
        return raw;
    }
    internal static uint[] Inspect(byte[] raw, HashSet<ulong> available)
    {
        using var b = new BinaryReader(new MemoryStream(raw));
        Require(b.ReadUInt32() == 0x504f5250 && b.ReadUInt32() is 2 or 3, "Unsupported PROP");
        int links = b.ReadInt32();
        Require(links is >= 0 and < 65536, "PROP links");
        for (int i = 0; i < links; i++)
        {
            string link = Encoding.UTF8.GetString(b.ReadBytes(b.ReadUInt16()));
            Require(available.Contains(Hash(link)), "Missing dependency: " + link);
        }
        int count = b.ReadInt32();
        Require(count is > 0 and < 65536, "PROP entries");
        b.BaseStream.Seek(4L * count, SeekOrigin.Current);
        var keys = new uint[count];
        for (int i = 0; i < count; i++)
        {
            uint size = b.ReadUInt32();
            long end = b.BaseStream.Position + size;
            Require(size >= 6 && end <= raw.Length, "PROP entry bounds");
            keys[i] = b.ReadUInt32();
            b.BaseStream.Position = end;
        }
        Require(b.BaseStream.Position == raw.Length, "PROP trailing data");
        return keys;
    }
    // The caller validates the PROP envelope with Inspect before reading its link table.
    static IEnumerable<string> Dependencies(byte[] definition)
    {
        using var reader = new BinaryReader(new MemoryStream(definition));
        reader.BaseStream.Position = 8;
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
            yield return Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16()));
    }

    internal static bool LinksTo(byte[] definition, string path) =>
        Dependencies(definition).Contains(path, StringComparer.OrdinalIgnoreCase);

    internal static byte[] LinkResolver(byte[] form, string path, HashSet<ulong> available)
    {
        var keys = Inspect(form, available);
        Require(!LinksTo(form, path), "Duplicate resolver link");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(form, 0, 8);
        writer.Write(Dependencies(form).Count() + 1);
        byte[] link = Encoding.UTF8.GetBytes(path);
        writer.Write(checked((ushort)link.Length));
        writer.Write(link);
        writer.Write(form, 12, form.Length - 12);
        var result = stream.ToArray();
        Require(Inspect(result, available).SequenceEqual(keys) && LinksTo(result, path), "Invalid resolver dependency");
        return result;
    }

    internal static bool RetiredHash(string path, HashSet<ulong> available) =>
        path.Length == 16 && path.All(char.IsAsciiHexDigit) &&
        !available.Contains(Convert.ToUInt64(path, 16));

    static void Tool(string exe, string log, CancellationToken token, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var reg = token.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        if (!p.WaitForExit(120000)) { p.Kill(true); p.WaitForExit(); }
        File.AppendAllText(log, JsonSerializer.Serialize(new { exe, args, code = p.ExitCode, stdout = stdout.Result, stderr = stderr.Result }) + "\n");
        token.ThrowIfCancellationRequested();
        if (p.ExitCode != 0) throw new IOException(args[0] + ": " + stderr.Result + stdout.Result);
    }

    internal static void ImportWithFallback<T>(List<T> jobs, Action<List<T>> import,
        Action<T, Exception?> complete, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            import(jobs);
        }
        catch (IOException) when (jobs.Count > 1 && !token.IsCancellationRequested)
        {
            // Only split a failed batch. A single bad package must not discard the other heroes.
            int split = jobs.Count / 2;
            ImportWithFallback(jobs[..split], import, complete, token);
            ImportWithFallback(jobs[split..], import, complete, token);
            return;
        }
        catch (Exception error)
        {
            foreach (var job in jobs) complete(job, error);
            return;
        }
        foreach (var job in jobs) complete(job, null);
    }

    // One pending request per champion: the same destination path must never occur twice
    // in an import. A failed batch is split until the offending item is isolated.
    private sealed class ImportQueue : IDisposable
    {
        private sealed record Job(string Wad, Dictionary<string, byte[]> Files, string Destination,
            TaskCompletionSource Completion);
        private readonly System.Collections.Concurrent.BlockingCollection<Job> _queue = new();
        private readonly Task[] _workers;

        public ImportQueue(string run, string exe, int parallelism, CancellationToken token)
        {
            _workers = Enumerable.Range(0, parallelism >= 8 ? 2 : 1).Select(index =>
                Task.Factory.StartNew(() => Consume(run, exe, index, token), CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        }

        public void Import(string wad, Dictionary<string, byte[]> files, string destination, CancellationToken token)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(new Job(wad, files, destination, completion), token);
            completion.Task.GetAwaiter().GetResult();
        }

        private void Consume(string run, string exe, int index, CancellationToken token)
        {
            string log = Path.Combine(run, $"imports-{index}.jsonl");
            foreach (var first in _queue.GetConsumingEnumerable())
            {
                var jobs = new List<Job> { first };
                long bytes = first.Files.Values.Sum(x => (long)x.Length);
                long deadline = Environment.TickCount64 + 5;
                while (jobs.Count < 16 && bytes < 32L * 1024 * 1024 &&
                    _queue.TryTake(out var next, (int)Math.Max(0, deadline - Environment.TickCount64)))
                {
                    jobs.Add(next);
                    bytes += next.Files.Values.Sum(x => (long)x.Length);
                }
                ImportWithFallback(jobs, ProcessBatch, static (job, error) =>
                {
                    if (error == null) job.Completion.TrySetResult();
                    else job.Completion.TrySetException(error);
                }, token);
            }

            void ProcessBatch(List<Job> batch)
            {
                string scratch = Path.Combine(run, "batch-" + Guid.NewGuid().ToString("N"));
                try
                {
                    token.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(scratch);
                    string zip = Path.Combine(scratch, "pack.zip");
                    string mod = Path.Combine(scratch, "mod");
                    using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                    {
                        foreach (var job in batch)
                        foreach (var (key, data) in job.Files)
                        {
                            string path = batch.Count == 1 ? "RAW/" + key : $"WAD/{job.Wad}/{key}";
                            using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
                            stream.Write(data);
                        }
                        using var meta = archive.CreateEntry("META/info.json").Open();
                        JsonSerializer.Serialize(meta, new { Name = "Local", Author = "Local", Version = "1" });
                    }
                    Tool(exe, log, token, "import", zip, mod, "--noTFT");
                    foreach (var job in batch)
                    {
                        string source = Path.Combine(mod, "WAD", batch.Count == 1 ? "_RAW.wad.client" : job.Wad);
                        File.Move(source, job.Destination, true);
                    }
                }
                finally
                {
                    if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
                }
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            Task.WaitAll(_workers);
            _queue.Dispose();
        }
    }

    // A complete release is immutable. Never merge an interrupted build with the legacy directory.
    record Selection(string? Current, string? Previous);
    static Selection State(string root)
    {
        string file = Path.Combine(root, "selection.json");
        if (!File.Exists(file)) return new(null, null);
        return JsonSerializer.Deserialize<Selection>(File.ReadAllText(file))
            ?? throw new InvalidDataException("资源版本记录为空，请重新生成资源");
    }
    public static string? Selected(string work)
    {
        string library = Path.Combine(work, "verified-packs");
        return ResolveRelease(library, State(library).Current);
    }
    private static string? ResolveRelease(string library, string? id)
    {
        if (id is null) return null;
        Require(DateTime.TryParseExact(id, "yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _), "Invalid library pointer");
        string dir = Path.Combine(library, id);
        Require(File.Exists(Path.Combine(dir, "ready.json")), "资源库不完整，请恢复上一版本");
        return dir;
    }
    public static void Rollback() => Restore(Library);
    internal static void Restore(string library)
    {
        Require(Directory.Exists(library), "没有可恢复的版本");
        using var gate = File.Open(Path.Combine(library, "build.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var state = State(library);
        Require(state.Current != null || state.Previous != null, "没有可恢复的版本");
        // Previous 为空代表回到原始资源。已发布版本须先确认完整，再切换指针。
        ResolveRelease(library, state.Previous);
        Save(Path.Combine(library, "selection.json"), new Selection(state.Previous, state.Current));
    }
    public static string Resolve(string dir, string game, string hero, string id, string parent)
    {
        Require(hero.Length > 0 && hero.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && int.TryParse(id, out int slot) &&
            slot > 0 && id == slot.ToString(), "无有效编号，已隔离");
        using var version = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "version.json")));
        Require(version.RootElement.GetProperty("version").GetString() == FileVersionInfo.GetVersionInfo(Path.Combine(game, "League of Legends.exe")).FileVersion,
            "游戏已更新，请重新生成资源");
        string folder = Path.Combine(dir, hero);
        var entry = JsonSerializer.Deserialize<Result[]>(File.ReadAllText(Path.Combine(folder, "report.json")))!
            .FirstOrDefault(x => x.Id == id && x.SkinId == parent && x.State is "offline" or "tested");
        Require(entry != null, "该条目未通过离线检查，已隔离");
        string wad = hero + ".wad.client";
        string file = Path.Combine(folder, id, wad);
        Require(Sha(file) == entry!.Sha256, "本地包校验失败，请重新生成");
        if (VisualFailure(version.RootElement.GetProperty("version").GetString()!, hero, id, entry.Sha256) is string failure)
            throw new InvalidDataException(failure);
        using var relations = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "relations.json")));
        Require(Sha(Path.Combine(game, "DATA", "FINAL", "Champions", wad)) == relations.RootElement.GetProperty("sha").GetString(),
            "英雄源文件已更新，请重新生成");
        return file;
    }

    internal record Live(int Parent, string Name, string? Color, int? TierOf = null);

    internal static Dictionary<int, Live> ParseLive(JsonElement root)
    {
        var items = new Dictionary<int, Live>();
        var tiers = new Dictionary<int, Live>();
        foreach (var pair in root.EnumerateObject())
        {
            var obj = pair.Value;
            int id = obj.GetProperty("id").GetInt32();
            string label = obj.GetProperty("name").GetString()!;
            items[id] = new(id, label, null);
            if (obj.TryGetProperty("chromas", out var colors) && colors.ValueKind == JsonValueKind.Array)
                foreach (var c in colors.EnumerateArray())
                    items[c.GetProperty("id").GetInt32()] = new(id, label, c.GetProperty("name").GetString());
            if (!obj.TryGetProperty("questSkinInfo", out var quest) || quest.ValueKind != JsonValueKind.Object ||
                !quest.TryGetProperty("tiers", out var stages) || stages.ValueKind != JsonValueKind.Array) continue;
            foreach (var stage in stages.EnumerateArray())
            {
                int number = stage.GetProperty("id").GetInt32();
                if (number == id || number / 1000 != id / 1000 || number % 1000 <= 0 ||
                    stage.GetProperty("stage").GetInt32() <= 1) continue;
                string? name = stage.GetProperty("name").GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                Require(tiers.TryAdd(number, new(number, name, null, id)), "Conflicting quest tier ID: " + number);
            }
        }
        // Never replace an independent current skin or chroma with a legacy stage.
        foreach (var pair in tiers) items.TryAdd(pair.Key, pair.Value);
        return items;
    }

    static Dictionary<int, Live> ReadCatalog(string game)
    {
        var items = new Dictionary<int, Live>();
        string plugins = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(game))!,
            "LeagueClient", "Plugins", "rcp-be-lol-game-data");
        foreach (string file in Directory.EnumerateFiles(plugins, "default-assets*.wad"))
        {
            var table = WadFile.Read(file);
            if (!table.ByHash.TryGetValue(Hash("plugins/rcp-be-lol-game-data/global/default/v1/skins.json"), out var entry)) continue;
            using var doc = JsonDocument.Parse(Read(file, entry));
            items = ParseLive(doc.RootElement);
            break;
        }
        Require(items.Count > 0, "未找到客户端皮肤索引，已保留旧库");
        return items;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string newPath, string existingPath, IntPtr security);

    // Published WADs are immutable. Replace cache names rather than overwriting shared bytes.
    internal static void Materialize(string cached, string output)
    {
        if (!OperatingSystem.IsWindows() || !CreateHardLinkW(output, cached, IntPtr.Zero))
            File.Copy(cached, output);
    }

    internal static void SaveCache(string imported, string cached)
    {
        string temp = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(imported, temp);
            File.Move(temp, cached, true);
        }
        finally { File.Delete(temp); }
    }

    internal static IEnumerable<DirectoryInfo> PlainFolders(string root)
    {
        var parent = new DirectoryInfo(root);
        if (!parent.Exists) yield break;
        RejectLink(parent);
        foreach (var dir in parent.EnumerateDirectories())
        {
            RejectLink(dir);
            yield return dir;
        }
    }

    internal static void RejectLink(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("皮肤资源路径含链接，已停止清理：" + entry.FullName);
    }

    internal static IEnumerable<string> PackFiles(string root, CancellationToken token)
    {
        foreach (var hero in PlainFolders(root))
        {
            if (hero.Name.Length > 64 || !hero.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) continue;
            foreach (var slot in PlainFolders(hero.FullName))
            {
                token.ThrowIfCancellationRequested();
                if (!slot.Name.All(char.IsAsciiDigit)) continue;
                var pack = new FileInfo(Path.Combine(slot.FullName, hero.Name + ".wad.client"));
                if (!pack.Exists) continue;
                RejectLink(pack);
                yield return pack.FullName;
            }
        }
    }

    internal static bool IsVersion(string id) => DateTime.TryParseExact(id, "yyyyMMdd-HHmmss-fff",
        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _);

    internal static void DeletePacks(IEnumerable<string> files, Action<int>? completed = null)
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] paths = files.ToArray();
        foreach (string path in paths) folders.Add(Path.GetDirectoryName(path)!);
        Parallel.ForEach(paths, options, path =>
        {
            File.Delete(path);
            completed?.Invoke(1);
        });
        Parallel.ForEach(folders, options, folder =>
        {
            try { Directory.Delete(folder, recursive: false); }
            catch (IOException) { /* Never recursively remove notes or unrelated files. */ }
            completed?.Invoke(1);
        });
    }

    internal static void TrimVersions(string library, Action<string> report)
    {
        var keep = State(library);
        if (keep.Current == null || !IsVersion(keep.Current) ||
            !File.Exists(Path.Combine(library, keep.Current, "ready.json"))) return;
        foreach (var dir in PlainFolders(library))
        {
            if (!IsVersion(dir.Name) || dir.Name == keep.Current || dir.Name == keep.Previous) continue;
            string ready = Path.Combine(dir.FullName, "ready.json");
            if (!File.Exists(ready) || !File.Exists(Path.Combine(dir.FullName, "version.json"))) continue;
            RejectLink(new FileInfo(ready));
            report("清理旧版皮肤包：" + dir.Name);
            var files = PackFiles(dir.FullName, CancellationToken.None).ToArray();
            DeletePacks(files);
            File.Delete(ready);
        }
    }

    // Fast path is opt-in per published version. No version pointer is changed on a hit.
    private sealed record ReleaseProof(string Inputs, Dictionary<string, string> Checksums);

    internal static bool MatchesRelease(string root, string inputs, CancellationToken token)
    {
        string path = Path.Combine(root, "proof.json");
        if (!File.Exists(path)) return false;
        try
        {
            var proof = JsonSerializer.Deserialize<ReleaseProof>(File.ReadAllText(path));
            if (proof?.Inputs != inputs || proof.Checksums == null || !proof.Checksums.ContainsKey("catalog.json")
                || !proof.Checksums.ContainsKey("report.json") || !proof.Checksums.ContainsKey("ready.json")) return false;
            return proof.Checksums.AsParallel().WithDegreeOfParallelism(4).WithCancellation(token).All(pair =>
            {
                if (Path.IsPathRooted(pair.Key) || pair.Key.Split('/', '\\').Any(x => x is "" or "." or "..")) return false;
                string file = Path.Combine(root, pair.Key);
                return File.Exists(file) && Sha(file) == pair.Value;
            });
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException ||
            e is AggregateException errors && errors.Flatten().InnerExceptions.All(x => x is IOException or UnauthorizedAccessException))
        {
            return false;
        }
    }

    public static string Run(string game, Action<string> report, Action<int, int>? progress, CancellationToken token,
        bool force = false, string? hero = null, Action<SkinPackGenerationProgress>? details = null, bool publish = false, string? rebuildChampion = null, int parallelism = 0)
    {
        Directory.CreateDirectory(Library);
        using var gate = File.Open(Path.Combine(Library, "build.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        string resources = Path.Combine(Path.GetDirectoryName(Root)!, "FileSkinResources");
        string pointer = Path.Combine(resources, "current.txt");
        string active = File.Exists(pointer) && Guid.TryParseExact(File.ReadAllText(pointer).Trim(), "N", out var id)
            ? Path.Combine(resources, id.ToString("N")) : AppContext.BaseDirectory;
        string manifest = Path.Combine(active, "Data", "Skins", "manifest.json");
        string tools = Path.Combine(active, "Tools", "Cslol");
        string exe = Path.Combine(tools, "mod-tools.exe");
        string hashes = Path.Combine(tools, "hashes.game.txt");
        var missing = new[] { manifest, exe, hashes }.Where(path => !File.Exists(path)).Select(Path.GetFileName).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"基础资源缺少 {string.Join("、", missing)}。请先在下载中心安装或重新导入游戏外换肤基础资源，再生成皮肤包。现有皮肤包未修改。");
        string version = FileVersionInfo.GetVersionInfo(Path.Combine(game, "League of Legends.exe")).FileVersion!;
        var catalog = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(manifest), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var live = ReadCatalog(game);
        var heroes = catalog.Files.GroupBy(i => i.ChampionId).ToDictionary(g => g.Key, g => g.First().ChampionKey);
        // A tier can appear twice in the archive: as a skin and as its parent's form.
        // Keep one canonical job, using the client tier ID as the independent skin slot.
        var indexedSkins = catalog.Files.Where(x => x.Kind == "skin").Select(x => (x.ChampionKey, x.Id)).ToHashSet();
        var normalized = new List<Item>();
        foreach (var item in catalog.Files)
        {
            if (item.Kind == "form" && int.TryParse(item.Id, out int number) && item.Id == number.ToString() &&
                live.TryGetValue(number, out var tier) && tier.TierOf is int parent &&
                parent.ToString() == item.SkinId.ToString() && number / 1000 == item.ChampionId)
            {
                if (indexedSkins.Add((item.ChampionKey, item.Id)))
                    normalized.Add(item with { Kind = "skin", SkinId = JsonSerializer.SerializeToElement(number),
                        SkinNum = number % 1000, ChromaId = default });
            }
            else normalized.Add(item);
        }
        catalog = catalog with { Files = normalized.ToArray() };
        var known = catalog.Files.Select(x => x.Id).ToHashSet();
        var additions = live.Where(x => heroes.ContainsKey(x.Value.Parent / 1000) && !known.Contains(x.Key.ToString()))
            .Select(x => new Item(heroes[x.Value.Parent / 1000], x.Value.Parent / 1000, JsonSerializer.SerializeToElement(x.Value.Parent),
                x.Value.Parent % 1000, JsonSerializer.SerializeToElement(x.Value.Color == null ? null : x.Key.ToString()),
                x.Value.Color == null ? "skin" : "chroma")).ToArray();
        catalog = catalog with { Files = [.. catalog.Files, .. additions] };
        string history = Path.Combine(Root, "history-paths.json");
        var historical = File.Exists(history) ? JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(history))! : [];
        report("正在索引当前版本和游戏资源…");
        string manifestSha = Sha(manifest), toolsSha = Sha(exe), hashesSha = Sha(hashes);
        string signature = Engine + version + manifestSha + toolsSha + hashesSha + (File.Exists(history) ? Sha(history) : "");
        string final = Path.Combine(game, "DATA", "FINAL");
        string champions = Path.Combine(final, "Champions");
        var roles = new Dictionary<ulong, string>();
        string roleCache = Path.Combine(Library, "roles-" + hashesSha + ".json");
        if (File.Exists(roleCache))
        {
            try { roles = JsonSerializer.Deserialize<Dictionary<ulong, string>>(File.ReadAllText(roleCache)) ?? []; }
            catch (JsonException) { roles = []; }
        }
        if (roles.Any(pair => string.IsNullOrWhiteSpace(pair.Value) ||
            Hash($"data/characters/{pair.Value}/skins/skin0.bin") != pair.Key)) roles.Clear();
        if (roles.Count == 0)
        {
            foreach (string line in File.ReadLines(hashes))
            {
                if (line.Length <= 17 || !line.EndsWith("/skins/skin0.bin", StringComparison.Ordinal)
                    || !line.AsSpan(17).StartsWith("data/characters/")) continue;
                roles[Convert.ToUInt64(line[..16], 16)] = line.Split('/')[2];
            }
            Save(roleCache, roles);
        }
        var available = new HashSet<ulong>();
        using var tables = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in Directory.EnumerateFiles(final, "*.wad.client", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (new FileInfo(f).Length <= 272 || Path.GetFileName(f).Contains('_')) continue;
            var table = WadFile.Read(f);
            tables.AppendData(table.Raw);
            available.UnionWith(table.ByHash.Keys);
        }
        var groups = catalog.Files.GroupBy(x => x.ChampionKey).Where(g => hero == null || g.Key.Equals(hero, StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(groups.Length > 0, "No champions");
        Require(groups.All(g => g.Key.Length is > 0 and <= 64 && g.Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            && groups.Select(g => g.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == groups.Length, "Invalid champion");
        int workers = Math.Min(groups.Length, Math.Clamp(parallelism <= 0 ? Environment.ProcessorCount : parallelism, 1, 16));
        string? inputs = null;
        var sources = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        if (publish && hero == null)
        {
            report("正在检查当前版本和英雄源文件…");
            Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, workers), CancellationToken = token },
                g => sources[g.Key] = Sha(Path.Combine(champions, g.Key + ".wad.client")));
            inputs = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                signature, rules = 5, review = ReviewRevision, live, tableHash = Convert.ToHexString(tables.GetHashAndReset()),
                sources = sources.OrderBy(x => x.Key, StringComparer.Ordinal)
            })));
            string? current = State(Library).Current;
            if (!force && rebuildChampion == null && current != null && IsVersion(current))
            {
                string existing = Path.Combine(Library, current);
                if (MatchesRelease(existing, inputs, token))
                {
                    var hits = JsonSerializer.Deserialize<Result[]>(File.ReadAllText(Path.Combine(existing, "report.json")))!;
                    int skins = hits.Count(x => x.Kind == "skin"), normal = hits.Count(x => x.Kind == "skin" && x.State == "offline");
                    int colors = hits.Count(x => x.Kind != "skin" && x.State == "offline");
                    progress?.Invoke(hits.Length, hits.Length);
                    details?.Invoke(new SkinPackGenerationProgress
                    {
                        OutputDirectory = existing, Stage = "cached", ChampionsCompleted = groups.Length, ChampionsTotal = groups.Length,
                        SkinTotal = skins, SkinExisting = normal, SkinSkipped = skins - normal,
                        Native = hits.Count(x => x.State == "native"), Aliases = hits.Count(x => x.State == "alias"),
                        Variants = hits.Count(x => x.State == "variant"),
                        ChromaTotal = hits.Length - skins, ChromaExisting = colors, ChromaSkipped = hits.Length - skins - colors
                    });
                    report($"版本及文件校验通过，直接复用 {normal + colors} 个包");
                    return existing;
                }
            }
        }
        string run = Path.Combine(Library, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(run);
        File.Copy(manifest, Path.Combine(run, "manifest.json"));
        Save(Path.Combine(run, "version.json"), new { version, catalog.Patch, Engine, review = ReviewRevision, sharedFxRules = 4, manifestSha, toolsSha });
        Save(Path.Combine(run, "new.json"), additions);
        using var imports = new ImportQueue(run, exe, workers, token);
        using var overlaySlots = new SemaphoreSlim(Math.Min(workers, 3));
        // Long-running champions start first; dynamic partitioning avoids a serial tail.
        var work = System.Collections.Concurrent.Partitioner.Create(groups.OrderByDescending(g => g.Count()),
            System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering);
        var results = new List<Result>();
        int total = groups.Sum(g => g.Count());
        var sync = new object();
        int done = 0;
        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token }, group =>
        {
            string name = group.Key, h = name.ToLowerInvariant();
            string directory = Directory.CreateDirectory(Path.Combine(run, name)).FullName;
            string log = Path.Combine(directory, "commands.jsonl");
            string wad = name + ".wad.client";
            string source = Path.Combine(champions, wad);
            string tmp = Path.Combine(directory, "scratch");
            string overlay = Path.Combine(tmp, "overlay");
            var rows = new List<Result>();

            try
            {
                string sha = sources.TryGetValue(name, out var digest) ? digest : Sha(source);
                string rule = name == "Swain" ? "shared-fx-v4" : name is "Caitlyn" or "Lulu" ? "shared-fx-v2" : name is "Jhin" or "Senna" or "Milio" or "Ivern" or "Aphelios" or "Mel" ? "shared-fx-v1" : "";
                string cache = Path.Combine(Library, "cache", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature + sha + name + rule))));
                Directory.CreateDirectory(cache);
                var table = WadFile.Read(source);
                var all = table.ByHash;
                var actors = all.Keys.Where(roles.ContainsKey).Select(x => roles[x]).ToHashSet();
                actors.Add(h);
                foreach (var pair in historical.Where(k => k.Key.StartsWith(name + ":", StringComparison.Ordinal)))
                    foreach (string path in pair.Value.Where(x => x.StartsWith("data/characters/")))
                        if (all.ContainsKey(Hash($"data/characters/{path.Split('/')[2]}/skins/skin0.bin"))) actors.Add(path.Split('/')[2]);
                string PathOf(string role, string part, int n) => $"data/characters/{role}/{part}/skin{n}.bin";
                var extra = Enumerable.Range(1, 999).Where(n => all.ContainsKey(Hash(PathOf(h, "skins", n))) && !group.Any(i => i.Slot == n)).ToArray();
                Save(Path.Combine(directory, "relations.json"), new { sha, actors, unindexedSlots = extra });
                // Small companion definitions may share their resolver with another linked PROP.
                var linkedKeys = new Dictionary<ulong, uint[]>();
                bool HasResolver(byte[] definition, uint key)
                {
                    using var reader = new BinaryReader(new MemoryStream(definition));
                    reader.BaseStream.Position = 8;
                    int count = reader.ReadInt32(); // Inspect() already checked the bounds.
                    for (int index = 0; index < count; index++)
                    {
                        ulong dep = Hash(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16())));
                        if (!all.TryGetValue(dep, out var e)) continue;
                        if (!linkedKeys.TryGetValue(dep, out var ids))
                            linkedKeys[dep] = ids = Inspect(Read(source, e), available);
                        if (ids.Contains(key)) return true;
                    }
                    return false;
                }
                byte[] LinkSharedSwainResolver(byte[] raw, byte[] mapped, uint[] keys, uint b, uint link)
                {
                    string ownerPath = PathOf(h, "skins", 1);
                    Require(all.TryGetValue(Hash(ownerPath), out var ownerEntry), "Missing resolver owner");
                    var owner = Read(source, ownerEntry);
                    var ownerKeys = Inspect(owner, available);
                    var mappedKeys = Inspect(mapped, available);
                    Require(SkinPackKeys.FindLinkKey(owner) == link &&
                        ownerKeys.Count(k => k == link) == 1 &&
                        ownerKeys.Contains(SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(h, 1))) &&
                        !ownerKeys.Intersect(keys.Append(b).Concat(mappedKeys)).Any(),
                        "Conflicting form resolver owner");
                    var seen = new HashSet<ulong> { Hash(ownerPath) };
                    var pending = new Stack<string>(Dependencies(owner));
                    while (pending.TryPop(out var dependency))
                    {
                        ulong dep = Hash(dependency);
                        if (!seen.Add(dep)) continue;
                        Require(seen.Count <= 512 && !dependency.EndsWith("/skins/skin0.bin", StringComparison.OrdinalIgnoreCase)
                            && all.ContainsKey(dep), "Unsafe resolver dependency: " + dependency);
                        var data = Read(source, all[dep]);
                        Require(!Inspect(data, available).Contains(link), "Ambiguous resolver dependency");
                        foreach (var child in Dependencies(data)) pending.Push(child);
                    }
                    return LinkResolver(raw, ownerPath, available);
                }

                var bases = new Dictionary<string, byte[]>();
                var baseRecords = new Dictionary<string, uint[]>();
                var actorList = actors.OrderByDescending(x => x == h).ToArray();
                foreach (var item in group)
                {
                    token.ThrowIfCancellationRequested();
                    var files = new Dictionary<string, byte[]>();
                    string[] old = historical.GetValueOrDefault(name + ":" + item.Id) ?? [];
                    Result Row(string state, string reason, string digest = "") => new(name, item.Id, item.Kind, state, reason,
                        files.Keys.ToArray(), old.Length == 0 ? [] : files.Keys.Except(old).ToArray(), old.Except(files.Keys).ToArray(), digest, item.SkinId.ToString());
                    try
                    {
                        if (item.Kind == "skin" && item.Slot == 0 && item.Id == (item.ChampionId * 1000).ToString())
                        {
                            rows.Add(Row("native", "原生默认，无需覆盖"));
                            continue;
                        }
                        if (item.Kind == "form" || (item.Kind == "chroma" && item.Id.StartsWith("variant-", StringComparison.Ordinal)))
                        {
                            rows.Add(Row("variant", "旧版形态无独立映射，未生成"));
                            continue;
                        }
                        Require(item.Kind is "skin" or "chroma", "Unknown item kind");
                        Require(int.TryParse(item.Id, out int numeric) && item.Id == numeric.ToString() && item.Slot is > 0 and < 1000 &&
                            numeric == item.ChampionId * 1000 + item.Slot, "Unknown slot");
                        if (item.Kind == "skin" && live.TryGetValue(numeric, out var color) && color.Color != null &&
                            group.Any(x => x.Kind == "chroma" && x.Id == item.Id && x.SkinId.ToString() == color.Parent.ToString()))
                        {
                            rows.Add(Row("alias", $"当前为炫彩，见父皮肤 {color.Parent} 下同编号记录"));
                            continue;
                        }
                        Require(live.TryGetValue(numeric, out var liveItem) && liveItem.Parent.ToString() == item.SkinId.ToString() &&
                            (liveItem.Color == null) == (item.Kind == "skin"), "No matching current client parent");
                        Require(group.Count(x => x.Id == item.Id && x.Kind == item.Kind && x.SkinId.ToString() == item.SkinId.ToString()) == 1, "Conflicting catalog IDs");
                        Require(all.ContainsKey(Hash(PathOf(h, "skins", item.SkinNum))), "Base skin missing");
                        int n = item.Slot;
                        Require(all.ContainsKey(Hash(PathOf(h, "skins", n))), "Source slot missing");
                        void RecordVerified(string verifiedFile, string digest, bool reused)
                        {
                            var reviewed = Review(version, Row("offline", reused ? "cached" : "", digest));
                            string root = reviewed.State == "isolated" ? Path.Combine(run, "quarantine", name) : directory;
                            string folder = Directory.CreateDirectory(Path.Combine(root, item.Id)).FullName;
                            Materialize(verifiedFile, Path.Combine(folder, wad));
                            rows.Add(reviewed);
                        }
                        string cached = Path.Combine(cache, item.Id + ".wad.client");
                        string record = cached + ".json";
                        foreach (string actor in actorList)
                            foreach (string part in new[] { "skins", "animations" })
                            {
                                string from = PathOf(actor, part, n), to = PathOf(actor, part, 0);
                                if (!all.TryGetValue(Hash(from), out var entry)) continue;
                                if (!all.ContainsKey(Hash(to)))
                                {
                                    // Companions can share the hero's default animation but directly
                                    // load a dedicated animation in this skin. Keep that dependency intact.
                                    Require(actor != h && part == "animations" &&
                                        files.TryGetValue(PathOf(actor, "skins", 0), out var definition) &&
                                        LinksTo(definition, from) && Inspect(Read(source, entry), available).Length == 1,
                                        "Missing destination: " + to);
                                    continue;
                                }
                                var raw = Read(source, entry);
                                if (!bases.TryGetValue(to, out var original)) bases[to] = original = Read(source, all[Hash(to)]);
                                var keys = Inspect(raw, available);
                                if (!baseRecords.TryGetValue(to, out var baseKeys)) baseRecords[to] = baseKeys = Inspect(original, available);
                                if (part == "skins")
                                {
                                    uint a = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(actor, n)), b = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(actor, 0));
                                    uint link = SkinPackKeys.FindLinkKey(raw) ?? 0, target = SkinPackKeys.FindLinkKey(original) ?? 0;
                                    if (actor != h && keys.SequenceEqual([a]) && baseKeys.SequenceEqual([b])
                                        && SkinPackKeys.FindLinkKey(raw) == null && SkinPackKeys.FindLinkKey(original) == null)
                                    {
                                        // Single-record companion without an FX resolver: record key and self-reference.
                                        raw = SkinPackKeys.SwapKeys(raw, a, b, a, b, out int hits, out _);
                                        Require(hits == 2 && Inspect(raw, available).SequenceEqual([b]), "Companion key mismatch");
                                        files.Add(to, raw);
                                        continue;
                                    }
                                    Require(keys.Contains(a) && baseKeys.Contains(b) && link != 0 && target != 0, "Missing skin/FX keys: " + from);
                                    // A transformed character may refer to the hero's own resolver. Require both ends.
                                    if (h == "swain" && actor == "swaindemonform")
                                    {
                                        var main = Read(source, all[Hash(PathOf(h, "skins", n))]);
                                        var mapped = files[PathOf(h, "skins", 0)];
                                        Require(SkinPackKeys.FindLinkKey(mapped) == target && Inspect(mapped, available).Contains(target),
                                            "Unresolved default hero FX: " + from);
                                        if (SkinPackKeys.FindLinkKey(main) == link && Inspect(main, available).Contains(link))
                                            Require(!keys.Contains(link), "Ambiguous shared hero FX: " + from);
                                        else
                                        {
                                            // Swain stages 2/3 share the resolver owned by skin 1.
                                            // Link the original definition only if both sources agree on
                                            // ownership and its dependency graph cannot reach our overlays.
                                            if (n is 2 or 3 && !keys.Contains(link) && !HasResolver(raw, link))
                                            {
                                                raw = LinkSharedSwainResolver(raw, mapped, keys, b, link);
                                            }
                                            // A form-specific resolver must not shadow the main hero's key.
                                            Require((keys.Contains(link) || HasResolver(raw, link)) && !Inspect(mapped, available).Contains(link),
                                                "Unresolved form FX: " + from);
                                            target = link;
                                        }
                                    }
                                    else
                                    {
                                        Require(baseKeys.Contains(target) || HasResolver(original, target), "Missing base FX: " + to);
                                        if (!keys.Contains(link))
                                        {
                                            Require(HasResolver(raw, link), "Unresolved external FX: " + from);
                                            // An unchanged dependency still defines its own key, not the default skin's.
                                            target = link;
                                        }
                                    }
                                    raw = SkinPackKeys.SwapKeys(raw, a, b, link, target, out int first, out int second);
                                    Require(first > 0 && second > 0 && Inspect(raw, available).Contains(b) && SkinPackKeys.FindLinkKey(raw) == target, "Key check");
                                }
                                else
                                {
                                    Require(keys.Length == 1 && baseKeys.Length == 1, "Complex animation: " + from);
                                    raw = SkinPackKeys.SwapKeys(raw, keys[0], baseKeys[0], keys[0], baseKeys[0], out _, out _);
                                    Require(Inspect(raw, available)[0] == baseKeys[0], "Animation key");
                                }
                                files.Add(to, raw);
                            }
                        // Legacy archives also list synthetic destinations as bare hashes.
                        // Preserve the diff, but only require destinations that still exist.
                        Require(old.Except(files.Keys).All(path => RetiredHash(path, available)), "Historical paths missing");
                        if (!force && !name.Equals(rebuildChampion, StringComparison.OrdinalIgnoreCase) && File.Exists(record) && File.Exists(cached) &&
                            JsonSerializer.Deserialize<Result>(File.ReadAllText(record)) is { State: "offline" } hit && hit.Hero == name && hit.Id == item.Id && hit.SkinId == item.SkinId.ToString() && hit.Kind == item.Kind && Sha(cached) == hit.Sha256)
                        {
                            Verify(cached, true);
                            RecordVerified(cached, hit.Sha256, true);
                            continue;
                        }
                        string installed = Path.Combine(tmp, "installed");
                        string mod = Path.Combine(installed, "mod_0");
                        string imported = Path.Combine(mod, "WAD", wad);
                        if (!Directory.Exists(mod))
                        {
                            Directory.CreateDirectory(Path.Combine(mod, "WAD"));
                            Directory.CreateDirectory(Path.Combine(mod, "META"));
                            Save(Path.Combine(mod, "META", "info.json"), new { Name = name, Author = "Local", Version = "1" });
                        }
                        imports.Import(wad, files, imported, token);
                        void Verify(string file, bool standalone)
                        {
                            var t = WadFile.Read(file);
                            Require(!standalone || t.Count == files.Count, "Unexpected WAD count");
                            foreach (var (key, data) in files)
                                Require(t.ByHash.TryGetValue(Hash(key), out var chunk) && Read(file, chunk).AsSpan().SequenceEqual(data), "Roundtrip: " + key);
                        }
                        Verify(imported, true);
                        string merged = Path.Combine(overlay, "DATA", "FINAL", "Champions", wad);
                        if (!File.Exists(merged))
                        {
                            overlaySlots.Wait(token);
                            try { Tool(exe, log, token, "mkoverlay", installed, overlay, "--game:" + game, "--mods:mod_0", "--ignoreConflict"); }
                            finally { overlaySlots.Release(); }
                        }
                        else
                            Require(WadPatcher.Apply(merged, WadPatcher.ReadChunks(imported)).Ok, "Overlay merge");
                        Verify(merged, false);
                        var result = Row("offline", "", Sha(imported));
                        SaveCache(imported, cached);
                        Save(record, result);
                        RecordVerified(cached, result.Sha256, false);
                    }
                    catch (InvalidDataException e) { rows.Add(Row("isolated", e.Message)); }
                    catch (Exception e) when (e is not OperationCanceledException) { rows.Add(Row("failed", e.Message)); }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                foreach (var i in group.Skip(rows.Count)) rows.Add(new(name, i.Id, i.Kind, "failed", e.Message, [], [], [], "", i.SkinId.ToString()));
            }
            finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
            Save(Path.Combine(directory, "report.json"), rows);
            lock (sync)
            {
                results.AddRange(rows);
                done++;
                progress?.Invoke(results.Count, total);
                report($"{version} {name} {results.Count}/{total} · 通过 {results.Count(x => x.State == "offline")} · 未映射形态 {results.Count(x => x.State == "variant")} · 隔离 {results.Count(x => x.State == "isolated")} · 失败 {results.Count(x => x.State == "failed")}");
                details?.Invoke(new SkinPackGenerationProgress
                {
                    OutputDirectory = run,
                    Champion = name,
                    ChampionsCompleted = done,
                    ChampionsTotal = groups.Length,
                    SkinTotal = groups.Sum(g => g.Count(x => x.Kind == "skin")),
                    ChromaTotal = groups.Sum(g => g.Count(x => x.Kind != "skin")),
                    SkinGenerated = results.Count(x => x.Kind == "skin" && x.State == "offline" && x.Reason != "cached"),
                    SkinExisting = results.Count(x => x.Kind == "skin" && x.Reason == "cached"),
                    SkinFailed = results.Count(x => x.Kind == "skin" && x.State == "failed"),
                    SkinSkipped = results.Count(x => x.Kind == "skin" && (x.State is "isolated" or "native" or "alias")),
                    Native = results.Count(x => x.State == "native"),
                    Aliases = results.Count(x => x.State == "alias"),
                    Variants = results.Count(x => x.State == "variant"),
                    ChromaGenerated = results.Count(x => x.Kind != "skin" && x.State == "offline" && x.Reason != "cached"),
                    ChromaExisting = results.Count(x => x.Kind != "skin" && x.Reason == "cached"),
                    ChromaFailed = results.Count(x => x.Kind != "skin" && x.State == "failed"),
                    ChromaSkipped = results.Count(x => x.Kind != "skin" && (x.State is "isolated" or "variant"))
                });
            }
        });
        token.ThrowIfCancellationRequested();
        Require(results.Count == total, "Incomplete catalog");
        Save(Path.Combine(run, "report.json"), results);
        Save(Path.Combine(run, "quarantine.json"), results.Where(r => r.State is "failed" or "isolated" or "variant"));
        File.WriteAllLines(Path.Combine(run, "summary.txt"), results.GroupBy(x => (x.Kind, x.State)).Select(g => $"{g.Key}: {g.Count()}")
            .Concat(results.Where(x => x.State != "offline").GroupBy(x => x.Reason).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}")));
        var passed = results.Where(x => x.State == "offline").ToArray();
        File.WriteAllLines(Path.Combine(run, "review.tsv"), new[] { "英雄\t编号\t类别\t状态\t原因\tSHA256\t路径\t新增\t缺失" }.Concat(results.OrderBy(x => x.Hero).ThenBy(x => x.Id)
            .Select(x => string.Join('\t', x.Hero, x.Id, x.Kind, x.State, x.Reason.ReplaceLineEndings(" "), x.Sha256,
                string.Join(';', x.Paths), string.Join(';', x.Added), string.Join(';', x.Missing)))), Encoding.UTF8);
        report("正在逐包复核 SHA256…");
        Save(Path.Combine(run, "catalog.json"), passed.AsParallel().AsOrdered()
            .WithDegreeOfParallelism(Math.Min(workers, 6)).WithCancellation(token).Select(x =>
        {
            int number = int.Parse(x.Id);
            var data = live[number];
            string file = Path.Combine(run, x.Hero, x.Id, x.Hero + ".wad.client");
            Require(Sha(file) == x.Sha256, "发布前 SHA256 不一致");
            return new
            {
                championKey = x.Hero,
                championId = number / 1000,
                skinId = data.Parent,
                skinNum = data.Parent % 1000,
                skinName = data.Name,
                chromaId = data.Color == null ? null : x.Id,
                chromaName = data.Color,
                kind = x.Kind,
                fileName = $"{x.Hero}/{x.Id}/{x.Hero}.wad.client",
                size = new FileInfo(file).Length,
                sha256 = x.Sha256
            };
        }).ToArray());
        var priority = new[] { "Annie", "Vayne", "MasterYi", "Lux", "Ezreal", "Kayn", "Nidalee", "Elise", "Azir", "Yorick", "Mordekaiser", "Tristana" };
        File.WriteAllLines(Path.Combine(run, "training.tsv"), new[] { "游戏版本\t英雄\t编号\tSHA256\t模型\t贴图\t移动\t普攻\t技能音效\t回城\t死亡复活\t形态及召唤物\t结果" }.Concat(
            passed.Where(x => priority.Contains(x.Hero) || !known.Contains(x.Id) || x.Missing.Length > 0 || x.Hero == "Swain" || live[int.Parse(x.Id)].TierOf != null).Select(x => $"{version}\t{x.Hero}\t{x.Id}\t{x.Sha256}\t\t\t\t\t\t\t\t\t待实测")), Encoding.UTF8);
        token.ThrowIfCancellationRequested();
        if (publish && hero == null)
        {
            Require(passed.Length > 0 && results.All(x => x.State != "failed"), "生成失败，保留旧库，报告：" + run);
            Require(Sha(manifest) == Sha(Path.Combine(run, "manifest.json")), "生成期间索引已变更");
            report("正在复核源文件和版本…");
            Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(workers, 4), CancellationToken = token }, g =>
            {
                token.ThrowIfCancellationRequested();
                using var info = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, g.Key, "relations.json")));
                Require(info.RootElement.GetProperty("sha").GetString() == Sha(Path.Combine(champions, g.Key + ".wad.client")), "游戏源文件在生成期间变化");
            });
            token.ThrowIfCancellationRequested();
            Save(Path.Combine(run, "ready.json"), new { total, count = passed.Length, version });
            var checksums = passed.ToDictionary(x => $"{x.Hero}/{x.Id}/{x.Hero}.wad.client", x => x.Sha256);
            foreach (string path in new[] { "catalog.json", "report.json", "ready.json", "version.json", "manifest.json", "summary.txt", "review.tsv", "quarantine.json" }
                .Concat(groups.SelectMany(g => new[] { $"{g.Key}/report.json", $"{g.Key}/relations.json" })))
                checksums.Add(path, Sha(Path.Combine(run, path)));
            Save(Path.Combine(run, "proof.json"), new ReleaseProof(inputs!, checksums));
            token.ThrowIfCancellationRequested();
            Save(Path.Combine(Library, "selection.json"), new Selection(Path.GetFileName(run), State(Library).Current));
            try { TrimVersions(Library, report); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or AggregateException)
            {
                report("新库已启用，旧版清理未完成：" + error.GetBaseException().Message);
            }
        }
        return run;
    }
}

