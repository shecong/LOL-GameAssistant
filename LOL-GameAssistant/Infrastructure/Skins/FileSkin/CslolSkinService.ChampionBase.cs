using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 英雄基座换肤：每个英雄只保留一份完整 WAD，换皮肤时把该皮肤的 1–2 个 chunk 追加进去。
/// 取代「一次点击重建一整份 overlay」的旧路径，失败时由调用方回退。
/// </summary>
public sealed partial class CslolSkinService
{
    private const long BaseBudgetBytes = 2L * 1024 * 1024 * 1024;
    /// <summary>基座追加量超过这个值就整份重建，避免反复换肤把文件撑到几百 MB。</summary>
    private const long MaxAppendedBytes = 192L * 1024 * 1024;

    /// <summary>
    /// 实验开关：LGA_CSLOL_HOT=1 时，同目录基座已在注入中就不再重启 runoverlay，切换只改文件。
    /// 需要实测注入端是否在游戏启动时才打开 overlay；默认关闭，走"改完重启"的保守路径。
    /// </summary>
    private static readonly bool HotPatchWithoutRestart =
        string.Equals(Environment.GetEnvironmentVariable("LGA_CSLOL_HOT"), "1", StringComparison.Ordinal);

    private ChampionBaseStore? _bases;
    private string _fastKey = "";

    private ChampionBaseStore Bases => _bases ??= new ChampionBaseStore(Path.Combine(_workRoot, "champions"));

