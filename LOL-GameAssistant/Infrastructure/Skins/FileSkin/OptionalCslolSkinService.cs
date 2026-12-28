using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Helper;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>独立资源安装到用户目录，按版本切换；兼容已有程序目录中的完整资源。</summary>
public sealed class OptionalCslolSkinService : ICslolSkinService, IFileSkinResourceInstaller, IInstalledFileSkinResources, IDisposable
{
    private readonly string _bundled, _cache, _work, _sourceConfig;
    private readonly Func<bool> _memoryEnabled, _gameRunning;
    private readonly Func<HttpMessageHandler> _httpHandlerFactory;
    private readonly SemaphoreSlim _install = new(1, 1), _download = new(1, 1);
    private volatile CslolSkinService? _service;
    private readonly object _state = new();
    private CancellationTokenSource? _active;
    private long _revision;
    private int _stopping;
    private bool _disposed;
    // _install serializes changes to the overlay owner, including ordinary manual presets.
    private int? _manualSlot;
    private volatile ICslolOverlaySession? _intentOverlay;
    private volatile FileSkinEnvironmentSnapshot? _environment;
    private volatile FileSkinModePlan? _modePlan;
    private volatile CslolApplyResult? _lastApplyResult;

    private static readonly string[] Components = ["Data/Skins/manifest.json",
        "Tools/Cslol/hashes.game.txt", "Tools/Cslol/mod-tools.exe", "Tools/Cslol/cslol-dll.dll"];

    private static readonly string[] Required = ["Data/Skins/skins.plskin", .. Components];
    private static readonly HashSet<string> Allowed = new(Required.Concat([
        "Tools/Cslol/ritobin_cli.exe", "Tools/Cslol/wad-extract.exe", "Tools/Cslol/wad-make.exe",
        "Tools/Cslol/README.md", "Tools/Cslol/SHA256SUMS.json", "resource-version.json"]), StringComparer.Ordinal);

    public OptionalCslolSkinService(string bundled, string cache, string work, string sourceConfig,
        Func<bool> memoryEnabled, Func<bool>? gameRunning = null, Func<HttpMessageHandler>? httpHandlerFactory = null)
    {
        _bundled = bundled; _cache = cache; _work = work; _sourceConfig = sourceConfig;
        _memoryEnabled = memoryEnabled; _gameRunning = gameRunning ?? CslolSkinService.IsGameRunning;
        _httpHandlerFactory = httpHandlerFactory ?? (() => new HttpClientHandler { AllowAutoRedirect = false });
    }

    public event Action<string>? StatusChanged;
    internal Func<CancellationToken, Task<string?>>? ReadClientInstallDirectory { get; init; }

    public bool IsAvailable
    {
        get
        {
            try { return Service.IsAvailable; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException) { return false; }
        }
    }
    public bool IsRunning => _service?.IsRunning == true;
    internal bool HasIntentOverlay => _intentOverlay is { } owned && ReferenceEquals(owned, _service?.RunningOverlay);
    internal void ReportGamePhase(string phase)
    {
        if (!RuntimeDiagnostics.Enabled) return;
        var session = _service?.RunningOverlay;
        string source = ReferenceEquals(session, _intentOverlay) ? "选人自动" : "手动";
        string state = session is ICslolOverlayLifetime lifetime ? lifetime.LastReport : "没有工具状态";
        RuntimeDiagnostics.Report("游戏外换肤", phase, session == null ? "当前没有运行中的换肤进程。"
            : $"{source}，PID {session.Pid}，工具最近报告：{state}");
    }
    internal long StopVersion { get { lock (_state) return _revision; } }
    public IReadOnlyList<CslolSkinEntry> Catalog => _service?.Catalog ?? [];
    public string CatalogPatch => _service?.CatalogPatch ?? "";
    public FileSkinEnvironmentSnapshot? LastEnvironment => _environment;
    public FileSkinModePlan? ModePlan => _modePlan;
    public FileSkinLoadReport? LastLoadReport => _service?.LastLoadReport;
    public CslolApplyResult? LastApplyResult => _lastApplyResult;

