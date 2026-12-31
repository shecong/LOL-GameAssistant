using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>Owns its tools and overlay process; never changes the game's installed WAD files.</summary>
public sealed class CslolSkinService : ICslolSkinService, IDisposable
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
    private FileStream? _overlayLease;
    private sealed class CatalogEntryDto
    {
        public int ChampionId { get; init; }
        public string ChampionKey { get; init; } = "";
        public JsonElement SkinId { get; init; }
        public JsonElement SkinNum { get; init; }
        public string SkinName { get; init; } = "";
        public JsonElement ChromaId { get; init; }
        public string? ChromaName { get; init; }
        public string FileName { get; init; } = "";
        public long Size { get; init; }
        public string Sha256 { get; init; } = "";
    }
    private sealed class CatalogManifest
    {
        public string? Patch { get; init; }
        public required CatalogEntryDto[]? Files { get; init; }
    }
    private static readonly JsonSerializerOptions CatalogOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
    };
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");
    private sealed record CatalogSnapshot(string Patch, CslolSkinEntry[] Entries);
    private sealed record ResolvedPackage(string Path, string Label);
    private volatile CatalogSnapshot _snapshot = new("", []);
    private CslolSkinEntry[] _catalog => _snapshot.Entries;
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

    // 状态栏轮询不能因损坏的版本指针崩溃。用户主动加载时仍应看到具体原因。
    internal static bool IsResourceError(Exception error) =>
        error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException;

    public bool IsAvailable
    {
        get
        {
            try { return ResourcesAvailable(); }
            catch (Exception error) when (IsResourceError(error)) { return false; }
        }
    }

    private bool ResourcesAvailable() => File.Exists(Path.Combine(_toolsDir, "mod-tools.exe"))
        && File.Exists(Path.Combine(_toolsDir, "cslol-dll.dll")) && File.Exists(Path.Combine(_toolsDir, "hashes.game.txt"))
        && File.Exists(_manifestPath) && ((_library is not null && Directory.Exists(_library)) || File.Exists(_packagePath));

    public bool IsRunning => RunningOverlay != null;

    internal ICslolOverlaySession? RunningOverlay
    {
        get
        {
            lock (_sync)
            {
                if (_overlay?.IsRunning == true) return _overlay;
                _overlayLease?.Dispose();
                _overlayLease = null;
                return null;
            }
        }
    }

    // 资源安装、缓存清理和应用共用一把锁；跨进程阻止清理正在使用的覆盖层。
    internal static FileStream OpenOperationLease(string workRoot, bool exclusive = false)
    {
        Directory.CreateDirectory(workRoot);
        return File.Open(Path.Combine(workRoot, "operation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
            exclusive ? FileShare.None : FileShare.ReadWrite);
    }

    public IReadOnlyList<CslolSkinEntry> Catalog => _catalog;
    public string CatalogPatch => _snapshot.Patch;

    public event Action<string>? StatusChanged;

    private static async Task<CatalogManifest> ReadCatalogAsync(string path, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        // Published catalogs can be bare arrays. Peek only at the root so both formats
        // can use the streaming serializer, including legacy manifests with a BOM.
        using var reader = new StreamReader(file, leaveOpen: true);
        var prefix = new char[128];
        bool array;
        while (true)
        {
            int read = await reader.ReadAsync(prefix.AsMemory(), token).ConfigureAwait(false);
            if (read == 0) throw new JsonException("皮肤索引为空");
            var text = prefix.AsSpan(0, read).TrimStart();
            if (text.IsEmpty) continue;
            array = text[0] == '[';
            break;
        }
        file.Position = 0;
        await using var converted = reader.CurrentEncoding.CodePage == Encoding.UTF8.CodePage ? null
            : Encoding.CreateTranscodingStream(file, reader.CurrentEncoding, Encoding.UTF8, leaveOpen: true);
        Stream data = converted ?? file;
        if (array)
            return new CatalogManifest { Files = await JsonSerializer.DeserializeAsync<CatalogEntryDto[]>(data, CatalogOptions, token).ConfigureAwait(false) };
        return await JsonSerializer.DeserializeAsync<CatalogManifest>(data, CatalogOptions, token).ConfigureAwait(false)
            ?? throw new JsonException("皮肤索引为空");
    }

    private static bool TryReadInt(JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt32(out number),
            JsonValueKind.String => int.TryParse(value.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out number),
            _ => false
        };
    }

    private static bool TryReadComposite(JsonElement value, out int champion, out int slot)
    {
        champion = 0; slot = 0;
        if (value.ValueKind != JsonValueKind.String) return false;
        string? text = value.GetString()?.Trim();
        if (text is null) return false;
        string[] parts = text.Split('_');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out champion)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out slot)
            && champion is > 0 and < 10000 && slot is >= 0 and < 1000;
    }

    private static CslolSkinEntry ToCatalogEntry(CatalogEntryDto dto)
    {
        bool invalid = false;
        int? prefix = null;
        bool hasSkinId = false;
        int skinId = 0;
        if (TryReadInt(dto.SkinId, out int numeric) && numeric >= 0)
        {
            skinId = numeric;
            hasSkinId = true;
        }
        else if (TryReadComposite(dto.SkinId, out int idChampion, out int idSlot))
        {
            skinId = idChampion * 1000 + idSlot;
            prefix = idChampion;
            hasSkinId = true;
        }

        bool hasSkinNum = false;
        int skinNum = 0;
        if (TryReadInt(dto.SkinNum, out numeric) && numeric is >= 0 and < 1000)
        {
            skinNum = numeric;
            hasSkinNum = true;
        }
        else if (TryReadComposite(dto.SkinNum, out int numChampion, out int numSlot))
        {
            skinNum = numSlot;
            prefix ??= numChampion;
            hasSkinNum = true;
        }

        if (!hasSkinId && hasSkinNum && dto.ChampionId > 0)
        {
            skinId = dto.ChampionId * 1000 + skinNum;
            hasSkinId = true;
        }
        if (hasSkinId && !hasSkinNum)
        {
            skinNum = skinId % 1000;
            hasSkinNum = true;
        }
        int championId = dto.ChampionId > 0 ? dto.ChampionId : prefix ?? (hasSkinId ? skinId / 1000 : 0);
        if (!hasSkinId || !hasSkinNum || (prefix is int owner && dto.ChampionId > 0 && owner != dto.ChampionId)
            || (hasSkinId && championId > 0 && skinId / 1000 != championId))
            invalid = true;

        string? chromaId = dto.ChromaId.ValueKind switch
        {
            JsonValueKind.String when TryReadComposite(dto.ChromaId, out int c, out int s) =>
                (c * 1000 + s).ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String => dto.ChromaId.GetString(),
            JsonValueKind.Number when dto.ChromaId.TryGetInt64(out long number) =>
                number.ToString(CultureInfo.InvariantCulture),
            _ => null
        };

        return new CslolSkinEntry
        {
            ChampionKey = dto.ChampionKey,
            ChampionId = championId,
            SkinName = dto.SkinName,
            SkinId = skinId,
            SkinNum = skinNum,
            ChromaId = chromaId,
            ChromaName = dto.ChromaName,
            FileName = dto.FileName,
            Size = dto.Size,
            Sha256 = dto.Sha256,
            InvalidDefinitionSlot = invalid
        };
    }

    public Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogAsync(CancellationToken cancellationToken = default) =>
        LoadCatalogAsync(cancellationToken, requireAvailable: false);

    internal async Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogAsync(CancellationToken cancellationToken, bool requireAvailable)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var previous = _snapshot;
        try
        {
            if (requireAvailable && !ResourcesAvailable())
                throw new FileNotFoundException("尚未安装文件换肤资源，请前往下载中心下载资源或导入 ZIP。");
            return await LoadCatalogCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // 同一版本重载失败也应禁用旧目录，但不能抹掉另一请求刚加载的新目录。
            lock (_sync)
                if (ReferenceEquals(previous, _snapshot)) _snapshot = new("", []);
            throw;
        }
    }

    private async Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogCoreAsync(CancellationToken cancellationToken)
    {
        var manifest = await ReadCatalogAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
        string catalogPatch = manifest.Patch ?? "";
        var entries = (manifest.Files ?? []).Select(ToCatalogEntry).ToArray();
        var names = new HashSet<string>(entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry == null || string.IsNullOrWhiteSpace(entry.ChampionKey) || string.IsNullOrWhiteSpace(entry.SkinName)
                || string.IsNullOrWhiteSpace(entry.FileName) || !names.Add(entry.FileName)
                || entry.Size <= 0 || entry.Size > 256L * 1024 * 1024 || entry.SkinNum < 0
                || entry.Sha256 is not { Length: 64 } || entry.Sha256.AsSpan().ContainsAnyExcept(HexDigits))
                throw new InvalidDataException("皮肤索引条目无效或重复");
        }
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync) _snapshot = new(catalogPatch, entries);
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
        FileStream? resources = null;
        CancellationTokenSource? operation = null;
        string? preset = null;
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
            resources = OpenOperationLease(_workRoot);
            var snapshot = _snapshot;
            for (int attempt = 0; attempt < 2 && snapshot.Entries.Length == 0; attempt++)
            {
                await LoadCatalogAsync(token).ConfigureAwait(false);
                snapshot = _snapshot;
            }
            var selected = entries.ToArray();
            if (selected.Any(e => !snapshot.Entries.Contains(e))) return Fail("catalog", "所选皮肤不属于当前目录，请重新加载");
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
            async Task<CslolToolResult> RunIndexedAsync(IReadOnlyList<string> arguments, string output)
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
                // 首次工具调用即使报读取错误，也可能已经写出部分资源。重试必须从空目录开始。
                // 两个输出均在本次请求独占的临时目录内，退出时随临时目录一并清理。
                if (Directory.Exists(output))
                    Directory.Move(output, output + ".incomplete");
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
            using var store = _library is null ? new SkinPackageStore(_packagePath, _key) : null;
            var resolvedPackages = new ResolvedPackage[selected.Length];
            string[] artifactHashes = new string[selected.Length];
            for (int i = 0; i < selected.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                resolvedPackages[i] = await GetPackageAsync(store, selected[i], token).ConfigureAwait(false);
                artifactHashes[i] = await FileSha256Async(resolvedPackages[i].Path, token).ConfigureAwait(false);
            }
            string cacheKey = OverlayCacheKey(gamePath, selected, ignoreConflict, sourceSlot, artifactHashes);
            string cacheDir = OverlayCacheDirectory(selected, cacheKey);
            string cachedOverlay = Path.Combine(cacheDir, "overlay");
            string? champion = sourceSlot.HasValue ? selected[0].ChampionKey : null;
            var champions = selected.Select(e => e.ChampionKey).ToArray();
            var originalIndices = await Task.Run(() => CaptureChampionIndices(gamePath, champions, token), token)
                .ConfigureAwait(false);
            bool reuseOverlay = await Task.Run(() => OverlayCacheValid(cacheDir, cacheKey, gamePath, token)
                && ValidateOverlayOutput(cachedOverlay, token, champions), token).ConfigureAwait(false);
            if (!reuseOverlay && File.Exists(Path.Combine(cacheDir, "meta.json")))
                Status("覆盖层缓存与当前游戏资源不一致或无法核对，将重新生成。");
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
            var mods = new List<string>();
            for (int i = 0; i < selected.Length && !reuseOverlay; i++)
            {
                token.ThrowIfCancellationRequested();
                Status($"正在导入皮肤资源 {i + 1}/{selected.Length}：{selected[i].DisplayName}");
                string source;
                if (sourceSlot is int slot)
                {
                    Status($"正在读取完整资源包并适配 skin{slot}");
                    string archive = Path.Combine(preset, "slot.zip");
                    string package = resolvedPackages[i].Path;
                    int targetSlot = selected[i].LocalDefinitionSlot!.Value;
                    expected = await Task.Run(() => SkinPackBuilder.WriteSlotArchive(gamePath, selected[i].ChampionKey, slot,
                        targetSlot, package, Path.Combine(_toolsDir, "hashes.game.txt"), archive, token, effects), token).ConfigureAwait(false);
                    source = archive;
                }
                else source = resolvedPackages[i].Path;
                var mod = $"mod_{i}";
                var destination = Path.Combine(installed, mod);
                var imported = await RunIndexedAsync(["import", source, destination, $"--game:{gamePath}", "--noTFT"], destination).ConfigureAwait(false);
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
                var built = await RunIndexedAsync(args, overlay).ConfigureAwait(false);
                if (!built.Ok) return Fail("mkoverlay", built.Message);
                if (!ValidateOverlayOutput(overlay, token, champions))
                    return Fail("mkoverlay", "覆盖文件无效或缺少所选英雄资源，请核对游戏目录和资源版本。");
                EnsurePreparationAllowed();
            }
            // 无盘环境中工具可能已切到本地镜像。复核必须和构建使用同一份输入。
            Status(mirrorAttempted ? "正在按已校验的本地索引镜像核对资源。" : "正在按当前游戏目录核对资源。");
            SlotResourceReview? review = null;
            if (sourceSlot is int actualSlot)
            {
                if (!reuseOverlay)
                    SkinPackBuilder.VerifySlot(Path.Combine(overlay, "DATA", "FINAL", "Champions", champion + ".wad.client"), expected!, token);
                Status($"skin{actualSlot} 已核对 {expected!.Count} 个包内条目");
                review = await Task.Run(() => ReviewSlot(indexPath, overlay, selected[0].ChampionKey, actualSlot, token), token)
                    .ConfigureAwait(false);
                int matched = effects.Sum(x => x.Links.Count);
                int unresolved = effects.Sum(x => x.Unmatched.Count);
                int unknown = effects.Count(x => x.Issue != null);
                if (matched + unresolved + unknown > 0)
                    review = review with { EffectNote = $"特效新匹配 {matched}，未匹配 {unresolved}，未解析表 {unknown}" };
                Status($"skin{actualSlot} 资源核对：{review.Summary}");
                if (review.Removed > 0 || review.DefinitionChanged != true || review.Unconfirmed > 0 ||
                    effects.Any(a => a.Unmatched.Count > 0))
                {
                    if (reuseOverlay) File.Delete(Path.Combine(cacheDir, "meta.json"));
                    return new()
                    {
                        Stage = "slot-review",
                        Message = review.Summary + (effects.Any(a => a.Unmatched.Count > 0) ? "；特效未完整适配，已取消应用" : ""),
                        ResourceReview = review
                    };
                }
            }
            else
            {
                // 默认应用与选人阶段的原皮共用此分支。结构可读不代表目标英雄的资源发生变化。
                foreach (string hero in champions)
                {
                    token.ThrowIfCancellationRequested();
                    var check = await Task.Run(() => ReviewDefaultSlot(indexPath, overlay, hero, token), token).ConfigureAwait(false);
                    Status($"{hero} 原皮资源核对：{check.Summary}");
                    if (check.Removed > 0 || check.DefinitionChanged != true || check.Unconfirmed > 0)
                    {
                        if (reuseOverlay) File.Delete(Path.Combine(cacheDir, "meta.json"));
                        return new() { Stage = "slot-review", Message = $"{hero} 原皮资源未通过核对，已取消本次应用。{check.Summary}", ResourceReview = check };
                    }
                    if (champions.Length == 1) review = check;
                }
            }
            // 原盘可能在生成期间切换无盘快照，不能让旧输出带着新快照的校验记录进入缓存。
            foreach (var pair in originalIndices)
            {
                string current = Path.Combine(indexPath, "DATA", "FINAL", "Champions", pair.Key + ".wad.client");
                if (CslolGameIndexMirror.IndexFingerprint(current, token) != pair.Value ||
                    (mirrorAttempted && CslolGameIndexMirror.IndexFingerprint(Path.Combine(gamePath, "DATA", "FINAL",
                        "Champions", pair.Key + ".wad.client"), token) != pair.Value))
                    return Fail("source-changed", $"{pair.Key} 的游戏资源在准备期间已变更，请等待游戏更新完成后重新应用。");
            }
            if (reuseOverlay)
                WriteOverlayCacheMeta(cacheDir, cacheKey, selected, gamePath, indexPath, token, created: false, sourceSlot);
            else if (!string.Equals(cacheDir, _pinnedOverlay, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(cachedOverlay)) Directory.Delete(cachedOverlay, recursive: true);
                Directory.Move(overlay, cachedOverlay);
                if (expected != null) File.WriteAllText(proof, JsonSerializer.Serialize(new SlotProof(cacheKey, expected.Count, expected, effects)));
                WriteOverlayCacheMeta(cacheDir, cacheKey, selected, gamePath, indexPath, token, created: true, sourceSlot);
                overlay = cachedOverlay;
            }
            token.ThrowIfCancellationRequested();
            if (_gameRunning()) return Fail("game-running", "准备期间游戏已启动，请退出对局后重试");
            if (_memoryEnabled()) return Fail("engine-conflict", "内存换肤已启用，文件覆盖层未启动");
            StopOverlay();
            Status("正在启动文件换肤，等待进入对局");
            var session = await StartAndPinOverlayAsync(gamePath, overlay, overlay == cachedOverlay ? cacheDir : overlay,
                revision, token).ConfigureAwait(false);
            PruneOverlayCache();
            if (!session.IsRunning) return Fail("exited", $"换肤进程已提前退出（PID {session.Pid}），请查看运行诊断。");
            Status($"覆盖层已准备，等待游戏启动（PID {session.Pid}），尚未确认局内效果。");
            return new() { Ok = true, Stage = "waiting", Message = review == null ? "覆盖层已准备，等待游戏启动" : $"覆盖层已准备；{review.Summary}",
                ResourceReview = review, ImportedMods = mods.Count, OverlayPath = overlay, RunoverlayPid = session.Pid };
        }
        catch (OperationCanceledException) { return Fail("cancelled", "已取消文件换肤操作"); }
        catch (PreparationException error) { return Fail(error.Stage, error.Message); }
        catch (Exception error) { return Fail("exception", error.Message); }
        finally
        {
            // 取消后若进程拒绝退出，仍要保留它正在使用的临时目录。
            string pinned;
            lock (_sync) pinned = _pinnedOverlay;
            if (preset is not null && !string.Equals(pinned, Path.Combine(preset, "overlay"), StringComparison.OrdinalIgnoreCase))
            {
                try { if (Directory.Exists(preset)) Directory.Delete(preset, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            lock (_sync) { if (ReferenceEquals(_operation, operation)) _operation = null; }
            operation?.Dispose();
            resources?.Dispose();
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

    private static bool ValidateOverlayOutput(string overlay, CancellationToken token, params string[] champions)
    {
        try
        {
            var missing = champions.Select(key => key + ".wad.client").ToHashSet(StringComparer.OrdinalIgnoreCase);
            // 同一 chunk hash 可能同时存在于英雄 WAD 与地图/Global WAD；若 overlay 只改了其中一个，
            // 游戏跨 WAD 校验会失败（ALE-18967994 Inconsistent）。这里比较跨 WAD 的条目签名，提前拦截不完整覆盖层。
            var signatures = new Dictionary<ulong, (uint Size, uint Compressed, uint Type, ulong Checksum)>();
            foreach (string path in Directory.EnumerateFiles(overlay, "*.wad.client", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                var table = WadFile.Read(path);
                long length = new FileInfo(path).Length;
                long dataStart = WadFile.TocStart + (long)table.Count * WadFile.EntrySize;
                if (table.Entries.Any(chunk => chunk.CompressedSize != 0 &&
                    (chunk.Offset < dataStart || (long)chunk.Offset + chunk.CompressedSize > length))) return false;
                foreach (var chunk in table.Entries)
                {
                    if (chunk.CompressedSize == 0) continue;
                    var signature = (chunk.Size, chunk.CompressedSize, chunk.Type, chunk.Checksum);
                    if (signatures.TryGetValue(chunk.Hash, out var existing))
                    {
                        if (existing != signature) return false;
                    }
                    else signatures[chunk.Hash] = signature;
                }
                if (table.Count > 0) missing.Remove(Path.GetFileName(path));
            }
            return champions.Length > 0 && missing.Count == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        { return false; }
    }

    private sealed record SlotProof(string Key, int Count, Dictionary<ulong, byte[]> Files, List<SkinPackBuilder.FxAudit> Effects);

    private static Dictionary<string, string> CaptureChampionIndices(string game, string[] champions, CancellationToken token)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string hero in champions)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string path = Path.Combine(game, "DATA", "FINAL", "Champions", hero + ".wad.client");
                result[hero] = CslolGameIndexMirror.IndexFingerprint(path, token);
            }
            catch (Exception error) when (IsResourceError(error))
            {
                // 镜像兼容流程仍有机会读取原盘。最终复核必须能读到对应的英雄定义。
            }
        }
        return result;
    }

    private static SlotResourceReview ReviewDefaultSlot(string game, string overlay, string hero, CancellationToken token)
    {
        try { return ReviewSlot(game, overlay, hero, 0, token); }
        catch (Exception error) when (IsResourceError(error))
        {
            return new(0, null, null, 0, 1, 0) { EffectNote = $"原包比对未完成（{error.GetType().Name}）" };
        }
    }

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
    private string ResourceCacheIdentity()
    {
        static string Stamp(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}" : "-";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return "-"; }
        }
        return Stamp(_manifestPath) + "|" + Stamp(Path.Combine(_toolsDir, "hashes.game.txt")) + "|"
            + Stamp(Path.Combine(_toolsDir, "mod-tools.exe"));
    }

    private string OverlayCacheKey(string gamePath, CslolSkinEntry[] entries, bool ignoreConflict, int? sourceSlot = null,
        IReadOnlyList<string>? artifactHashes = null)
    {
        string payload = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath)).ToUpperInvariant()
            + "|" + (ignoreConflict ? "1" : "0") + "|" +
            string.Join(",", entries.Select(entry => $"{entry.ChampionKey}:{StampFor(gamePath, entry.ChampionKey)}:"
                + (entry.Sha256.Length > 0 ? entry.Sha256 : entry.FileName)))
            + "|resource:" + ResourceCacheIdentity();
        if (artifactHashes is not null) payload += "|artifacts:" + string.Join(",", artifactHashes);
        if (sourceSlot is int slot)
        {
            payload += $"|slot-dynamic-fx-v1:{slot}:{entries[0].LocalDefinitionSlot}";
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

    private static string StampFor(string gamePath, string championKey)
    {
        string wad = Path.Combine(gamePath, "DATA", "FINAL", "Champions", championKey + ".wad.client");
        try
        {
            var file = new FileInfo(wad);
            string champion = file.Exists ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}" : "0";
            return GameStamp(gamePath) + "|" + champion;
        }
        catch (IOException) { return GameStamp(gamePath) + "|0"; }
    }

    /// <summary>Readable cache folder: 英雄-皮肤-名称-短哈希, so the folder can be identified and managed by hand.</summary>
    private string OverlayCacheDirectory(CslolSkinEntry[] entries, string key)
    {
        string readable = string.Join("+", entries.Select(entry =>
            $"{Safe(entry.ChampionKey)}-{entry.SkinNum:D2}-{Safe(entry.SkinName)}"));
        if (readable.Length > 80) readable = readable[..80];
        return Path.Combine(_workRoot, "overlay-cache", $"{readable}-{key[..8]}");
    }

    // 网吧更新后的文件可能保留大小和时间。按实际输出清单核对原盘与缓存的目录及条目校验字段，
    // 同时覆盖英雄包与同一覆盖层引用的地图等资源。路径只来自本地枚举，不使用缓存清单中的路径。
    private static string OverlayIndexStamp(string directory, string source, CancellationToken token)
    {
        string overlay = Path.Combine(directory, "overlay");
        var records = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (string file in Directory.EnumerateFiles(overlay, "*.wad.client", options))
        {
            token.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(overlay, file);
            string original = Path.GetDirectoryName(relative) is "" or null
                ? Path.Combine(source, "DATA", "FINAL", "Champions", relative)
                : Path.Combine(source, relative);
            string input = CslolGameIndexMirror.IndexFingerprint(original, token);
            string output = CslolGameIndexMirror.IndexFingerprint(file, token);
            records.Add($"{relative.ToUpperInvariant()}|{new FileInfo(original).Length}|{input}|{new FileInfo(file).Length}|{output}");
        }
        if (records.Count == 0) throw new InvalidDataException("覆盖层没有可核对的资源。");
        records.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', records))));
    }

    private static bool OverlayCacheValid(string directory, string key, string source, CancellationToken token)
    {
        try
        {
            string meta = Path.Combine(directory, "meta.json");
            if (!File.Exists(meta) || !Directory.Exists(Path.Combine(directory, "overlay"))) return false;
            using var document = JsonDocument.Parse(File.ReadAllText(meta));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("key", out JsonElement value) && value.ValueKind == JsonValueKind.String &&
                string.Equals(value.GetString(), key, StringComparison.Ordinal) &&
                document.RootElement.TryGetProperty("indexStamp", out var stamp) && stamp.ValueKind == JsonValueKind.String &&
                string.Equals(stamp.GetString(), OverlayIndexStamp(directory, source, token), StringComparison.Ordinal);
        }
        catch (Exception error) when (IsResourceError(error)) { return false; }
    }

    /// <summary>Writes meta.json so the cache is self-describing and can be pruned by size/age.</summary>
    private void WriteOverlayCacheMeta(string directory, string key, CslolSkinEntry[] entries, string gamePath,
        string source, CancellationToken token, bool created, int? sourceSlot = null)
    {
        try
        {
            long bytes = 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                try { bytes += new FileInfo(file).Length; } catch (IOException) { }
            long createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string meta = Path.Combine(directory, "meta.json");
            string? indexStamp = null;
            if (!created)
            {
                using JsonDocument previous = JsonDocument.Parse(File.ReadAllText(meta));
                if (previous.RootElement.ValueKind != JsonValueKind.Object) return;
                if (previous.RootElement.TryGetProperty("indexStamp", out var stamp) && stamp.ValueKind == JsonValueKind.String)
                    indexStamp = stamp.GetString();
                if (previous.RootElement.TryGetProperty("createdAt", out JsonElement value) &&
                    value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long parsed)) createdAt = parsed;
            }
            else indexStamp = OverlayIndexStamp(directory, source, token);
            var payload = new
            {
                key,
                indexStamp,
                champion = entries.FirstOrDefault()?.ChampionKey ?? "",
                skinNum = entries.FirstOrDefault()?.SkinNum ?? 0,
                sourceSlot = sourceSlot ?? 0,
                name = string.Join(" + ", entries.Select(entry => entry.DisplayName)),
                game = GameStamp(gamePath),
                bytes,
                createdAt,
                lastUsedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            string temporary = meta + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(payload));
                File.Move(temporary, meta, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        catch (Exception error) when (IsResourceError(error))
        {
            Status($"无法保存覆盖层缓存校验记录（{error.GetType().Name}），下次将重新核对资源。");
        }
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
                    if (meta.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        if (meta.RootElement.TryGetProperty("lastUsedAt", out JsonElement used) &&
                            used.ValueKind == JsonValueKind.Number && used.TryGetInt64(out long parsed)) lastUsed = parsed;
                        if (meta.RootElement.TryGetProperty("game", out JsonElement stamp) &&
                            stamp.ValueKind == JsonValueKind.String) game = stamp.GetString() ?? "";
                    }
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
        catch (Exception error) when (IsResourceError(error) || error is InvalidOperationException)
        {
            Status("已跳过覆盖层缓存整理：" + error.Message);
        }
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
        if (IsRunning || _gameRunning())
            throw new InvalidOperationException("游戏或换肤进程运行中，已跳过缓存清理。");
        using var resources = OpenOperationLease(_workRoot, exclusive: true);
        foreach (string cacheName in new[] { "overlay-cache", "cache", "package-cache", "online-fantome-cache",
            "plskin-v2-cache", "local-patch-fantome", "local-packs", "champions", "chunks", "verified-packs", "profiles" })
        {
            string path = Path.Combine(_workRoot, cacheName);
            if (!Directory.Exists(path)) continue;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("缓存目录为链接，已跳过清理：" + cacheName);
            Directory.Delete(path, recursive: true);
        }
        Status("已清理换肤覆盖层缓存");
    }

    private async Task<ResolvedPackage> GetPackageAsync(SkinPackageStore? store, CslolSkinEntry entry, CancellationToken token)
    {
        if (_library is not null)
        {
            var relative = entry.FileName.Replace('/', Path.DirectorySeparatorChar);
            var options = new[] { Path.Combine(_library, relative), Path.Combine(_library, Safe(entry.ChampionKey), Safe(entry.SkinName), Safe(entry.DisplayName) + ".fantome") };
            foreach (var path in options)
                if (IsChild(_library, path) && File.Exists(path) && await VerifyAsync(path, entry, token).ConfigureAwait(false))
                    return new(path, "本地皮肤库（skinlib）");
            throw new InvalidDataException($"本地皮肤文件缺失或校验失败：{entry.DisplayName}");
        }
        var cache = Path.Combine(_workRoot, "package-cache", entry.Sha256.ToLowerInvariant() + ".fantome");
        if (File.Exists(cache) && await VerifyAsync(cache, entry, token).ConfigureAwait(false))
            return new(cache, "本地包缓存（package-cache）");
        var item = store!.Find(entry.FileName) ?? throw new InvalidDataException("加密包中不存在所选条目");
        await store.ExtractAsync(item, cache, token).ConfigureAwait(false);
        if (!await VerifyAsync(cache, entry, token).ConfigureAwait(false)) throw new InvalidDataException("皮肤资源 SHA256 校验失败");
        return new(cache, "传统 v1 加密包（skins.plskin）");
    }

    private static async Task<bool> VerifyAsync(string path, CslolSkinEntry entry, CancellationToken token)
    {
        if (new FileInfo(path).Length != entry.Size) return false;
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> FileSha256Async(string path, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
    }

    private async Task<ICslolOverlaySession> StartAndPinOverlayAsync(string gamePath, string overlay, string pinned,
        long revision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var lease = OpenOperationLease(_workRoot);
        ICslolOverlaySession session;
        try
        {
            session = await _runner.StartOverlayAsync(["runoverlay", overlay, overlay + ".config",
                $"--game:{gamePath}", "--opts:none"], Status, token).ConfigureAwait(false);
        }
        catch (OverlayStopException error)
        {
            lock (_sync) PinOverlay(error.Session, pinned, lease);
            throw;
        }
        catch { lease.Dispose(); throw; }
        lock (_sync)
        {
            // 先接管再响应取消。停止失败时保留进程和租约，供下次停止重试。
            PinOverlay(session, pinned, lease);
            if (token.IsCancellationRequested || revision != _revision || _disposed)
            {
                StopOverlay();
                throw new OperationCanceledException(token);
            }
        }
        return session;
    }

    private void PinOverlay(ICslolOverlaySession session, string overlay, FileStream lease)
    {
        _overlayLease = lease;
        _overlay = session;
        _pinnedOverlay = overlay;
        if (session is ICslolOverlayLifetime lifetime)
        {
            _ = lifetime.Exited.ContinueWith(_ => lease.Dispose(), CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private void StopOverlay()
    {
        lock (_sync)
        {
            _overlay?.Dispose();
            if (_overlay?.IsRunning == true) throw new IOException("换肤进程尚未退出，请重试停止。");
            _overlay = null;
            _pinnedOverlay = "";
            _overlayLease?.Dispose();
            _overlayLease = null;
        }
    }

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

internal interface ICslolOverlayLifetime
{
    Task Exited { get; }
    string LastReport { get; }
}

public interface ICslolToolRunner
{
    Task<CslolToolResult> RunAsync(IReadOnlyList<string> arguments, Action<string> status, CancellationToken token);

    Task<ICslolOverlaySession> StartOverlayAsync(IReadOnlyList<string> arguments, Action<string> status, CancellationToken token);
}
