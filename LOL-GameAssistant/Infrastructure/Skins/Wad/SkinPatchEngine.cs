using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Helper;
using Newtonsoft.Json.Linq;
using System.Security.Cryptography;

namespace LOL_GameAssistant.Infrastructure.Skins.Wad;

/// <summary>
/// 落盘换肤引擎：把客户端自带的皮肤定义重键成基础皮肤，写进游戏 WAD，游戏退出后还原。
/// 不注入游戏进程、不下载皮肤资源；只对官方皮肤生效。
/// </summary>
public sealed class SkinPatchEngine
{
    public sealed record Status(bool Applied, string Message, string? ChampionKey = null, int SkinId = 0);

    private readonly SkinPatchStore _store;
    private readonly Func<string?> _gameDirectory;
    private readonly Func<bool> _gameRunning;
    private readonly Func<int, CancellationToken, Task<string?>>? _championKeyResolver;
    private readonly Func<int, int, int, CancellationToken, Task<SkinSlotResolution>>? _selectionResolver;
    private readonly object _gate = new();
    private Status _status = new(false, "未应用");
    private System.Threading.Timer? _watch;
    private bool _gameSeen;
    private DateTime _missingSince = DateTime.MinValue;
    private DateTime _appliedAt;

    public SkinPatchEngine(SkinPatchStore store, Func<string?> gameDirectory, Func<bool> gameRunning,
        Func<int, CancellationToken, Task<string?>>? championKeyResolver = null,
        Func<int, int, int, CancellationToken, Task<SkinSlotResolution>>? selectionResolver = null)
    {
        _store = store;
        _gameDirectory = gameDirectory;
        _gameRunning = gameRunning;
        _championKeyResolver = championKeyResolver;
        _selectionResolver = selectionResolver;
    }

    public event Action? Changed;

    public SkinPatchStore Store => _store;

    public Status Current
    {
        get { lock (_gate) return _status; }
    }

    public bool IsApplied
    {
        get { lock (_gate) return _status.Applied; }
    }

    /// <summary>启动先跑一次：上次异常退出留下的补丁在这里还原。</summary>
    public ClientFeatureResult RestoreOnStartup()
    {
        lock (_gate)
        {
            if (!_store.TryLoad(out var journal, out var applied) || journal is null || applied is null)
            {
                _status = new(false, "未应用");
                return ClientFeatureResult.Success("没有残留补丁");
            }
            // 游戏还在跑时绝不改正在被游戏读的 WAD：登记成“已应用”，等进程退出再还原。
            if (_gameRunning())
            {
                _status = new(true, "检测到上次留下的补丁；游戏运行中，退出后自动还原");
                StartWatch();
                _gameSeen = true;
                _appliedAt = DateTime.UtcNow;
                RuntimeDiagnostics.Report("落盘换肤", "启动恢复延后", "游戏进程仍在运行");
                Notify();
                return ClientFeatureResult.Success(_status.Message);
            }
            var result = RestoreLocked(journal, applied, "启动恢复");
            RuntimeDiagnostics.Report("落盘换肤", "启动恢复", result.Message);
            return result;
        }
    }

