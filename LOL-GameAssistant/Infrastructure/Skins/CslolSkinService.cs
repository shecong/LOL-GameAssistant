using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.IO.Hashing;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>Owns its tools and overlay process; never changes the game's installed WAD files.</summary>
public sealed partial class CslolSkinService : ICslolSkinService, IDisposable
{
    public const string DefaultPackageKey = "mRPqttejVfINzIh0r5KRoteQqgVma/tdJFG+IwugAnM=";
    private readonly string _toolsDir, _packagePath, _manifestPath, _workRoot, _key;
    private readonly string? _library;
    private readonly Func<bool> _gameRunning, _memoryEnabled;
    private readonly ICslolToolRunner _runner;
    private readonly CslolGameIndexMirror _indexMirror;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private CancellationTokenSource? _operation;
    private ICslolOverlaySession? _overlay;
    private sealed record CatalogSnapshot(string? Release, string Patch, CslolSkinEntry[] Entries);
    private sealed record Origin(string? Release);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CslolSkinEntry, Origin> _origins = new();
    private volatile CatalogSnapshot _snapshot = new(null, "", []);
    private CslolSkinEntry[] _catalog
    {
        get
        {
            var snapshot = _snapshot;
            return snapshot.Release == PackAudit.Selected(_workRoot) ? snapshot.Entries : [];
        }
    }
    private long _revision;
    private bool _disposed;
    private string _pinnedOverlay = "";

    public CslolSkinService(string toolsDir, string packagePath, string manifestPath, string workRoot,
        string packageKeyBase64 = DefaultPackageKey, string? localLibraryDir = null,
        Func<bool>? memoryEnabled = null, Func<bool>? gameRunning = null, ICslolToolRunner? runner = null,
        string? indexMirrorRoot = null)
    {
        _toolsDir = Path.GetFullPath(toolsDir); _packagePath = packagePath;
        _manifestPath = manifestPath; _workRoot = Path.GetFullPath(workRoot); _key = packageKeyBase64;
        _library = string.IsNullOrWhiteSpace(localLibraryDir) ? null : Path.GetFullPath(localLibraryDir);
        _memoryEnabled = memoryEnabled ?? (() => false); _gameRunning = gameRunning ?? IsGameRunning;
        _runner = runner ?? new CslolToolRunner(Path.Combine(_toolsDir, "mod-tools.exe"));
        _indexMirror = new(indexMirrorRoot ?? CslolGameIndexMirror.DefaultRoot);
    }

    public bool IsAvailable => File.Exists(Path.Combine(_toolsDir, "mod-tools.exe"))
        && File.Exists(Path.Combine(_toolsDir, "cslol-dll.dll")) && File.Exists(Path.Combine(_toolsDir, "hashes.game.txt"))
        && File.Exists(_manifestPath) && (PackAudit.Selected(_workRoot) != null ||
            (_library is not null ? Directory.Exists(_library) : File.Exists(_packagePath)));

    public bool IsRunning
    { get { lock (_sync) return _overlay?.IsRunning == true; } }

    public IReadOnlyList<CslolSkinEntry> Catalog => _catalog;
    public string CatalogPatch => _snapshot.Patch;

    public event Action<string>? StatusChanged;