    public async Task<FileSkinEnvironmentSnapshot?> RefreshEnvironmentAsync(string gamePath, CancellationToken cancellationToken = default)
    {
        string? directory = FileSkinGamePath.Resolve(gamePath, null);
        string root;
        try { root = ResolveRoot(); }
        catch (Exception error) when (CslolSkinService.IsResourceError(error) || error is ObjectDisposedException) { return null; }
        var snapshot = await Task.Run(() => FileSkinEnvironmentProbe.Probe(directory, root, _work, _gameRunning()), cancellationToken)
            .ConfigureAwait(false);
        var plan = FileSkinModePlanner.Create(snapshot);
        _environment = snapshot;
        _modePlan = plan;
        RuntimeDiagnostics.Report("游戏外换肤", "环境检测", $"{snapshot.StateText}；{plan.Summary}");
        return snapshot;
    }
    private CslolSkinService Service
    {
        get
        {
            lock (_state)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _service ??= CreateService(ResolveRoot());
            }
        }
    }

    private string ResolveRoot()
    {
        string pointer = Path.Combine(_cache, "current.txt");
        if (File.Exists(pointer))
        {
            string version = File.ReadAllText(pointer).Trim();
            if (Guid.TryParseExact(version, "N", out _))
            {
                string root = Path.Combine(_cache, version);
                if (Components.All(path => File.Exists(Path.Combine(root, path)))) return root;
            }
        }
        return _bundled;
    }

    private CslolSkinService CreateService(string root, bool validating = false)
    {
        string library = Path.Combine(root, "Data", "Skins", "skinlib");
        var service = new CslolSkinService(Path.Combine(root, "Tools", "Cslol"),
            Path.Combine(root, "Data", "Skins", "skins.plskin"), Path.Combine(root, "Data", "Skins", "manifest.json"),
            validating ? Path.Combine(root, "validation") : _work, localLibraryDir: Directory.Exists(library) ? library : null,
            memoryEnabled: _memoryEnabled, gameRunning: _gameRunning,
            packageProviders: new IFileSkinPackageProvider[]
            {
                new LocalPatchPackageProvider(Path.Combine(_work, "local-patch-fantome")),
                new PlskinV2PackageProvider(
                    Path.Combine(root, "Data", "Skins", "skins.plskin"),
                    Path.Combine(_work, "plskin-v2-cache")),
                new OnlineFantomePackageProvider(
                    Path.Combine(root, "Data", "Skins", "manifest.json"),
                    Path.Combine(_work, "online-fantome-cache"))
            });
        service.StatusChanged += text =>
        {
            // 页面可能已经关闭，进程退出和资源核对仍需出现在已启用的运行诊断中。
            if (!validating && RuntimeDiagnostics.Enabled && !text.StartsWith("正在建立本地索引镜像", StringComparison.Ordinal))
                RuntimeDiagnostics.Report("游戏外换肤", "运行状态", text);
            StatusChanged?.Invoke(text);
        };
        return service;
    }

    private void ResetService()
    {
        CslolSkinService? previous;
        lock (_state)
        {
            previous = _service;
            _service = null;
            _manualSlot = null;
            _intentOverlay = null;
            _environment = null;
            _modePlan = null;
            _lastApplyResult = null;
        }
        previous?.Dispose();
    }

    public async Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogAsync(CancellationToken cancellationToken = default)
    {
        await _install.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Service.LoadCatalogAsync(cancellationToken, requireAvailable: true).ConfigureAwait(false); }
        finally { _install.Release(); }
    }

    private static CslolApplyResult Stopped() => new() { Stage = "cancelled", Message = "操作已停止" };

    private async Task<CslolApplyResult?> CheckGamePathAsync(string gamePath, CancellationToken token)
    {
        if (ReadClientInstallDirectory is not { } read) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(1));
        var checkToken = deadline.Token;
        async Task<(string? Active, bool? Matches)> CompareAsync()
        {
            string? install = await read(checkToken).ConfigureAwait(false);
            checkToken.ThrowIfCancellationRequested();
            string? active = FileSkinGamePath.Resolve(install, null);
            if (active == null) return (null, null);
            string? selected = FileSkinGamePath.Resolve(gamePath, null);
            return (active, selected == null ? false : FileSkinGamePath.SameInstallation(selected, active));
        }

        string reason = "客户端未返回可用安装目录或无法确认路径别名";
        (string? Active, bool? Matches) check = default;
        try
        {
            // 盘符映射失效时文件系统查询也可能阻塞。超时只放弃只读核对，不修改已选目录。
            check = await Task.Run(CompareAsync, checkToken).WaitAsync(checkToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { reason = "客户端目录查询超时"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or ArgumentException)
        { reason = error.GetType().Name; }
        token.ThrowIfCancellationRequested();
        if (check.Matches == false)
        {
            string message = $"当前客户端使用 {check.Active}，与所选游戏目录不符，已取消应用。请在游戏外换肤页重新选择目录。";
            RuntimeDiagnostics.Report("游戏外换肤", "目录不符", message);
            StatusChanged?.Invoke(message);
            return new() { Stage = "game-path-mismatch", Message = message };
        }
        if (check.Matches == true) RuntimeDiagnostics.Report("游戏外换肤", "目录核对", "所选目录与当前客户端一致。");
        else RuntimeDiagnostics.Report("游戏外换肤", "目录未核对", $"{reason}，沿用已选游戏目录。");
        return null;
    }

    // 停止时立即取消在途操作，并使已经在 _install 前排队的旧请求失效。
    private async Task<T> RunExclusiveAsync<T>(Func<CancellationToken, Task<T>> run, T stopped, CancellationToken token)
    {
        long revision;
        lock (_state)
        {
            if (_disposed || _stopping != 0) return stopped;
            revision = _revision;
        }
        await _install.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            lock (_state)
            {
                if (_disposed || _stopping != 0 || revision != _revision) return stopped;
                _active = linked;
            }
            try { return await run(linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && linked.IsCancellationRequested) { return stopped; }
            finally { lock (_state) _active = null; }
        }
        finally { _install.Release(); }
    }

    public Task<CslolApplyResult> ApplyAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries,
        bool ignoreConflict = false, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async token =>
        {
            if (await CheckGamePathAsync(gamePath, token).ConfigureAwait(false) is { } mismatch) { _lastApplyResult = mismatch; return mismatch; }
            var result = await Service.ApplyAsync(gamePath, entries, ignoreConflict, token).ConfigureAwait(false);
            _lastApplyResult = result;
            if (result.Ok) { _manualSlot = null; _intentOverlay = null; }
            return result;
        }, Stopped(), cancellationToken);

    public Task<CslolApplyResult> ApplyForSlotAsync(string gamePath, CslolSkinEntry target, int sourceSlot,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async token =>
        {
            if (await CheckGamePathAsync(gamePath, token).ConfigureAwait(false) is { } mismatch) { _lastApplyResult = mismatch; return mismatch; }
            var result = await Service.ApplyForSlotAsync(gamePath, target, sourceSlot, token).ConfigureAwait(false);
            _lastApplyResult = result;
            if (result.Ok) { _manualSlot = sourceSlot; _intentOverlay = null; }
            return result;
        }, Stopped(), cancellationToken);

    public Task<CslolApplyResult?> ApplyChampionBaseAsync(string gamePath, CslolSkinEntry entry,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync<CslolApplyResult?>(async token =>
        {
            if (!IsAvailable || CslolSkinService.ResolveGameDirectory(gamePath) == null) return null;
            if (await CheckGamePathAsync(gamePath, token).ConfigureAwait(false) is { } mismatch) { _lastApplyResult = mismatch; return mismatch; }
            var result = await Service.ApplyChampionBaseAsync(gamePath, entry, token).ConfigureAwait(false);
            if (result?.Ok == true) { _manualSlot = null; _intentOverlay = null; }
            return result;
        }, Stopped(), cancellationToken);

    public Task<CslolApplyResult?> EnsureBaseAsync(string gamePath, CslolSkinEntry entry,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync<CslolApplyResult?>(async token =>
        {
            if (!IsAvailable || CslolSkinService.ResolveGameDirectory(gamePath) == null) return null;
            if (await CheckGamePathAsync(gamePath, token).ConfigureAwait(false) is { } mismatch) return mismatch;
            return await Service.EnsureBaseAsync(gamePath, entry, token).ConfigureAwait(false);
        }, Stopped(), cancellationToken);

    public Task<CslolApplyResult> ApplyFromIntentAsync(string gamePath, CslolSkinEntry target,
        CancellationToken cancellationToken = default, int sourceSlot = 0) =>
        ApplyPendingIntentAsync(gamePath, target, cancellationToken, sourceSlot, StopVersion);

    internal Task<CslolApplyResult> ApplyPendingIntentAsync(string gamePath, CslolSkinEntry target,
        CancellationToken cancellationToken, int sourceSlot, long stopVersion) =>
        RunExclusiveAsync(async token =>
        {
            if (stopVersion != StopVersion) return Stopped();
            if (_service?.RunningOverlay is { } running && !ReferenceEquals(running, _intentOverlay))
            {
                string source = _manualSlot is int slot ? $"手动 skin{slot} 覆盖层" : "手动预设";
                string message = $"正在使用{source}，已跳过自动选择。可先停止运行，再重新选择。";
                StatusChanged?.Invoke(message);
                return new CslolApplyResult { Stage = "manual-slot-active", Message = message };
            }
            if (await CheckGamePathAsync(gamePath, token).ConfigureAwait(false) is { } mismatch) return mismatch;
            _manualSlot = null;
            try
            {
                var applied = sourceSlot == 0
                    ? await Service.ApplyAsync(gamePath, [target], cancellationToken: token).ConfigureAwait(false)
                    : await Service.ApplyForSlotAsync(gamePath, target, sourceSlot, token).ConfigureAwait(false);
                _lastApplyResult = applied;
                return applied;
            }
            finally
            {
                // 取消期间停止失败时也要记住实际进程，供退选重试，不能误停后来替换它的手动预设。
                _intentOverlay = _service?.RunningOverlay;
            }
        }, Stopped(), cancellationToken);

    public async Task ReleaseIntentOverlayAsync(CancellationToken cancellationToken = default)
    {
        await _install.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!HasIntentOverlay || _gameRunning()) return;
            var result = await StopLockedAsync().ConfigureAwait(false);
            if (!result.Ok) throw new InvalidOperationException(result.Message);
        }
        finally { _install.Release(); }
    }

    public async Task<CslolApplyResult> StopAsync()
    {
        lock (_state)
        {
            _revision++;
            _stopping++;
            if (_active != null) _ = _active.CancelAsync();
        }
        try
        {
            await _install.WaitAsync().ConfigureAwait(false);
            try { return await StopLockedAsync().ConfigureAwait(false); }
            finally { _install.Release(); }
        }
        finally { lock (_state) _stopping--; }
    }

    private async Task<CslolApplyResult> StopLockedAsync()
    {
        var result = _service is { } service ? await service.StopAsync().ConfigureAwait(false)
            : new CslolApplyResult { Ok = true, Stage = "stopped", Message = "已停止" };
        if (!result.Ok) return result;
        if (IsRunning) return new() { Stage = "stop", Message = "换肤进程尚未退出，请稍后重试。" };
        _manualSlot = null;
        _intentOverlay = null;
        return result;
    }

    public (int Count, long Bytes, string Path) GetOverlayCacheInfo() => _service?.GetOverlayCacheInfo() ?? (0, 0, "");

    public void ClearOverlayCache()
    {
        EnsureRegularPath(_work);
        Service.ClearOverlayCache();
    }

    public Task<bool> PrewarmAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(token => _service?.PrewarmAsync(gamePath, entries, token) ?? Task.FromResult(false), false, cancellationToken);

    // Do not expose the experimental WAD rewrite (or its prewarm) through the production service.

    public Task ImportResourcesAsync(string archive, CancellationToken token = default) => ImportCoreAsync(archive, null, token);

    private async Task ImportCoreAsync(string archive, FileSkinResourceRelease? release, CancellationToken token)
    {
        await _install.WaitAsync(token).ConfigureAwait(false);
        string staging = Path.Combine(_cache, Guid.NewGuid().ToString("N"));
        bool committed = false;
        try
        {
            if (_gameRunning() || IsRunning) throw new InvalidOperationException("请先退出对局并停止文件换肤，再安装资源。");
            Directory.CreateDirectory(_cache);
            await using var lease = new FileStream(Path.Combine(_cache, "install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            using var resources = CslolSkinService.OpenLibraryLease(_work, exclusive: true);
            using var zip = ZipFile.OpenRead(archive);
            if (zip.Entries.Count > Allowed.Count + 1) throw new InvalidDataException("资源包包含额外文件。");
            var indexEntry = zip.GetEntry("resource-files.json") ?? throw new InvalidDataException("资源包缺少校验清单。");
            if (indexEntry.Length > 65536) throw new InvalidDataException("资源清单过大。");
            using var indexStream = indexEntry.Open();
            var index = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(indexStream, cancellationToken: token).ConfigureAwait(false)
                ?? throw new InvalidDataException("资源清单无效。");
            if (!Required.All(index.ContainsKey) || index.Keys.Any(path => !Allowed.Contains(path)) || zip.Entries.Any(entry => entry.FullName != "resource-files.json" && !index.ContainsKey(entry.FullName))
                || zip.Entries.Select(entry => entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != zip.Entries.Count)
                throw new InvalidDataException("资源清单不完整或包含不支持的路径。");
            long total = 0;
            Directory.CreateDirectory(staging);
            foreach (var (path, expected) in index)
            {
                token.ThrowIfCancellationRequested();
                var entry = zip.GetEntry(path) ?? throw new InvalidDataException("资源包缺少文件：" + path);
                total += entry.Length;
                if (entry.Length <= 0 || total > 2L * 1024 * 1024 * 1024 || expected is null || expected.Length != 64 || !expected.All(Uri.IsHexDigit))
                    throw new InvalidDataException("资源大小或校验值无效。");
                StatusChanged?.Invoke("正在安装资源：" + Path.GetFileName(path));
                string destination = Path.Combine(staging, path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using (var input = entry.Open())
                await using (var output = File.Create(destination))
                {
                    byte[] buffer = new byte[81920]; long written = 0; int count;
                    while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        written += count;
                        if (written > entry.Length) throw new InvalidDataException("资源解压大小超过声明长度。");
                        await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    }
                    if (written != entry.Length) throw new InvalidDataException("资源包已截断。");
                }
                await using var file = File.OpenRead(destination);
                string actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("资源校验失败：" + path);
            }
            if (release == null)
            {
                string version = "legacy", patch = "";
                string versionFile = Path.Combine(staging, "resource-version.json");
                if (File.Exists(versionFile))
                {
                    if (new FileInfo(versionFile).Length > 4096) throw new InvalidDataException("资源版本信息过大。");
                    using var metadata = JsonDocument.Parse(await File.ReadAllTextAsync(versionFile, token).ConfigureAwait(false));
                    version = metadata.RootElement.GetProperty("version").GetString() ?? "legacy";
                    patch = metadata.RootElement.GetProperty("gamePatch").GetString() ?? "";
                    if (version.Length > 64 || patch.Length > 32) throw new InvalidDataException("资源版本信息无效。");
                }
                await using var zipStream = File.OpenRead(archive);
                release = new(version, patch, Convert.ToHexString(await SHA256.HashDataAsync(zipStream, token).ConfigureAwait(false)), []);
            }
            if (release != null) await File.WriteAllTextAsync(Path.Combine(staging, "installed-resource.json"), JsonSerializer.Serialize(release), token).ConfigureAwait(false);
            using (var validation = CreateService(staging, validating: true)) await validation.LoadCatalogAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_gameRunning() || IsRunning) throw new InvalidOperationException("对局已启动，资源安装已取消，请退出对局后重试。");
            string pointer = Path.Combine(_cache, "current.txt");
            string previous = File.Exists(pointer) ? File.ReadAllText(pointer).Trim() : "";
            string temporary = pointer + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, Path.GetFileName(staging));
            File.Move(temporary, pointer, true);
            committed = true;
            ResetService();
            CleanupVersions(Path.GetFileName(staging), previous);
            StatusChanged?.Invoke("换肤资源安装完成，后续更新主程序无需重复下载。");
        }
        finally
        {
            try { if (!committed && Directory.Exists(staging)) Directory.Delete(staging, true); }
            finally { _install.Release(); }
        }
    }

    public string ResourceDirectory
    {
        get
        {
            string root = ResolveRoot();
            return Components.All(path => File.Exists(Path.Combine(root, path))) ? root : _cache;
        }
    }

    public bool CanUninstallResources
    {
        get
        {
            try
            {
                return File.Exists(Path.Combine(_work, "verified-packs", "selection.json")) ||
                    (Directory.Exists(_cache) && ManagedInstallDirectories().Any()) ||
                    HasLocalPackages();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public async Task UninstallResourcesAsync(CancellationToken token = default, IProgress<PackRemovalProgress>? progress = null)
    {
        await _download.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _install.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_gameRunning() || IsRunning)
                    throw new InvalidOperationException("请退出对局并停止文件换肤后再卸载皮肤包。");
                string library = Path.Combine(_work, "verified-packs");
                EnsureRegularPath(_cache);
                EnsureRegularPath(library);
                Directory.CreateDirectory(_cache);
                Directory.CreateDirectory(library);
                string installLock = Path.Combine(_cache, "install.lock");
                string buildLock = Path.Combine(library, "build.lock");
                EnsureRegularPath(installLock);
                EnsureRegularPath(buildLock);
                await using var lease = new FileStream(installLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                await using var build = File.Open(buildLock, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                var downloads = ManagedInstallDirectories().Select(dir => Path.Combine(dir, "Data", "Skins", "skins.plskin")).ToArray();
                foreach (var path in downloads) EnsureRegularPath(path);
                var local = new List<string>();
                long last = Environment.TickCount64;
                progress?.Report(new(0, 0, "扫描皮肤包"));
                foreach (string file in LocalPackFiles(token))
                {
                    local.Add(file);
                    if (Environment.TickCount64 - last < 150) continue;
                    last = Environment.TickCount64;
                    progress?.Report(new(local.Count, 0, "扫描皮肤包"));
                }
                int total = downloads.Length + local.Count + local.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                int done = 0;
                var sync = new object();
                void Advance(int count)
                {
                    lock (sync)
                    {
                        done += count;
                        if (done != total && Environment.TickCount64 - last < 150) return;
                        last = Environment.TickCount64;
                        progress?.Report(new(done, total, done < downloads.Length + local.Count ? "删除皮肤包" : "清理空目录"));
                    }
                }
                string selection = Path.Combine(library, "selection.json");
                EnsureRegularPath(selection);
                token.ThrowIfCancellationRequested();
                if (_gameRunning() || IsRunning)
                    throw new InvalidOperationException("请退出对局并停止文件换肤后再卸载皮肤包。");
                ResetService();
                // Keep current.txt, component paths and reports; only unpublish the generated library.
                File.Delete(selection);
                progress?.Report(new(0, total, "删除皮肤包"));
                foreach (string path in downloads) { File.Delete(path); Advance(1); }
                try { PackAudit.DeletePacks(local, Advance); }
                catch (AggregateException error) { throw new IOException(error.GetBaseException().Message, error); }
                StatusChanged?.Invoke("已卸载皮肤包，生成工具和索引已保留。");
            }
            finally { _install.Release(); }
        }
        finally { _download.Release(); }
    }

    private IEnumerable<string> ManagedInstallDirectories() =>
        Directory.EnumerateDirectories(_cache).Where(directory =>
            Guid.TryParseExact(Path.GetFileName(directory), "N", out _) &&
            (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0 &&
            File.Exists(Path.Combine(directory, "installed-resource.json")) &&
            Required.All(path => File.Exists(Path.Combine(directory, path))));

    internal static void EnsureRegularPath(string path)
    {
        for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
            if ((File.Exists(part) || Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("资源目录或文件包含链接，无法操作：" + part);
    }

    private bool HasLocalPackages()
    {
        // The button is queried on the UI thread. Avoid rescanning every historical release.
        foreach (string root in new[] { Path.Combine(_work, "local-packs"), Path.Combine(_work, "verified-packs", "cache") })
        {
            if (!Directory.Exists(root)) continue;
            EnsureRegularPath(root);
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2,
                AttributesToSkip = FileAttributes.ReparsePoint };
            if (Directory.EnumerateFiles(root, "*.wad.client", options).Any()) return true;
        }
        return false;
    }

    private IEnumerable<string> LocalPackFiles(CancellationToken token)
    {
        string library = Path.Combine(_work, "verified-packs");
        var versions = PackAudit.PlainFolders(library)
            .Where(dir => PackAudit.IsVersion(dir.Name) && File.Exists(Path.Combine(dir.FullName, "version.json")))
            .Select(dir => dir.FullName);
        foreach (string root in versions.Prepend(Path.Combine(_work, "local-packs")))
        {
            EnsureRegularPath(root);
            foreach (string path in PackAudit.PackFiles(root, token)) yield return path;
        }
        foreach (var cache in PackAudit.PlainFolders(Path.Combine(library, "cache")))
        {
            if (cache.Name.Length != 64 || !cache.Name.All(Uri.IsHexDigit)) continue;
            foreach (var file in cache.EnumerateFiles("*.wad.client*"))
            {
                token.ThrowIfCancellationRequested();
                int dot = file.Name.IndexOf('.');
                if (dot <= 0 || !file.Name[..dot].All(char.IsAsciiDigit) ||
                    file.Name[dot..] is not (".wad.client" or ".wad.client.json")) continue;
                PackAudit.RejectLink(file);
                yield return file.FullName;
            }
        }
    }

    private void CleanupVersions(string current, string previous)
    {
        try { CleanupVersionsCore(current, previous); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { StatusChanged?.Invoke("资源已安装，旧文件暂时无法清理：" + error.Message); }
    }

    private void CleanupVersionsCore(string current, string previous)
    {
        foreach (string directory in Directory.EnumerateDirectories(_cache))
        {
            string name = Path.GetFileName(directory);
            // 仅清理本安装器管理的直接子目录，保留当前与前一版；不跟随目录链接。
            if (name == current || name == previous || !Guid.TryParseExact(name, "N", out _)
                || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0
                || !Required.All(path => File.Exists(Path.Combine(directory, path)))) continue;
            try { Directory.Delete(directory, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { StatusChanged?.Invoke("旧资源暂时无法清理：" + error.Message); }
        }
        foreach (string file in Directory.EnumerateFiles(_cache, "*.download"))
            if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7))
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public async Task<FileSkinResourceUpdate?> CheckForUpdatesAsync(CancellationToken token = default)
    {
        using var handler = _httpHandlerFactory();
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("sc-assistant/1.0");
        var (release, online, message, _) = await ResolveReleaseAsync(http, token).ConfigureAwait(false);
        FileSkinResourceRelease? installed = null;
        string root = ResolveRoot();
        string marker = Path.Combine(root, "installed-resource.json");
        try
        {
            if (File.Exists(marker) && new FileInfo(marker).Length <= 65536)
                installed = JsonSerializer.Deserialize<FileSkinResourceRelease>(await File.ReadAllTextAsync(marker, token).ConfigureAwait(false), FileSkinResourceTransfer.Json);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        bool available = IsAvailable;
        if (!available && Components.All(path => File.Exists(Path.Combine(root, path))))
            return new(release, "已保留生成组件，可直接生成皮肤包", true, online, message);
        return new(release, installed?.Version ?? (available ? "已有资源（版本未知）" : "未安装"),
            !available || !string.Equals(installed?.Sha256, release.Sha256, StringComparison.OrdinalIgnoreCase), online, message);
    }

    private async Task<(FileSkinResourceRelease Release, bool Online, string Message, bool AllowHttp)> ResolveReleaseAsync(HttpClient http, CancellationToken token)
    {
        if (new FileInfo(_sourceConfig).Length > 65536) throw new InvalidDataException("资源下载配置过大。");
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(_sourceConfig, token).ConfigureAwait(false));
        var root = config.RootElement;
        if (!root.TryGetProperty("fileSkinResources", out var source)) throw new InvalidOperationException("尚未配置换肤资源下载地址。");
        bool allowHttp = root.TryGetProperty("allowHttp", out var allow) && allow.ValueKind == JsonValueKind.True;
        var options = FileSkinResourceTransfer.Json;
        // 兼容旧配置；有版本元数据后，主程序更新不再决定资源版本。
        var baseline = source.Deserialize<FileSkinResourceRelease>(options) ?? throw new InvalidDataException("资源配置为空。");
        baseline = baseline with { Version = string.IsNullOrWhiteSpace(baseline.Version) ? "legacy" : baseline.Version, GamePatch = baseline.GamePatch ?? "" };
        FileSkinResourceTransfer.Validate(baseline, allowHttp);
        string cached = Path.Combine(_cache, "latest-resource.json");
        try
        {
            if (File.Exists(cached) && new FileInfo(cached).Length <= 65536)
            {
                var previous = FileSkinResourceTransfer.Validate(JsonSerializer.Deserialize<FileSkinResourceRelease>(await File.ReadAllTextAsync(cached, token).ConfigureAwait(false), options)!, allowHttp);
                if (!Version.TryParse(baseline.Version, out var configured) ||
                    Version.TryParse(previous.Version, out var cachedVersion) && cachedVersion >= configured)
                    baseline = previous;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        // 在线源失效或缓存被清理时，也不能把已安装的新资源降级到程序内置旧版本。
        try
        {
            string installedFile = Path.Combine(ResolveRoot(), "installed-resource.json");
            if (File.Exists(installedFile) && new FileInfo(installedFile).Length <= 65536)
            {
                var installed = FileSkinResourceTransfer.Validate(JsonSerializer.Deserialize<FileSkinResourceRelease>(await File.ReadAllTextAsync(installedFile, token).ConfigureAwait(false), options)!, allowHttp);
                if (Version.TryParse(installed.Version, out var installedVersion) && (!Version.TryParse(baseline.Version, out var baseVersion) || installedVersion > baseVersion)) baseline = installed;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) { }
        var transfer = new FileSkinResourceTransfer(http, allowHttp, text => StatusChanged?.Invoke(text));
        bool hasRemote = false;
        if (source.TryGetProperty("manifestUrls", out var manifests))
        {
            if (manifests.ValueKind != JsonValueKind.Array || manifests.GetArrayLength() > 8) throw new InvalidDataException("资源版本清单地址无效。");
            foreach (var address in manifests.EnumerateArray())
            {
                hasRemote = true;
                if (!Uri.TryCreate(address.GetString(), UriKind.Absolute, out var uri) || !FileSkinResourceTransfer.ValidUri(uri, allowHttp)) throw new InvalidDataException("资源版本清单地址无效。");
                try
                {
                    var release = await transfer.ReadManifestAsync(uri.AbsoluteUri, token).ConfigureAwait(false);
                    // 不让旧镜像回退已知资源版本；版本使用数字点分格式。
                    if (Version.TryParse(baseline.Version, out var known) && Version.TryParse(release.Version, out var incoming) && incoming < known)
                        throw new InvalidDataException("备用源资源版本落后于本地记录。");
                    Directory.CreateDirectory(_cache);
                    string temporary = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try { await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(release), token).ConfigureAwait(false); File.Move(temporary, cached, true); }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                    return (release, true, "已检查在线资源版本", allowHttp);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException)
                { StatusChanged?.Invoke("版本源暂不可用，尝试备用清单。"); }
            }
        }
        return (baseline, false, hasRemote ? "在线检查失败，使用上次记录或内置资源版本" : "使用内置资源版本，尚未配置在线清单", allowHttp);
    }

    public async Task DownloadResourcesAsync(CancellationToken token = default, bool preferGitHub = false,
        IProgress<FileSkinResourceDownloadProgress>? progress = null)
    {
        await _download.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_gameRunning() || IsRunning) throw new InvalidOperationException("请退出对局并停止文件换肤后再更新资源。");
            Directory.CreateDirectory(_cache);
            // 跨进程互斥，防止两个助手同时修改续传文件或切换资源。
            await using var lease = new FileStream(Path.Combine(_cache, "download.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            using var handler = _httpHandlerFactory();
            using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("sc-assistant/1.0");
            var (release, _, message, allowHttp) = await ResolveReleaseAsync(http, token).ConfigureAwait(false);
            StatusChanged?.Invoke(message);
            progress?.Report(new(0, release.Size > 0 ? release.Size : null, "准备下载"));
            string installedMarker = Path.Combine(ResolveRoot(), "installed-resource.json");
            if (Required.All(path => File.Exists(Path.Combine(ResolveRoot(), path))) && File.Exists(installedMarker) && new FileInfo(installedMarker).Length <= 65536)
            {
                try
                {
                    var installed = JsonSerializer.Deserialize<FileSkinResourceRelease>(await File.ReadAllTextAsync(installedMarker, token).ConfigureAwait(false), FileSkinResourceTransfer.Json);
                    if (string.Equals(installed?.Sha256, release.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        progress?.Report(new(release.Size, release.Size > 0 ? release.Size : null, "资源已安装"));
                        StatusChanged?.Invoke("换肤资源已是当前可用版本，无需重复下载。"); return;
                    }
                }
                catch (Exception error) when (error is IOException or JsonException) { }
            }
            string download = Path.Combine(_cache, release.Sha256.ToLowerInvariant() + ".download");
            var transfer = new FileSkinResourceTransfer(http, allowHttp, text => StatusChanged?.Invoke(text),
                reportProgress: value => progress?.Report(value));
            await transfer.DownloadAsync(release, download, preferGitHub, token).ConfigureAwait(false);
            await ImportCoreAsync(download, release, token).ConfigureAwait(false);
            try { File.Delete(download); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { StatusChanged?.Invoke("资源已安装，下载缓存稍后清理：" + error.Message); }
        }
        finally { _download.Release(); }
    }

    public void Dispose()
    {
        lock (_state)
        {
            _disposed = true;
            _revision++;
            if (_active != null) _ = _active.CancelAsync();
        }
        _service?.Dispose();
    }
}