    /// <summary>按英雄数字 ID 写入（意图通道只有数字 ID，英雄键从客户端目录解析）。</summary>
    public async Task<ClientFeatureResult> ApplyAsync(int championId, int skinId, int chromaId, CancellationToken token = default, bool allowWhileRunning = false)
    {
        if (_championKeyResolver is null) return ClientFeatureResult.Failure("未配置英雄目录");
        string? key;
        try { key = await _championKeyResolver(championId, token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
        { key = null; }
        if (string.IsNullOrEmpty(key)) return ClientFeatureResult.Failure("未识别当前英雄，未写入换肤");
        int slot;
        int chroma = chromaId;
        int parentSlot = 0;
        if (_selectionResolver is not null)
        {
            try
            {
                var resolution = await _selectionResolver(championId, skinId, chromaId, token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(resolution.Error)) return ClientFeatureResult.Failure(resolution.Error);
                slot = resolution.Slot;
                chroma = resolution.ChromaId;
                parentSlot = resolution.ParentSlot;
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
            {
                slot = (chromaId > 0 ? chromaId : skinId) % 1000;
            }
        }
        else
        {
            slot = (chromaId > 0 ? chromaId : skinId) % 1000;
        }
        if (slot <= 0 && parentSlot <= 0) return ClientFeatureResult.Success("基础皮肤/已拥有皮肤，无需补丁");
        RuntimeDiagnostics.Report("落盘换肤", "解析选择",
            $"champion={championId} clicked={skinId}/{chromaId} slot={slot} parent={parentSlot} chroma={chroma}");
        return Apply(key, championId, skinId, chroma, slot, parentSlot, allowWhileRunning);
    }

    /// <summary>客户端目录里查英雄 alias（例如 266 → Aatrox）。</summary>
    public static async Task<string?> ReadChampionAliasAsync(ILcuRequestSender lcu, int championId, CancellationToken token)
    {
        string? json = await lcu.GetStringAsync($"/lol-game-data/assets/v1/champions/{championId}.json", token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        var data = JObject.Parse(json);
        string? alias = data.Value<string>("alias");
        return string.IsNullOrWhiteSpace(alias) ? null : alias;
    }
    /// <summary>应用一套官方皮肤；同一时间只保留一套补丁。</summary>
    public ClientFeatureResult Apply(string championKey, int championId, int skinId, int chromaId, int slot, int parentSlot,
        bool allowWhileRunning = false)
    {
        lock (_gate)
        {
            // 自动换肤在 FINALIZATION 最后 1 秒写盘时，游戏进程可能已经在启动（还在加载），
            // 这时不能按“对局进行中”拒绝；手动换肤仍保持拒绝。
            if (_gameRunning() && !allowWhileRunning) return ClientFeatureResult.Failure("请先退出对局，再切换换肤");
            if (slot <= 0 && parentSlot <= 0)
            {
                // 切回基础皮肤：先把上一套补丁还原，再按“无需补丁”返回。
                if (_store.TryLoad(out var baseJournal, out var baseApplied)
                    && baseJournal is not null && baseApplied is not null)
                {
                    var restoredBase = RestoreLocked(baseJournal, baseApplied, "切回基础皮肤");
                    if (!restoredBase.Succeeded) return restoredBase;
                }
                _status = new(false, "基础皮肤/已拥有，无需补丁");
                return ClientFeatureResult.Success("基础皮肤/已拥有皮肤，无需补丁");
            }
            string? directory = _gameDirectory();
            if (directory is null) return ClientFeatureResult.Failure("未找到游戏目录，请先在设置里选择 Game 目录");

            if (_store.TryLoad(out var previousJournal, out var previousApplied)
                && previousJournal is not null && previousApplied is not null)
            {
                bool same = string.Equals(previousApplied.GameDirectory, directory, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(previousApplied.ChampionKey, championKey, StringComparison.OrdinalIgnoreCase)
                    && previousApplied.SkinId == skinId && previousApplied.ChromaId == chromaId;
                if (same && _status.Applied) return ClientFeatureResult.Success("当前已经应用这套皮肤");
                var restored = RestoreLocked(previousJournal, previousApplied, "切换皮肤");
                if (!restored.Succeeded) return restored;
            }

            if (!SkinBinSource.TryBuild(directory, championKey, championId, skinId, chromaId, slot, out var build, out string error)
                || build is null)
            {
                // 炫彩自己的 skin<N> 目录可能不存在（老炫彩），回退到父皮肤目录。
                if (parentSlot > 0 && parentSlot != slot
                    && SkinBinSource.TryBuild(directory, championKey, championId, skinId, chromaId, parentSlot,
                        out build, out _)
                    && build is not null)
                {
                    RuntimeDiagnostics.Report("落盘换肤", "回退父皮肤", $"slot={slot} -> {parentSlot}（{error}）");
                }
                else
                {
                    _status = new(false, error);
                    return ClientFeatureResult.Failure(error);
                }
            }

            var writes = build.Writes;
            if (writes.Count == 0) return ClientFeatureResult.Failure("换肤写盘方案为空");
            var plans = new List<PlannedWrite>(writes.Count);
            bool recorded = false;
            var written = new List<PlannedWrite>(writes.Count);
            try
            {
                // 1) 预读并校验所有目标槽位；全部通过才记录 journal。
                foreach (var group in writes.GroupBy(write => write.WadPath, StringComparer.OrdinalIgnoreCase))
                {
                    using var wad = GameWad.Open(group.Key);
                    long mtime = File.GetLastWriteTimeUtc(group.Key).Ticks;
                    long length = new FileInfo(group.Key).Length;
                    foreach (var write in group)
                    {
                        if (!wad.TryFind(write.EntryPath, out var entry))
                            return ClientFeatureResult.Failure("WAD 里找不到目标槽位：" + write.EntryPath);
                        if (entry.Index != write.EntryIndex || entry.Offset != write.EntryOffset
                            || entry.CompressedSize != write.CompressedSize
                            || entry.UncompressedSize != write.UncompressedSize
                            || entry.Checksum != write.Checksum || entry.Type != 3)
                            return ClientFeatureResult.Failure("WAD 槽位在构建后发生了变化，请重试");
                        plans.Add(new PlannedWrite(write, mtime, length, wad.ReadStored(entry),
                            wad.EntryBytesAt(entry.Index), wad.HeaderChecksumBytes()));
                    }
                }

                var parts = plans.Select(plan => new SkinPatchStore.JournalPart(
                    plan.Write.EntryIndex, plan.Write.WadPath, plan.Length, (int)plan.Write.EntryOffset,
                    plan.EntryBytes, plan.OriginalChunk, plan.HeaderChecksum, plan.Mtime, plan.EntryBytes,
                    Convert.ToHexString(SHA256.HashData(plan.Write.Stored)))).ToList();
                SkinChannelWrite championWrite = build.ChampionWrite;
                PlannedWrite primary = plans.First(plan =>
                    string.Equals(plan.Write.WadPath, championWrite.WadPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(plan.Write.EntryPath, build.EntryPath, StringComparison.OrdinalIgnoreCase));
                string primarySha = parts[plans.IndexOf(primary)].AppliedChunkSha256;
                var applied = new SkinPatchStore.Applied(directory, championWrite.WadPath, build.ChampionKey, build.EntryPath,
                    skinId, chromaId, new FileInfo(championWrite.WadPath).Length, DateTimeOffset.Now);
                var journal = new SkinPatchStore.Journal(primary.Write.EntryIndex, primary.Write.WadPath,
                    primary.Length, (int)primary.Write.EntryOffset, primary.EntryBytes, primary.OriginalChunk,
                    primary.HeaderChecksum, primary.Mtime, primary.EntryBytes, primarySha, parts);
                // 顺序对齐 Rose：先把原始字节和记录落盘，再原地覆盖槽位。
                _store.Save(journal, applied);
                recorded = true;

                // 2) 原地写入；每个槽位写完立刻回读，并确认 TOC/头部没被动过。
                foreach (var group in plans.GroupBy(plan => plan.Write.WadPath, StringComparer.OrdinalIgnoreCase))
                {
                    using var wad = GameWad.Open(group.Key);
                    foreach (var plan in group)
                    {
                        if (!wad.EntryBytesAt(plan.Write.EntryIndex).AsSpan().SequenceEqual(plan.EntryBytes)
                            || !wad.HeaderChecksumBytes().AsSpan().SequenceEqual(plan.HeaderChecksum))
                            throw new InvalidDataException("记录后 WAD 被其它程序修改");
                        written.Add(plan);
                        wad.WriteStoredAt(plan.Write.EntryOffset, plan.Write.Stored);
                        byte[] readBack = wad.ReadStoredAt(plan.Write.EntryOffset, plan.Write.Stored.Length);
                        if (!readBack.AsSpan().SequenceEqual(plan.Write.Stored))
                            throw new InvalidDataException("槽位回读不一致");
                        if (!wad.EntryBytesAt(plan.Write.EntryIndex).AsSpan().SequenceEqual(plan.EntryBytes)
                            || !wad.HeaderChecksumBytes().AsSpan().SequenceEqual(plan.HeaderChecksum))
                            throw new InvalidDataException("TOC/头部被意外修改");
                    }
                }
                foreach (var group in plans.GroupBy(plan => plan.Write.WadPath, StringComparer.OrdinalIgnoreCase))
                    File.SetLastWriteTimeUtc(group.Key, new DateTime(group.First().Mtime, DateTimeKind.Utc));

                _status = new(true, $"已写入 {build.ChampionKey} 皮肤 {build.SkinNumber}（{BuildNote(build)}）", build.ChampionKey, skinId);
                RuntimeDiagnostics.Report("落盘换肤", "写入",
                    $"{build.ChampionKey} skin={build.SkinNumber} chroma={chromaId} 原地覆盖 {build.Writes.Count} 个槽位"
                    + $"（{(build.BorrowedGlobal ? "Global 借位" : "直塞")}，skin0 {build.ChampionWrite.CompressedSize} 字节）");
                StartWatch();
                Notify();
                return ClientFeatureResult.Success(_status.Message + "；进入游戏后生效");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // 原地写失败或被中断：尽量把原字节写回槽位，写回成功才清记录。
                bool rolledBack = true;
                foreach (var plan in written.AsEnumerable().Reverse())
                {
                    try
                    {
                        using var rollback = GameWad.Open(plan.Write.WadPath);
                        rollback.WriteStoredAt(plan.Write.EntryOffset, plan.OriginalChunk);
                    }
                    catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        rolledBack = false;
                        RuntimeDiagnostics.Report("落盘换肤", "回滚失败", rollbackError.Message);
                    }
                }
                if (recorded && (rolledBack || written.Count == 0)) _store.Clear();
                _status = new(false, "写入失败：" + exception.Message);
                RuntimeDiagnostics.Report("落盘换肤", "写入失败", exception.Message);
                return ClientFeatureResult.Failure("写入失败：" + exception.Message + "；请使用 WeGame 修复游戏");
            }
        }
    }

    private sealed record PlannedWrite(SkinChannelWrite Write, long Mtime, long Length,
        byte[] OriginalChunk, byte[] EntryBytes, byte[] HeaderChecksum);

    /// <summary>还原官方文件；游戏退出、关闭换肤、启动恢复都走这里。</summary>
    public ClientFeatureResult Restore(string reason = "手动还原")
    {
        lock (_gate)
        {
            if (!_store.TryLoad(out var journal, out var applied) || journal is null || applied is null)
            {
                _status = new(false, "未应用");
                return ClientFeatureResult.Success("当前没有补丁需要还原");
            }
            return RestoreLocked(journal, applied, reason);
        }
    }

    /// <summary>对局结束后自动还原：只在确实写过补丁时调用。</summary>
    public ClientFeatureResult RestoreAfterGame()
    {
        lock (_gate)
        {
            if (!_store.TryLoad(out var journal, out var applied) || journal is null || applied is null) return ClientFeatureResult.Success("没有补丁");
            var result = RestoreLocked(journal, applied, "对局结束");
            RuntimeDiagnostics.Report("落盘换肤", "对局结束还原", result.Message);
            return result;
        }
    }

    private ClientFeatureResult RestoreLocked(SkinPatchStore.Journal? journal, SkinPatchStore.Applied applied, string reason)
    {
        try
        {
            if (journal is null) return ClientFeatureResult.Failure("缺少原始字节记录，请使用 WeGame 修复游戏");
            if (!File.Exists(journal.WadPath))
            {
                _store.Clear();
                _status = new(false, "游戏目录已变化");
                return ClientFeatureResult.Failure("原文件不存在：" + journal.WadPath);
            }
            if (journal.Parts is { Count: > 0 } parts)
            {
                // 新版多槽位 journal：可能同时改了 Global.wad.client 和英雄 WAD。
                var mtimes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (var part in parts)
                {
                    if (!File.Exists(part.WadPath))
                    {
                        _store.Clear();
                        _status = new(false, "游戏目录已变化");
                        return ClientFeatureResult.Failure("原文件不存在：" + part.WadPath);
                    }
                    using (var wad = GameWad.Open(part.WadPath))
                    {
                        if (!wad.EntryBytesAt(part.EntryIndex).AsSpan().SequenceEqual(part.EntryBytes)
                            || !wad.HeaderChecksumBytes().AsSpan().SequenceEqual(part.HeaderChecksum))
                        {
                            _store.Clear();
                            _status = new(false, "WAD 已被更新或修复");
                            return ClientFeatureResult.Failure("游戏文件已被更新或修复，未按旧记录还原；请使用 WeGame 修复游戏");
                        }
                        byte[] current = wad.ReadStoredAt(part.ChunkOffset, part.ChunkBytes.Length);
                        mtimes[part.WadPath] = part.OriginalMtimeUtcTicks;
                        if (current.AsSpan().SequenceEqual(part.ChunkBytes)) continue; // 还没写或已还原
                        string currentSha = Convert.ToHexString(SHA256.HashData(current));
                        if (!string.Equals(currentSha, part.AppliedChunkSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            _store.Clear();
                            _status = new(false, "文件已被其它程序修改");
                            return ClientFeatureResult.Failure("游戏文件已被其它程序修改，未按旧记录还原；请使用 WeGame 修复游戏");
                        }
                        wad.WriteStoredAt(part.ChunkOffset, part.ChunkBytes);
                    }
                }
                foreach (var pair in mtimes)
                    File.SetLastWriteTimeUtc(pair.Key, new DateTime(pair.Value, DateTimeKind.Utc));
                _store.Clear();
                _status = new(false, reason + "：已还原官方文件");
                _missingSince = DateTime.MinValue;
                Notify();
                return ClientFeatureResult.Success(_status.Message);
            }
            using (var wad = GameWad.Open(journal.WadPath))
            {
                if (journal.AppliedChunkSha256 is not null)
                {
                    // 新版：TOC/头部/文件长度都没动，只换过槽位字节。先确认 WAD 还是打补丁时的版本。
                    if (!wad.EntryBytesAt(journal.EntryIndex).AsSpan().SequenceEqual(journal.EntryBytes)
                        || !wad.HeaderChecksumBytes().AsSpan().SequenceEqual(journal.HeaderChecksum))
                    {
                        _store.Clear();
                        _status = new(false, "WAD 已被更新或修复");
                        return ClientFeatureResult.Failure("游戏文件已被更新或修复，未按旧记录还原；请使用 WeGame 修复游戏");
                    }
                    byte[] current = wad.ReadStoredAt(journal.ChunkOffset, journal.ChunkBytes.Length);
                    if (current.AsSpan().SequenceEqual(journal.ChunkBytes))
                    {
                        // 记录先落盘、槽位还没写就被打断，或者之前已经还原过。
                        _store.Clear();
                        _status = new(false, reason + "：文件已是官方原版");
                        Notify();
                        return ClientFeatureResult.Success(_status.Message);
                    }
                    string currentSha = Convert.ToHexString(SHA256.HashData(current));
                    if (!string.Equals(currentSha, journal.AppliedChunkSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        _store.Clear();
                        _status = new(false, "文件已被其它程序修改");
                        return ClientFeatureResult.Failure("游戏文件已被其它程序修改，未按旧记录还原；请使用 WeGame 修复游戏");
                    }
                    wad.WriteStoredAt(journal.ChunkOffset, journal.ChunkBytes);
                }
                else
                {
                    // 旧版 journal（追加 chunk + 改 TOC 的写法），按旧逻辑还原。
                    byte[] current = ReadEntryBytes(journal.WadPath, journal.EntryIndex);
                    if (current.AsSpan().SequenceEqual(journal.EntryBytes))
                    {
                        _store.Clear();
                        _status = new(false, "补丁未落盘，已清理记录");
                        return ClientFeatureResult.Success(_status.Message);
                    }
                    if (!current.AsSpan().SequenceEqual(journal.AppliedEntryBytes))
                    {
                        _store.Clear();
                        _status = new(false, "文件已被其它程序修改");
                        return ClientFeatureResult.Failure("游戏文件已被更新或修复，未按旧记录还原；请使用 WeGame 修复游戏");
                    }
                    wad.Restore(new GameWad.CommitResult(journal.EntryIndex, journal.OriginalLength,
                        journal.EntryBytes, journal.ChunkBytes, journal.HeaderChecksum));
                }
            }
            File.SetLastWriteTimeUtc(journal.WadPath, new DateTime(journal.OriginalMtimeUtcTicks, DateTimeKind.Utc));
            _store.Clear();
            _status = new(false, reason + "：已还原官方文件");
            _missingSince = DateTime.MinValue;
            Notify();
            return ClientFeatureResult.Success(_status.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _status = new(true, "还原失败：" + exception.Message);
            RuntimeDiagnostics.Report("落盘换肤", "还原失败", exception.Message);
            return ClientFeatureResult.Failure("还原失败：" + exception.Message + "；请使用 WeGame 修复游戏");
        }
    }

    private static byte[] ReadEntryBytes(string wadPath, int index)
    {
        if (index < 0) return [];
        using var stream = new FileStream(wadPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long position = GameWad.HeaderSize + (long)index * GameWad.EntrySize;
        if (position + GameWad.EntrySize > stream.Length) return [];
        stream.Position = position;
        var buffer = new byte[GameWad.EntrySize];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static string BuildNote(SkinChannelBuild build) =>
        $"{(build.BorrowedGlobal ? "Global 借位" : "直塞")} {build.Writes.Count} 槽 / skin0 "
        + $"{build.ChampionWrite.CompressedSize} 字节";

    /// <summary>写盘后盯游戏进程：真正起来过再退出就还原；没起来则 5 分钟后还原。</summary>
    private void StartWatch()
    {
        _gameSeen = false;
        _missingSince = DateTime.MinValue;
        _appliedAt = DateTime.UtcNow;
        try { _watch ??= new System.Threading.Timer(_ => WatchTick(), null, Timeout.Infinite, Timeout.Infinite); }
        catch (ObjectDisposedException) { return; }
        _watch.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    private void WatchTick()
    {
        lock (_gate)
        {
            if (!_status.Applied)
            {
                _watch?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            if (_gameRunning()) { _gameSeen = true; _missingSince = DateTime.MinValue; return; }
            if (_gameSeen)
            {
                // 重连/掉线时游戏进程会短暂消失再起来：Rose 在这里重新枚举进程，
                // 并对 None 给 180 秒宽限。等够 20 秒都没有新进程才还原。
                if (_missingSince == DateTime.MinValue) { _missingSince = DateTime.UtcNow; return; }
                if (DateTime.UtcNow - _missingSince < TimeSpan.FromSeconds(20)) return;
                _missingSince = DateTime.MinValue;
                RestoreAfterGame();
                _watch?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            if (DateTime.UtcNow - _appliedAt > TimeSpan.FromMinutes(5))
            {
                Restore("没有进入游戏");
                _watch?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _watch?.Dispose(); } catch (ObjectDisposedException) { }
            _watch = null;
        }
        if (!_gameRunning()) Restore("助手退出");
    }

    private void Notify() => Changed?.Invoke();
}