    public async Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogAsync(CancellationToken cancellationToken = default)
    {
        var release = PackAudit.Selected(_workRoot);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(release == null ? _manifestPath : Path.Combine(release, "catalog.json"), cancellationToken).ConfigureAwait(false));
        string catalogPatch = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("patch", out var patch) ? patch.GetString() ?? "" : "";
        var files = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement : doc.RootElement.GetProperty("files");
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
        };
        var entries = files.Deserialize<CslolSkinEntry[]>(options) ?? [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.ChampionKey) || string.IsNullOrWhiteSpace(entry.SkinName)
                || string.IsNullOrWhiteSpace(entry.FileName) || !names.Add(entry.FileName)
                || entry.Size <= 0 || entry.Size > 256L * 1024 * 1024 || entry.SkinNum < 0
                || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("皮肤索引条目无效或重复");
        }
        if (release != null)
        {
            using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(release, "version.json")));
            catalogPatch = metadata.RootElement.GetProperty("version").GetString()!;
            // A rollback may select a catalog published before the field report.
            entries = entries.Where(e => PackAudit.VisualFailure(catalogPatch, e.ChampionKey,
                e.ChromaId ?? e.SkinId.ToString(), e.Sha256) == null).ToArray();
        }
        var origin = new Origin(release);
        foreach (var entry in entries) _origins.Add(entry, origin);
        _snapshot = new(release, catalogPatch, entries);
        return entries;
    }

    public Task<CslolApplyResult> ApplyAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries,
        bool ignoreConflict = false, CancellationToken cancellationToken = default) =>
        ApplyCoreAsync(gamePath, entries, ignoreConflict, null, cancellationToken);

    public Task<CslolApplyResult> ApplyForSlotAsync(string gamePath, CslolSkinEntry target, int sourceSlot,
        CancellationToken cancellationToken = default)
    {
        if (!target.CanApplyForSlot(sourceSlot) || !SkinPackBuilder.IsSupportedChampionKey(target.ChampionKey))
            return Task.FromResult(Fail("slot", "实际槽位须为 1–999，且不同于有效的目标皮肤或炫彩槽位"));
        return ApplyCoreAsync(gamePath, [target], false, sourceSlot, cancellationToken);
    }

    private async Task<CslolApplyResult> ApplyCoreAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries,
        bool ignoreConflict, int? sourceSlot, CancellationToken cancellationToken)
    {
        long revision; lock (_sync) revision = _revision;
        bool acquired = false;
        CancellationTokenSource? operation = null;
        string? preset = null;
        bool keepPreset = false;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); acquired = true;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (revision != _revision) return Fail("cancelled", "操作已停止");
                _operation = operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            }
            var token = operation.Token;
            if (!IsAvailable) return Fail("precheck", "文件换肤组件或皮肤资源缺失");
            gamePath = ResolveGameDirectory(gamePath) ?? "";
            if (gamePath.Length == 0) return Fail("precheck", "请选择包含 League of Legends.exe 和 DATA 的 Game 目录");
            if (_gameRunning()) return Fail("game-running", "请先退出对局，应用文件皮肤后再进入游戏");
            if (_memoryEnabled()) return Fail("engine-conflict", "请先关闭内存换肤引擎");
            if (entries.Count == 0) return Fail("precheck", "请选择皮肤");
            var snapshot = _snapshot;
            for (int attempt = 0; attempt < 2 && (snapshot.Entries.Length == 0 || snapshot.Release != PackAudit.Selected(_workRoot)); attempt++)
            {
                await LoadCatalogAsync(token).ConfigureAwait(false);
                snapshot = _snapshot;
            }
            var release = snapshot.Release;
            if (release != PackAudit.Selected(_workRoot)) return Fail("catalog", "资源正在切换，请稍后重试");
            var selected = entries.ToArray();
            // A card or pending intent can outlive its release. Never use a stale path or digest.
            for (int i = 0; i < selected.Length; i++)
            {
                var old = selected[i];
                if (snapshot.Entries.Contains(old)) continue;
                if (!_origins.TryGetValue(old, out var origin) || origin.Release == release)
                    return Fail("catalog", "所选皮肤不属于当前目录，请重新加载");
                var matches = snapshot.Entries.Where(x => x.ChampionKey == old.ChampionKey &&
                    x.ChampionId == old.ChampionId && x.SkinId == old.SkinId && x.SkinNum == old.SkinNum &&
                    x.ChromaId == old.ChromaId).Take(2).ToArray();
                if (matches.Length != 1) return Fail("catalog", "当前资源库没有唯一匹配的皮肤或炫彩，请重新选择");
                selected[i] = matches[0];
            }
            var verified = release == null ? null : await Task.Run(() => selected.Select(e =>
                PackAudit.Resolve(release, gamePath, e.ChampionKey, string.IsNullOrEmpty(e.ChromaId) ? e.SkinId.ToString() : e.ChromaId,
                    e.SkinId.ToString())).ToArray(), token).ConfigureAwait(false);
            var conflict = selected.GroupBy(e => e.ConflictKey, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (!ignoreConflict && conflict is not null) return Fail("conflict", $"同一英雄只能选择一个皮肤：{conflict.Key}");
            try
            {
                if (await GameSkinLoaderIsolation.DisableResourceLoaderAsync(gamePath, _gameRunning, token).ConfigureAwait(false))
                    Status("已备份并停用旧版资源包换肤的 HID.dll，避免与游戏外换肤同时加载。");
            }
            catch (IOException error) { return Fail("loader-conflict", error.Message); }
            string indexPath = gamePath;
            bool mirrorAttempted = false;
            async Task<CslolToolResult> RunIndexedAsync(IReadOnlyList<string> arguments)
            {
                IReadOnlyList<string> WithIndexPath() => arguments.Select(arg => arg.StartsWith("--game:", StringComparison.Ordinal)
                    ? "--game:" + indexPath : arg).ToArray();
                var result = await _runner.RunAsync(WithIndexPath(), Status, token).ConfigureAwait(false);
                if (!HasGameReadFailure(result)) return result;
                if (mirrorAttempted)
                    throw new PreparationException("index-mirror", "本地镜像仍无法读取游戏资源，请检查资源版本、文件权限和磁盘状态。\n" + result.Message);
                mirrorAttempted = true;
                EnsurePreparationAllowed();
                Status("游戏资源读取失败，正在尝试本地索引镜像兼容（无盘/虚拟盘 IO）");
                try { indexPath = await _indexMirror.PrepareAsync(gamePath, Status, token).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new PreparationException("index-mirror", "无法建立本地索引镜像：" + error.Message
                        + "\n请检查本地磁盘空间和文件读取权限；访问被管控策略拒绝时，请联系网吧管理员。\n原始工具信息：" + result.Message);
                }
                EnsurePreparationAllowed();
                result = await _runner.RunAsync(WithIndexPath(), Status, token).ConfigureAwait(false);
                if (HasGameReadFailure(result))
                    throw new PreparationException("index-mirror", "本地镜像仍无法读取游戏资源，请检查资源版本、文件权限和磁盘状态。\n" + result.Message);
                return result;
            }
            void EnsurePreparationAllowed()
            {
                token.ThrowIfCancellationRequested();
                if (_gameRunning()) throw new PreparationException("game-running", "准备期间游戏已启动，请退出对局后重试");
                if (_memoryEnabled()) throw new PreparationException("engine-conflict", "内存换肤已启用，文件覆盖层未启动");
            }
            preset = Path.Combine(_workRoot, "profiles", Guid.NewGuid().ToString("N"));
            var installed = Path.Combine(preset, "installed");
            string cacheKey = OverlayCacheKey(gamePath, selected, ignoreConflict, sourceSlot);
            string cacheDir = OverlayCacheDirectory(selected, cacheKey);
            string cachedOverlay = Path.Combine(cacheDir, "overlay");
            string? champion = sourceSlot.HasValue ? selected[0].ChampionKey : null;
            bool reuseOverlay = OverlayCacheValid(cacheDir, cacheKey) && ValidateOverlayOutput(cachedOverlay, token, champion);
            string proof = Path.Combine(cacheDir, "slot-files.json");
            Dictionary<ulong, byte[]>? expected = null;
            var effects = new List<SkinPackBuilder.FxAudit>();
            if (reuseOverlay && champion != null)
            {
                try
                {
                    if (new FileInfo(proof).Length > 1024 * 1024) throw new InvalidDataException("缓存清单超限");
                    var record = JsonSerializer.Deserialize<SlotProof>(File.ReadAllText(proof));
                    expected = record?.Files;
                    if (record?.Key != cacheKey || record.Effects == null || record.Effects.Any(a => a?.Links == null || a.Unmatched == null)
                        || expected is not { Count: > 0 and <= 8192 } ||
                        record.Count != expected.Count || expected.Values.Any(v => v is not { Length: 32 }))
                        throw new InvalidDataException("资源清单不完整");
                    SkinPackBuilder.VerifySlot(Path.Combine(cachedOverlay, "DATA", "FINAL", "Champions", champion + ".wad.client"), expected, token);
                    effects = record.Effects;
                }
                catch (Exception e) when (e is InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
                {
                    reuseOverlay = false;
                    Status("槽位缓存未通过复核，重新读取资源包");
                }
            }
            var overlay = reuseOverlay ? cachedOverlay : Path.Combine(preset, "overlay");
            Directory.CreateDirectory(installed);
            using var store = verified == null && _library is null && !reuseOverlay ? new SkinPackageStore(_packagePath, _key) : null;
            var mods = new List<string>();
            for (int i = 0; i < selected.Length && !reuseOverlay; i++)
            {
                token.ThrowIfCancellationRequested();
                Status($"正在导入皮肤资源 {i + 1}/{selected.Length}：{selected[i].DisplayName}");
                if (verified != null && sourceSlot is null)
                {
                    string folder = Path.Combine(installed, $"mod_{i}");
                    Directory.CreateDirectory(Path.Combine(folder, "META"));
                    Directory.CreateDirectory(Path.Combine(folder, "WAD"));
                    File.WriteAllText(Path.Combine(folder, "META", "info.json"), JsonSerializer.Serialize(new { Name = selected[i].ChampionKey, Author = "Local", Version = "1" }));
                    File.Copy(verified[i], Path.Combine(folder, "WAD", Path.GetFileName(verified[i])));
                    mods.Add($"mod_{i}");
                    continue;
                }
                string source;
                if (sourceSlot is int slot)
                {
                    Status($"正在读取完整资源包并适配 skin{slot}");
                    string archive = Path.Combine(preset, "slot.zip");
                    string package = verified?[i] ?? await GetPackageAsync(store, selected[i], token).ConfigureAwait(false);
                    int targetSlot = selected[i].LocalDefinitionSlot!.Value;
                    expected = await Task.Run(() => SkinPackBuilder.WriteSlotArchive(gamePath, selected[i].ChampionKey, slot,
                        targetSlot, package, Path.Combine(_toolsDir, "hashes.game.txt"), archive, token, effects), token).ConfigureAwait(false);
                    source = archive;
                }
                else source = await GetPackageAsync(store, selected[i], token).ConfigureAwait(false);
                var mod = $"mod_{i}";
                var destination = Path.Combine(installed, mod);
                var imported = await RunIndexedAsync(["import", source, destination, $"--game:{gamePath}", "--noTFT"]).ConfigureAwait(false);
                if (!imported.Ok || !Directory.Exists(Path.Combine(destination, "WAD"))
                    || !Directory.EnumerateFiles(Path.Combine(destination, "WAD"), "*.wad.client", SearchOption.AllDirectories).Any())
                    return Fail("import", imported.Message.Length == 0 ? "导入未生成 WAD 文件" : imported.Message);
                mods.Add(mod);
            }
            token.ThrowIfCancellationRequested();
            if (_gameRunning()) return Fail("game-running", "准备期间游戏已启动，请退出对局后重试");
            if (reuseOverlay)
            {
                Status($"复用覆盖层缓存（{string.Join(" + ", selected.Select(entry => entry.DisplayName))}）");
            }
            else
            {
                Status($"正在生成覆盖层（{mods.Count} 个皮肤）");
                Directory.CreateDirectory(cacheDir);
                var args = new List<string> { "mkoverlay", installed, overlay, $"--game:{gamePath}", $"--mods:{string.Join('/', mods)}" };
                if (ignoreConflict) args.Add("--ignoreConflict");
                var built = await RunIndexedAsync(args).ConfigureAwait(false);
                if (!built.Ok) return Fail("mkoverlay", built.Message);
                if (!ValidateOverlayOutput(overlay, token, champion))
                    return Fail("mkoverlay", "普通构建未生成有效的覆盖文件");
                EnsurePreparationAllowed();
            }
            SlotResourceReview? review = null;
            if (sourceSlot is int actualSlot)
            {
                if (!reuseOverlay)
                    SkinPackBuilder.VerifySlot(Path.Combine(overlay, "DATA", "FINAL", "Champions", champion + ".wad.client"), expected!, token);
                Status($"skin{actualSlot} 已核对 {expected!.Count} 个包内条目");
                review = await Task.Run(() => ReviewSlot(gamePath, overlay, selected[0].ChampionKey, actualSlot, token), token)
                    .ConfigureAwait(false);
                int matched = effects.Sum(x => x.Links.Count);
                int unresolved = effects.Sum(x => x.Unmatched.Count);
                int unknown = effects.Count(x => x.Issue != null);
                if (matched + unresolved + unknown > 0)
                    review = review with { EffectNote = $"特效新匹配 {matched}，未匹配 {unresolved}，未解析表 {unknown}" };
                Status($"skin{actualSlot} 资源核对：{review.Summary}");
                if (review.Removed > 0 || review.DefinitionChanged == false)
                {
                    if (reuseOverlay) File.Delete(Path.Combine(cacheDir, "meta.json"));
                    return new() { Stage = "slot-review", Message = review.Summary, ResourceReview = review };
                }
            }
            if (reuseOverlay)
                WriteOverlayCacheMeta(cacheDir, cacheKey, selected, gamePath, created: false, sourceSlot);
            else if (!string.Equals(cacheDir, _pinnedOverlay, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(cachedOverlay)) Directory.Delete(cachedOverlay, recursive: true);
                Directory.Move(overlay, cachedOverlay);
                if (expected != null) File.WriteAllText(proof, JsonSerializer.Serialize(new SlotProof(cacheKey, expected.Count, expected, effects)));
                WriteOverlayCacheMeta(cacheDir, cacheKey, selected, gamePath, created: true, sourceSlot);
                overlay = cachedOverlay;
            }
            token.ThrowIfCancellationRequested();
            if (_gameRunning()) return Fail("game-running", "准备期间游戏已启动，请退出对局后重试");
            if (_memoryEnabled()) return Fail("engine-conflict", "内存换肤已启用，文件覆盖层未启动");
            StopOverlay();
            Status("正在启动文件换肤，等待进入对局");
            var session = await _runner.StartOverlayAsync(["runoverlay", overlay, overlay + ".config", $"--game:{gamePath}", "--opts:none"], Status, token).ConfigureAwait(false);
            lock (_sync)
            {
                if (token.IsCancellationRequested || revision != _revision || _disposed) { session.Dispose(); token.ThrowIfCancellationRequested(); return Fail("cancelled", "操作已停止"); }
                _overlay = session;
                _pinnedOverlay = overlay == cachedOverlay ? cacheDir : overlay;
                keepPreset = overlay != cachedOverlay;
            }
            Status("覆盖层已准备，等待游戏启动；进程启动不代表画面验收通过");
            PruneOverlayCache();
            return new() { Ok = true, Stage = "waiting", Message = review == null ? "覆盖层已准备，等待游戏启动" : $"覆盖层已准备；{review.Summary}",
                ResourceReview = review, ImportedMods = mods.Count, OverlayPath = overlay, RunoverlayPid = session.Pid };
        }
        catch (OperationCanceledException) { return Fail("cancelled", "已取消文件换肤操作"); }
        catch (PreparationException error) { return Fail(error.Stage, error.Message); }
        catch (Exception error) { return Fail("exception", error.Message); }
        finally
        {
            if (preset is not null && !keepPreset)
            {
                try { if (Directory.Exists(preset)) Directory.Delete(preset, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            lock (_sync) { if (ReferenceEquals(_operation, operation)) _operation = null; }
            operation?.Dispose();
            if (acquired) _gate.Release();
        }
    }

    public async Task<CslolApplyResult> StopAsync()
    {
        lock (_sync) { _revision++; _operation?.Cancel(); }
        await _gate.WaitAsync().ConfigureAwait(false);
        try { StopOverlay(); Status("文件换肤已停止；已进入游戏时需退出对局才能切换引擎"); return new() { Ok = true, Stage = "stopped", Message = "已停止" }; }
        catch (Exception error) { return Fail("stop", error.Message); }
        finally { _gate.Release(); }
    }

    private sealed record SlotProof(string Key, int Count, Dictionary<ulong, byte[]> Files, List<SkinPackBuilder.FxAudit> Effects);

    // Compare the final WAD on both fresh and cached builds. Offsets alone change on repack.
    internal static SlotResourceReview ReviewSlot(string game, string overlay, string hero, int slot, CancellationToken token)
    {
        var relative = Path.Combine("DATA", "FINAL", "Champions", hero + ".wad.client");
        string original = Path.Combine(game, relative), merged = Path.Combine(overlay, relative);
        if (!File.Exists(merged)) merged = Path.Combine(overlay, hero + ".wad.client");
        var before = WadFile.Read(original).ByHash;
        var after = WadFile.Read(merged).ByHash;
        ulong Key(string kind) => XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(
            $"data/characters/{hero.ToLowerInvariant()}/{kind}/skin{slot}.bin"));
        ulong main = Key("skins"), animation = Key("animations");
        if (!before.ContainsKey(main)) return new(slot, null, null, 0, 1, 0);
        int removed = before.Keys.Count(k => !after.ContainsKey(k));
        int other = 0, unknown = 0, remaining = 64;
        bool? Changed(ulong key)
        {
            token.ThrowIfCancellationRequested();
            if (!after.TryGetValue(key, out var b)) return before.ContainsKey(key) ? null : false;
            if (!before.TryGetValue(key, out var a)) return true;
            if (a.Size != b.Size) return true;
            if (a.Checksum != 0 && a.Checksum == b.Checksum && a.CompressedSize == b.CompressedSize
                && (a.Type & 15) == (b.Type & 15)) return false;
            if (remaining-- <= 0 || a.Size > 4 * 1024 * 1024 || Math.Max(a.CompressedSize, b.CompressedSize) > 4 * 1024 * 1024)
                return null;
            try { return !PackAudit.Read(original, a).AsSpan().SequenceEqual(PackAudit.Read(merged, b)); }
            catch (InvalidDataException) { return null; }
        }
        bool? definition = Changed(main), anim = Changed(animation);
        foreach (var key in after.Keys)
        {
            if (key == main || key == animation) continue;
            switch (Changed(key))
            {
                case true: other++; break;
                case null: unknown++; break;
            }
        }
        return new(slot, definition, anim, other, unknown, removed);
    }

    /// <summary>Cache key over the game build and the selected packages, so repeats skip mkoverlay.</summary>
    private static string OverlayCacheKey(string gamePath, CslolSkinEntry[] entries, bool ignoreConflict, int? sourceSlot = null)
    {
        string payload = GameStamp(gamePath) + "|" + (ignoreConflict ? "1" : "0") + "|" +
            string.Join(",", entries.Select(entry => entry.Sha256.Length > 0 ? entry.Sha256 : entry.FileName));
        if (sourceSlot is int slot)
        {
            payload += $"|slot-dynamic-fx-v1:{slot}:{entries[0].LocalDefinitionSlot}:{StampFor(gamePath, entries[0].ChampionKey)}";
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
    }

    private static string GameStamp(string gamePath)
    {
        try
        {
            var executable = new FileInfo(Path.Combine(gamePath, "League of Legends.exe"));
            return executable.Exists ? $"{executable.Length}:{executable.LastWriteTimeUtc.Ticks}" : "0";
        }
        catch (IOException) { return "0"; }
    }

    /// <summary>Readable cache folder: 英雄-皮肤-名称-短哈希, so the folder can be identified and managed by hand.</summary>
    private string OverlayCacheDirectory(CslolSkinEntry[] entries, string key)
    {
        string readable = string.Join("+", entries.Select(entry =>
            $"{Safe(entry.ChampionKey)}-{entry.SkinNum:D2}-{Safe(entry.SkinName)}"));
        if (readable.Length > 80) readable = readable[..80];
        return Path.Combine(_workRoot, "overlay-cache", $"{readable}-{key[..8]}");
    }

    private static bool OverlayCacheValid(string directory, string key)
    {
        try
        {
            string meta = Path.Combine(directory, "meta.json");
            return File.Exists(meta) && Directory.Exists(Path.Combine(directory, "overlay")) &&
                JsonDocument.Parse(File.ReadAllText(meta)).RootElement.TryGetProperty("key", out JsonElement value) &&
                string.Equals(value.GetString(), key, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Writes meta.json so the cache is self-describing and can be pruned by size/age.</summary>
    private void WriteOverlayCacheMeta(string directory, string key, CslolSkinEntry[] entries, string gamePath, bool created,
        int? sourceSlot = null)
    {
        try
        {
            long bytes = 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                try { bytes += new FileInfo(file).Length; } catch (IOException) { }
            long createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string meta = Path.Combine(directory, "meta.json");
            try
            {
                using JsonDocument previous = JsonDocument.Parse(File.ReadAllText(meta));
                if (previous.RootElement.TryGetProperty("createdAt", out JsonElement value) && value.TryGetInt64(out long parsed)) createdAt = parsed;
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
            var payload = new
            {
                key,
                champion = entries.FirstOrDefault()?.ChampionKey ?? "",
                skinNum = entries.FirstOrDefault()?.SkinNum ?? 0,
                sourceSlot = sourceSlot ?? 0,
                name = string.Join(" + ", entries.Select(entry => entry.DisplayName)),
                game = GameStamp(gamePath),
                bytes,
                createdAt = created ? createdAt : createdAt,
                lastUsedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            File.WriteAllText(meta, JsonSerializer.Serialize(payload));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Prunes by total size (1.5 GB), age (30 days) and stale game builds;
    /// the overlay currently in use is pinned and never removed.
    /// </summary>
    private void PruneOverlayCache()
    {
        try
        {
            string root = Path.Combine(_workRoot, "overlay-cache");
            if (!Directory.Exists(root)) return;
            string pinned;
            lock (_sync) pinned = _pinnedOverlay;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long budgetLeft = 1536L * 1024 * 1024;
            var entries = new List<(string Directory, long Bytes, long LastUsed, string Game)>();
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                long bytes = 0;
                try { foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) bytes += new FileInfo(file).Length; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                long lastUsed = new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory)).ToUnixTimeSeconds();
                string game = "";
                try
                {
                    using JsonDocument meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "meta.json")));
                    if (meta.RootElement.TryGetProperty("lastUsedAt", out JsonElement used) && used.TryGetInt64(out long parsed)) lastUsed = parsed;
                    if (meta.RootElement.TryGetProperty("game", out JsonElement stamp)) game = stamp.GetString() ?? "";
                }
                catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
                entries.Add((directory, bytes, lastUsed, game));
            }
            foreach (var entry in entries.OrderByDescending(item => item.LastUsed))
            {
                bool isPinned = string.Equals(entry.Directory, pinned, StringComparison.OrdinalIgnoreCase);
                bool expired = now - entry.LastUsed > (long)TimeSpan.FromDays(30).TotalSeconds;
                bool overBudget = entry.Bytes > budgetLeft;
                if (isPinned) { budgetLeft -= entry.Bytes; continue; }
                if (expired || overBudget)
                {
                    try { Directory.Delete(entry.Directory, true); continue; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                budgetLeft -= entry.Bytes;
            }
        }
        catch (IOException) { }
    }

    /// <summary>
    /// Builds overlay caches ahead of time so a skin click only has to start the injector.
    /// Best effort: skipped while the game is running or when the engine is not available.
    /// </summary>
    public async Task<bool> PrewarmAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries, CancellationToken cancellationToken = default)
    {
        if (PackAudit.Selected(_workRoot) != null || !IsAvailable || entries.Count == 0 || _gameRunning()) return false;
        gamePath = ResolveGameDirectory(gamePath) ?? "";
        if (gamePath.Length == 0) return false;
        if (_catalog.Length == 0) await LoadCatalogAsync(cancellationToken).ConfigureAwait(false);
        bool builtAny = false;
        foreach (CslolSkinEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_gameRunning()) return builtAny;
            string key = OverlayCacheKey(gamePath, new[] { entry }, true);
            string directory = OverlayCacheDirectory(new[] { entry }, key);
            if (OverlayCacheValid(directory, key)) continue;
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (OverlayCacheValid(directory, key)) continue;
                var preset = Path.Combine(_workRoot, "profiles", Guid.NewGuid().ToString("N"));
                var installed = Path.Combine(preset, "installed");
                Directory.CreateDirectory(installed);
                using var store = _library is null ? new SkinPackageStore(_packagePath, _key) : null;
                string source = await GetPackageAsync(store, entry, cancellationToken).ConfigureAwait(false);
                string destination = Path.Combine(installed, "mod_0");
                Status($"预热覆盖层：{entry.DisplayName}");
                CslolToolResult imported = await _runner.RunAsync(
                    ["import", source, destination, $"--game:{gamePath}", "--noTFT"], Status, cancellationToken).ConfigureAwait(false);
                if (!imported.Ok) continue;
                Directory.CreateDirectory(directory);
                CslolToolResult built = await _runner.RunAsync(
                    ["mkoverlay", installed, Path.Combine(directory, "overlay"), $"--game:{gamePath}", "--mods:mod_0", "--ignoreConflict"],
                    Status, cancellationToken).ConfigureAwait(false);
                if (!built.Ok)
                {
                    try { Directory.Delete(directory, true); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    continue;
                }
                WriteOverlayCacheMeta(directory, key, new[] { entry }, gamePath, created: true);
                builtAny = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally { _gate.Release(); }
        }
        if (builtAny) PruneOverlayCache();
        return builtAny;
    }

    /// <summary>Cache footprint for the UI: entry count, total bytes and the folder.</summary>
    public (int Count, long Bytes, string Path) GetOverlayCacheInfo()
    {
        string root = Path.Combine(_workRoot, "overlay-cache");
        long bytes = 0;
        int count = 0;
        try
        {
            if (Directory.Exists(root))
                foreach (string directory in Directory.EnumerateDirectories(root))
                {
                    count++;
                    foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                        try { bytes += new FileInfo(file).Length; } catch (IOException) { }
                }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return (count, bytes, root);
    }

    /// <summary>Removes every cached overlay; the next apply rebuilds it.</summary>
    public void ClearOverlayCache()
    {
        string root = Path.Combine(_workRoot, "overlay-cache");
        try
        {
            if (!Directory.Exists(root)) return;
            string pinned;
            lock (_sync) pinned = _pinnedOverlay;
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                if (string.Equals(directory, pinned, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(directory, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            try { string legacy = Path.Combine(_workRoot, "cache"); if (Directory.Exists(legacy)) Directory.Delete(legacy, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            ClearChampionBases();
            Status("已清理换肤覆盖层缓存");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Status("清理缓存失败：" + error.Message); }
    }

    private async Task<string> GetPackageAsync(SkinPackageStore? store, CslolSkinEntry entry, CancellationToken token)
    {
        if (_library is not null)
        {
            var relative = entry.FileName.Replace('/', Path.DirectorySeparatorChar);
            var options = new[] { Path.Combine(_library, relative), Path.Combine(_library, Safe(entry.ChampionKey), Safe(entry.SkinName), Safe(entry.DisplayName) + ".fantome") };
            foreach (var path in options)
                if (IsChild(_library, path) && File.Exists(path) && await VerifyAsync(path, entry, token).ConfigureAwait(false)) return path;
            throw new InvalidDataException($"本地皮肤文件缺失或校验失败：{entry.DisplayName}");
        }
        var cache = Path.Combine(_workRoot, "package-cache", entry.Sha256.ToLowerInvariant() + ".fantome");
        if (File.Exists(cache) && await VerifyAsync(cache, entry, token).ConfigureAwait(false)) return cache;
        var item = store!.Find(entry.FileName) ?? throw new InvalidDataException("加密包中不存在所选条目");
        await store.ExtractAsync(item, cache, token).ConfigureAwait(false);
        if (!await VerifyAsync(cache, entry, token).ConfigureAwait(false)) throw new InvalidDataException("皮肤资源 SHA256 校验失败");
        return cache;
    }

    private static async Task<bool> VerifyAsync(string path, CslolSkinEntry entry, CancellationToken token)
    {
        if (new FileInfo(path).Length != entry.Size) return false;
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private void StopOverlay()
    { lock (_sync) { _overlay?.Dispose(); _overlay = null; _pinnedOverlay = ""; } }

    private void Status(string text)
    { try { StatusChanged?.Invoke(text); } catch { /* UI disposal must not break process cleanup. */ } }

    private static CslolApplyResult Fail(string stage, string message) => new() { Stage = stage, Message = message };

    private sealed class PreparationException(string stage, string message) : IOException(message)
    { public string Stage { get; } = stage; }

    private static bool HasGameReadFailure(CslolToolResult result)
    {
        // mod-tools may skip unreadable WADs, print a warning and still return exit code 0.
        // Never start an overlay built from an incomplete game index.
        if (result.Message.Contains("Failed to open game wad file", StringComparison.OrdinalIgnoreCase)) return true;
        if (result.Ok) return false;
        if (result.Message.Contains("Not a valid Game folder", StringComparison.OrdinalIgnoreCase)) return true;
        return result.Message.Contains("from_game_folder", StringComparison.OrdinalIgnoreCase)
            && new[] { "map", "open", "read", "access", "I/O" }.Any(word => result.Message.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static string Safe(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    private static bool IsChild(string root, string path) => Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static string? ResolveGameDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (File.Exists(path)) path = Path.GetDirectoryName(path)!;
        for (int depth = 0; depth < 3 && !string.IsNullOrEmpty(path); depth++, path = Path.GetDirectoryName(path)!)
            foreach (var candidate in new[] { path, Path.Combine(path, "Game") })
                if (File.Exists(Path.Combine(candidate, "League of Legends.exe")) && Directory.Exists(Path.Combine(candidate, "DATA"))) return Path.GetFullPath(candidate);
        return null;
    }

    public static bool IsGameRunning()
    {
        var processes = Process.GetProcessesByName("League of Legends");
        try { return processes.Length != 0; } finally { foreach (var p in processes) p.Dispose(); }
    }

    public static bool HasGameWindow()
    {
        var processes = Process.GetProcessesByName("League of Legends");
        try { return processes.Any(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch (InvalidOperationException) { return false; } }); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public void Dispose()
    { lock (_sync) { _disposed = true; _revision++; _operation?.Cancel(); } StopOverlay(); }
}

public sealed record CslolToolResult(bool Ok, string Message);

public interface ICslolOverlaySession : IDisposable
{ bool IsRunning { get; } int Pid { get; } }

public interface ICslolToolRunner
{
    Task<CslolToolResult> RunAsync(IReadOnlyList<string> arguments, Action<string> status, CancellationToken token);

    Task<ICslolOverlaySession> StartOverlayAsync(IReadOnlyList<string> arguments, Action<string> status, CancellationToken token);
}