    public async Task<CslolApplyResult?> ApplyChampionBaseAsync(string gamePath, CslolSkinEntry entry,
        CancellationToken cancellationToken = default)
    {
        if (PackAudit.Selected(_workRoot) != null) return await ApplyAsync(gamePath, [entry], true, cancellationToken).ConfigureAwait(false);
        long revision; lock (_sync) revision = _revision;
        bool acquired = false;
        CancellationTokenSource? operation = null;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); acquired = true;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (revision != _revision) return Fail("cancelled", "操作已停止");
                _operation = operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            }
            CancellationToken token = operation.Token;

            if (!IsAvailable) return Fail("precheck", "文件换肤组件或皮肤资源缺失");
            gamePath = ResolveGameDirectory(gamePath) ?? "";
            if (gamePath.Length == 0) return Fail("precheck", "请选择包含 League of Legends.exe 和 DATA 的 Game 目录");
            if (_gameRunning()) return Fail("game-running", "请先退出对局，应用文件皮肤后再进入游戏");
            if (_memoryEnabled()) return Fail("engine-conflict", "请先关闭内存换肤引擎");
            if (entry.ChampionKey.Length == 0) return null;
            using var resources = OpenLibraryLease(_workRoot);
            if (_catalog.Length == 0) await LoadCatalogAsync(token).ConfigureAwait(false);
            if (!_catalog.Contains(entry)) return Fail("catalog", "所选皮肤不属于当前目录，请重新加载");
            try { await GameSkinLoaderIsolation.DisableResourceLoaderAsync(gamePath, _gameRunning, token).ConfigureAwait(false); }
            catch (IOException error) { return Fail("loader-conflict", error.Message); }

            string key = entry.ChampionKey + ":" + entry.Sha256 + ":" + LocalPackStamp(entry.ChampionKey, LocalPackKey(entry));
            string stamp = StampFor(gamePath, entry.ChampionKey);
            ChampionBase? info = Bases.Read(entry.ChampionKey);
            if (info is not null && !info.Matches(stamp)) info = null;
            if (info is not null && !ValidateOverlayOutput(info.OverlayDirectory, token, entry.ChampionKey)) info = null;
            if (info is not null && info.BytesAppended > MaxAppendedBytes)
            {
                Status($"基座已追加 {info.BytesAppended / 1048576d:F0} MB，超过阈值，重建一次");
                info = null;
            }

            if (info is not null && _fastKey == key && _overlay is { IsRunning: true } &&
                string.Equals(_pinnedOverlay, info.OverlayDirectory, StringComparison.OrdinalIgnoreCase))
                return new() { Ok = true, Stage = "cached", Message = "已是当前皮肤", OverlayPath = info.OverlayDirectory, RunoverlayPid = _overlay.Pid };

            string staging = Path.Combine(_workRoot, "champions", "_staging", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                string toolGame = gamePath;
                void EnsureAllowed()
                {
                    token.ThrowIfCancellationRequested();
                    if (_gameRunning()) throw new PreparationException("game-running", "准备期间游戏已启动，请退出对局后重试");
                    if (_memoryEnabled()) throw new PreparationException("engine-conflict", "内存换肤已启用，文件覆盖层未启动");
                }
                IReadOnlyList<string> WithGame(IReadOnlyList<string> arguments) => arguments
                    .Select(arg => arg.StartsWith("--game:", StringComparison.Ordinal) ? "--game:" + toolGame : arg).ToArray();
                async Task<CslolToolResult> RunAsync(IReadOnlyList<string> arguments)
                {
                    EnsureAllowed();
                    CslolToolResult result = await _runner.RunAsync(WithGame(arguments), Status, token).ConfigureAwait(false);
                    if (!HasGameReadFailure(result)) return result;
                    EnsureAllowed();
                    Status("游戏资源读取失败，正在尝试本地索引镜像兼容（无盘/虚拟盘 IO）");
                    toolGame = await _indexMirror.PrepareAsync(gamePath, Status, token).ConfigureAwait(false);
                    EnsureAllowed();
                    result = await _runner.RunAsync(WithGame(arguments), Status, token).ConfigureAwait(false);
                    if (HasGameReadFailure(result))
                        throw new PreparationException("index-mirror", "本地镜像仍无法读取游戏资源，请检查资源版本、文件权限和磁盘状态。\n" + result.Message);
                    return result;
                }

                string installed = Path.Combine(staging, "installed");
                bool rebuild = info is null;
                List<string> modWads = await ImportEntryAsync(entry, installed, RunAsync, token, rebuild).ConfigureAwait(false);
                int patchedCount = 0;
                long appendedBytes = 0;
                _fastKey = "";
                if (!rebuild)
                {
                    Status($"正在写入 {entry.DisplayName}");
                    foreach (string modWad in modWads)
                    {
                        token.ThrowIfCancellationRequested();
                        string? target = FindOverlayWad(info!.OverlayDirectory, Path.GetFileName(modWad));
                        if (target is null) { rebuild = true; break; }
                        WadPatchResult patch = WadPatcher.Apply(target, WadPatcher.ReadChunks(modWad));
                        if (!patch.Ok) { rebuild = true; break; }
                        patchedCount += patch.Patched;
                        appendedBytes += patch.BytesAppended;
                    }
                }

                if (rebuild)
                {
                    if (!Directory.Exists(Path.Combine(installed, "mod_0", "WAD")))
                        modWads = await ImportEntryAsync(entry, installed, RunAsync, token, forBuild: true).ConfigureAwait(false);
                    Status($"首次为该英雄建立覆盖层基座：{entry.DisplayName}");
                    string candidate = Path.Combine(staging, "overlay");
                    CslolToolResult built = await RunAsync(["mkoverlay", installed, candidate,
                        "--game:" + toolGame, "--mods:mod_0", "--ignoreConflict"]).ConfigureAwait(false);
                    if (!built.Ok) return Fail("mkoverlay", built.Message);
                    if (!ValidateOverlayOutput(candidate, token, entry.ChampionKey))
                        return Fail("mkoverlay", "基座未生成有效的英雄覆盖文件，不能预挂载");
                    EnsureAllowed();
                    info = Bases.Publish(entry.ChampionKey, stamp, entry.Sha256, entry.FileName, candidate);
                    patchedCount = 0;
                    appendedBytes = 0;
                }

                // 该皮肤专属的本地完整包最后写：它带来的 HUD/粒子 chunk 要盖住薄包的定义。
                (int localPatched, long localAppended, int localSkipped) = await ApplyLocalPacksAsync(info!, entry, token).ConfigureAwait(false);
                patchedCount += localPatched;
                appendedBytes += localAppended;
                if (localSkipped > 0)
                    return Fail("local-pack", $"本地皮肤包未完整应用：{localSkipped} 项与当前版本不匹配或写入失败。请重新生成/更新皮肤包后再试。");

                EnsureAllowed();
                Status("正在启动文件换肤，等待进入对局");
                ICslolOverlaySession session = await StartOverlayOnAsync(gamePath, info!.OverlayDirectory, revision, token).ConfigureAwait(false);
                _fastKey = key;
                try
                {
                    info = Bases.Record(info, patchedCount, appendedBytes);
                    Bases.CleanupPrevious(info, _pinnedOverlay);
                    Bases.Prune(BaseBudgetBytes, entry.ChampionKey);
                }
                catch (Exception error) when (IsResourceError(error) || error is InvalidOperationException or ArgumentException)
                {
                    Status("已跳过英雄缓存整理：" + error.Message);
                }

                return new()
                {
                    Ok = true,
                    Stage = rebuild ? "base" : "patched",
                    Message = rebuild
                        ? $"已建立 {entry.ChampionKey} 基座并预挂载 {entry.DisplayName}"
                        : $"已写入 {entry.DisplayName}（{patchedCount} 个 chunk，{appendedBytes} 字节）",
                    ImportedMods = modWads.Count,
                    OverlayPath = info.OverlayDirectory,
                    RunoverlayPid = session.Pid
                };
            }
            finally
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) { return Fail("cancelled", "已取消文件换肤操作"); }
        catch (PreparationException error) { return Fail(error.Stage, error.Message); }
        catch (Exception error) { return Fail("exception", error.Message); }
        finally
        {
            lock (_sync) { if (ReferenceEquals(_operation, operation)) _operation = null; }
            operation?.Dispose();
            if (acquired) _gate.Release();
        }
    }

    /// <summary>基座版本戳：游戏 exe + 本英雄 WAD，热修只换 WAD 时也能触发重建。</summary>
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

    /// <summary>预热入口：只建基座，不启动注入，点皮肤时省掉 1.5–3 秒。</summary>
    public async Task<CslolApplyResult?> EnsureBaseAsync(string gamePath, CslolSkinEntry entry,
        CancellationToken cancellationToken = default)
    {
        if (PackAudit.Selected(_workRoot) != null) return null;
        long revision; lock (_sync) revision = _revision;
        bool acquired = false;
        CancellationTokenSource? operation = null;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); acquired = true;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (revision != _revision) return Fail("cancelled", "操作已停止");
                _operation = operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            }
            CancellationToken token = operation.Token;
            if (!IsAvailable) return Fail("precheck", "文件换肤组件或皮肤资源缺失");
            gamePath = ResolveGameDirectory(gamePath) ?? "";
            if (gamePath.Length == 0) return Fail("precheck", "游戏目录无效");
            if (_gameRunning() || _memoryEnabled()) return new() { Ok = false, Stage = "busy", Message = "预热跳过" };
            if (entry.ChampionKey.Length == 0) return null;
            using var resources = OpenLibraryLease(_workRoot);
            if (_catalog.Length == 0) await LoadCatalogAsync(token).ConfigureAwait(false);
            if (!_catalog.Contains(entry)) return null;

            string stamp = StampFor(gamePath, entry.ChampionKey);
            ChampionBase? info = Bases.Read(entry.ChampionKey);
            if (info is not null && info.Matches(stamp) && ValidateOverlayOutput(info.OverlayDirectory, token, entry.ChampionKey) &&
                info.BytesAppended <= MaxAppendedBytes)
                return new() { Ok = true, Stage = "cached", Message = "基座已就绪", OverlayPath = info.OverlayDirectory };

            string staging = Path.Combine(_workRoot, "champions", "_staging", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                string toolGame = gamePath;
                IReadOnlyList<string> WithGame(IReadOnlyList<string> arguments) => arguments
                    .Select(arg => arg.StartsWith("--game:", StringComparison.Ordinal) ? "--game:" + toolGame : arg).ToArray();
                async Task<CslolToolResult> RunAsync(IReadOnlyList<string> arguments)
                {
                    token.ThrowIfCancellationRequested();
                    CslolToolResult result = await _runner.RunAsync(WithGame(arguments), Status, token).ConfigureAwait(false);
                    if (!HasGameReadFailure(result)) return result;
                    token.ThrowIfCancellationRequested();
                    toolGame = await _indexMirror.PrepareAsync(gamePath, Status, token).ConfigureAwait(false);
                    result = await _runner.RunAsync(WithGame(arguments), Status, token).ConfigureAwait(false);
                    if (HasGameReadFailure(result))
                        throw new PreparationException("index-mirror", "本地镜像仍无法读取游戏资源：" + result.Message);
                    return result;
                }
                string installed = Path.Combine(staging, "installed");
                await ImportEntryAsync(entry, installed, RunAsync, token, forBuild: true).ConfigureAwait(false);
                string candidate = Path.Combine(staging, "overlay");
                CslolToolResult built = await RunAsync(["mkoverlay", installed, candidate,
                    "--game:" + toolGame, "--mods:mod_0", "--ignoreConflict"]).ConfigureAwait(false);
                if (!built.Ok) return Fail("mkoverlay", built.Message);
                if (!ValidateOverlayOutput(candidate, token, entry.ChampionKey))
                    return Fail("mkoverlay", "预热未生成有效的英雄覆盖文件，不缓存本次结果");
                token.ThrowIfCancellationRequested();
                if (_gameRunning() || _memoryEnabled()) return Fail("busy", "游戏已启动或文件换肤已停用，预热未发布");
                info = Bases.Publish(entry.ChampionKey, stamp, entry.Sha256, entry.FileName, candidate);
                // 预热只换缓存指针，不能停止或删除当前正在使用的覆盖层。
                Bases.CleanupPrevious(info, _pinnedOverlay);
                Status($"英雄 {entry.ChampionKey} 基座已预热");
                return new() { Ok = true, Stage = "base", Message = "基座已预热", OverlayPath = info.OverlayDirectory };
            }
            finally
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) { return Fail("cancelled", "预热已取消"); }
        catch (PreparationException error) { return Fail(error.Stage, error.Message); }
        catch (Exception error) { return Fail("exception", error.Message); }
        finally
        {
            lock (_sync) { if (ReferenceEquals(_operation, operation)) _operation = null; }
            operation?.Dispose();
            if (acquired) _gate.Release();
        }
    }

    private async Task<List<string>> ImportEntryAsync(CslolSkinEntry entry, string installed,
        Func<IReadOnlyList<string>, Task<CslolToolResult>> run, CancellationToken token, bool forBuild)
    {
        string cache = ChunkCacheOf(entry.Sha256);
        if (!forBuild && cache.Length > 0 && Directory.Exists(cache))
        {
            string[] cached = Directory.GetFiles(cache, "*.wad.client", SearchOption.AllDirectories);
            if (cached.Length > 0) return cached.ToList();
        }
        Directory.CreateDirectory(installed);
        using var store = _library is null ? new SkinPackageStore(_packagePath, _key) : null;
        string source = (await GetPackageAsync(store, entry, token).ConfigureAwait(false)).Path;
        string destination = Path.Combine(installed, "mod_0");
        CslolToolResult imported = await run(["import", source, destination, "--game:", "--noTFT"]).ConfigureAwait(false);
        if (!imported.Ok) throw new PreparationException("import", imported.Message);
        string wadDirectory = Path.Combine(destination, "WAD");
        if (!Directory.Exists(wadDirectory)) throw new PreparationException("import", "导入未生成 WAD 文件");
        string[] wads = Directory.GetFiles(wadDirectory, "*.wad.client", SearchOption.AllDirectories);
        if (wads.Length == 0) throw new PreparationException("import", "导入未生成 WAD 文件");
        // 导入产物只有几 KB，缓存下来，同皮肤第二次切换不再启动 mod-tools。
        if (cache.Length > 0)
        {
            try
            {
                Directory.CreateDirectory(cache);
                foreach (string wad in wads)
                    File.Copy(wad, Path.Combine(cache, Path.GetFileName(wad)), overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return wads.ToList();
    }

    /// <summary>按皮肤包 SHA256 缓存导入产物，路径与英雄基座解耦，重建基座不影响它。</summary>
    private string ChunkCacheOf(string sha256)
    {
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) return "";
        return Path.Combine(_workRoot, "chunks", sha256.ToLowerInvariant());
    }

    private async Task<ICslolOverlaySession> StartOverlayOnAsync(string gamePath, string overlay, long revision, CancellationToken token)
    {
        if (HotPatchWithoutRestart)
        {
            ICslolOverlaySession? running;
            lock (_sync) running = _overlay;
            if (running is { IsRunning: true } &&
                string.Equals(_pinnedOverlay, overlay, StringComparison.OrdinalIgnoreCase)) return running;
        }
        StopOverlay();
        return await StartAndPinOverlayAsync(gamePath, overlay, overlay, revision, token).ConfigureAwait(false);
    }

    private static string? FindOverlayWad(string overlay, string fileName)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(overlay, "*.wad.client", SearchOption.AllDirectories))
                if (Path.GetFileName(file).Equals(fileName, StringComparison.OrdinalIgnoreCase)) return file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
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

    /// <summary>清理所有未被引用的英雄基座，给「清理缓存」用。</summary>
    internal void ClearChampionBases()
    {
        string root = Path.Combine(_workRoot, "champions");
        if (!Directory.Exists(root)) return;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("英雄缓存目录为链接，已跳过清理。");
        string pinned;
        lock (_sync) pinned = _pinnedOverlay;
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            if (Path.GetFileName(directory).Equals("_staging", StringComparison.OrdinalIgnoreCase)) continue;
            if (pinned.Length > 0 && pinned.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.Delete(directory, recursive: true);
        }
        _fastKey = "";
    }

    /// <summary>本地包目录名：有炫彩时用 chromaId（炫彩包自己带完整定义），否则用皮肤 ID。</summary>
    private static string LocalPackKey(CslolSkinEntry entry) =>
        string.IsNullOrWhiteSpace(entry.ChromaId) ? entry.SkinId.ToString() : entry.ChromaId;

    /// <summary>
    /// 本地完整包目录：<c>Cslol\local-packs\&lt;英雄&gt;\&lt;皮肤ID&gt;\*.wad.client</c>。
    /// 按皮肤分目录，只有点中这个皮肤时才叠加，避免一个包串到同英雄的其他皮肤上。
    /// </summary>
    private string LocalPackDirectory(string championKey, string localKey) =>
        Path.Combine(_workRoot, "local-packs", ChampionBaseStore.SafeKey(championKey), localKey);

    private string[] LocalPackFiles(string championKey, string localKey)
    {
        try
        {
            string directory = LocalPackDirectory(championKey, localKey);
            return Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*.wad.client", SearchOption.TopDirectoryOnly)
                : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>本地包的指纹，进缓存键：包变了就重新叠加一次。</summary>
    private string LocalPackStamp(string championKey, string localKey)
    {
        var files = LocalPackFiles(championKey, localKey);
        if (files.Length == 0) return "-";
        var parts = files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => Path.GetFileName(path) + ":" + new FileInfo(path).Length + ":" + new FileInfo(path).LastWriteTimeUtc.Ticks);
        return string.Join("|", parts);
    }

    private async Task<(int Patched, long Appended, int Skipped)> ApplyLocalPacksAsync(ChampionBase info, CslolSkinEntry entry,
        CancellationToken token)
    {
        string[] packs = LocalPackFiles(info.ChampionKey, LocalPackKey(entry));
        if (packs.Length == 0) return (0, 0, 0);
        int patched = 0;
        long appended = 0;
        int skippedCount = 0;
        foreach (string pack in packs)
        {
            token.ThrowIfCancellationRequested();
            string? target = FindOverlayWad(info.OverlayDirectory, Path.GetFileName(pack));
            if (target is null)
            {
                Status($"本地包 {Path.GetFileName(pack)} 对应的 WAD 不在基座里，跳过");
                skippedCount++;
                continue;
            }
            try
            {
                WadPatchResult result = WadPatcher.ApplyPartial(target, WadPatcher.ReadChunks(pack), out IReadOnlyList<ulong> skippedChunks);
                if (!result.Ok) { Status($"本地包 {Path.GetFileName(pack)} 写入失败：{result.Error}"); skippedCount++; continue; }
                patched += result.Patched;
                appended += result.BytesAppended;
                skippedCount += skippedChunks.Count;
                Status(skippedChunks.Count == 0
                    ? $"已叠加本地完整包 {Path.GetFileName(pack)}（{result.Patched} 块）"
                    : $"已叠加本地完整包 {Path.GetFileName(pack)}（{result.Patched} 块，跳过 {skippedChunks.Count} 条当前版本没有的资源）");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Status($"本地包 {Path.GetFileName(pack)} 读取失败：{error.Message}");
                skippedCount++;
            }
            await Task.CompletedTask.ConfigureAwait(false);
        }
        return (patched, appended, skippedCount);
    }
}
