using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Helper;
using Newtonsoft.Json.Linq;
using System.Buffers.Binary;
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
    private readonly Func<CancellationToken, Task<string?>>? _gameFlowPhase;
    // 不同区域的配置有可能指向同一安装目录，读写与还原需要共用同一把锁。
    private static readonly object Gate = new();
    private bool _recoveryPending;
    private bool _needsRepair;
    private bool _recordSeen;
    private bool _disposed;
    private DateTime _retryAt = DateTime.MaxValue;
    private const string RepairHint = "请使用对应的官方客户端修复游戏（外服为 Riot Client，国服为 WeGame）";
    private Status _status = new(false, "未应用");
    private System.Threading.Timer? _watch;
    private bool _gameSeen;
    private DateTime _missingSince = DateTime.MinValue;
    private DateTime _appliedAt;
    private bool _phaseProbeInFlight;
    private DateTime _phaseRetryAt = DateTime.MinValue;

    public SkinPatchEngine(SkinPatchStore store, Func<string?> gameDirectory, Func<bool> gameRunning,
        Func<int, CancellationToken, Task<string?>>? championKeyResolver = null,
        Func<int, int, int, CancellationToken, Task<SkinSlotResolution>>? selectionResolver = null,
        Func<CancellationToken, Task<string?>>? gameFlowPhase = null)
    {
        _store = store;
        _gameDirectory = gameDirectory;
        _gameRunning = gameRunning;
        _championKeyResolver = championKeyResolver;
        _selectionResolver = selectionResolver;
        _gameFlowPhase = gameFlowPhase;
    }

    public event Action? Changed;

    public SkinPatchStore Store => _store;

    public Status Current
    {
        get { lock (Gate) return _status; }
    }

    public bool IsApplied
    {
        get { lock (Gate) return _status.Applied; }
    }

    internal bool RecoveryPending
    {
        get { lock (Gate) return _recoveryPending; }
    }

    internal bool CanConfirmRepair
    {
        get { lock (Gate) return _recoveryPending && _needsRepair && !_disposed; }
    }

    internal ClientFeatureResult ConfirmRepair()
    {
        lock (Gate)
        {
            if (!CanConfirmRepair || GameMayBeRunning())
                return ClientFeatureResult.Failure("请先退出对局，并核对当前恢复状态。");
            try
            {
                string? archive = _store.ArchiveAfterRepair();
                _needsRepair = _recordSeen = _recoveryPending = false;
                _status = new(false, archive is null ? "已确认官方修复，没有可归档的记录。" : "旧恢复记录已归档至 " + archive);
                Notify();
                return ClientFeatureResult.Success(_status.Message);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return ClientFeatureResult.Failure("归档失败，保留待还原状态。" + error.Message);
            }
        }
    }

    public ClientFeatureResult RestoreOnStartup() => Restore("启动恢复");

    /// <summary>按英雄数字 ID 写入（意图通道只有数字 ID，英雄键从客户端目录解析）。</summary>
    public async Task<ClientFeatureResult> ApplyAsync(int championId, int skinId, int chromaId, CancellationToken token = default, bool allowWhileRunning = false)
    {
        token.ThrowIfCancellationRequested();
        if (_championKeyResolver is null) return ClientFeatureResult.Failure("未配置英雄目录");
        string? key;
        try { key = await _championKeyResolver(championId, token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or Newtonsoft.Json.JsonException)
        { key = null; }
        token.ThrowIfCancellationRequested();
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
                token.ThrowIfCancellationRequested();
                return ClientFeatureResult.Failure("无法确认当前选择，已取消换肤");
            }
        }
        else
        {
            slot = (chromaId > 0 ? chromaId : skinId) % 1000;
        }
        token.ThrowIfCancellationRequested();
        RuntimeDiagnostics.Report("落盘换肤", "解析选择",
            $"champion={championId} clicked={skinId}/{chromaId} slot={slot} parent={parentSlot} chroma={chroma}");
        return ApplyCore(key, championId, skinId, chroma, slot, parentSlot, token);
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
        => ApplyCore(championKey, championId, skinId, chromaId, slot, parentSlot, CancellationToken.None);

    private ClientFeatureResult ApplyCore(string championKey, int championId, int skinId, int chromaId, int slot,
        int parentSlot, CancellationToken token)
    {
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            if (_disposed) return ClientFeatureResult.Failure("换肤服务已关闭");
            // 保留原公开参数以兼容调用方，任何入口都不允许改动运行中的游戏文件。
            if (slot <= 0 && parentSlot <= 0) return Restore("切回基础皮肤");
            if (GameMayBeRunning()) return ClientFeatureResult.Failure("请先退出对局，再切换换肤");
            string? directory = _gameDirectory();
            if (directory is null) return ClientFeatureResult.Failure("未找到游戏目录，请先在设置里选择 Game 目录");

            if (ReadRecovery(out var previousJournal, out var previousApplied) is { } failure) return failure;
            if (previousJournal is not null && previousApplied is not null)
            {
                bool same = string.Equals(previousApplied.GameDirectory, directory, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(previousApplied.ChampionKey, championKey, StringComparison.OrdinalIgnoreCase)
                    && previousApplied.SkinId == skinId && previousApplied.ChromaId == chromaId;
                if (same && _status.Applied && !_recoveryPending)
                    return ClientFeatureResult.Success("当前已经应用这套皮肤");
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
            try
            {
                RequireStoppedGame(token);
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
                RequireStoppedGame(token);
                _store.Save(journal, applied);
                _recordSeen = true;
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
                        RequireStoppedGame(token);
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
                {
                    RequireStoppedGame(token);
                    File.SetLastWriteTimeUtc(group.Key, new DateTime(group.First().Mtime, DateTimeKind.Utc));
                }

                _status = new(true, $"已写入 {build.ChampionKey} 皮肤 {build.SkinNumber}（{BuildNote(build)}）", build.ChampionKey, skinId);
                RuntimeDiagnostics.Report("落盘换肤", "写入",
                    $"{build.ChampionKey} skin={build.SkinNumber} chroma={chromaId} 原地覆盖 {build.Writes.Count} 个槽位"
                    + $"（{(build.BorrowedGlobal ? "Global 借位" : "直塞")}，skin0 {build.ChampionWrite.CompressedSize} 字节）");
                StartWatch();
                Notify();
                return ClientFeatureResult.Success(_status.Message + "；进入游戏后生效");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidDataException or OperationCanceledException)
            {
                // 与正常还原共用版本检查和进程保护。游戏已经启动时，保留完整记录等待退出。
                string message = "已停止换肤：" + exception.Message;
                if (recorded)
                {
                    var rollback = Restore("取消操作");
                    message += "；" + rollback.Message;
                }
                else
                {
                    _status = new(false, message);
                }
                RuntimeDiagnostics.Report("落盘换肤", "写入失败", message);
                token.ThrowIfCancellationRequested();
                return ClientFeatureResult.Failure(message);
            }
        }
    }

    private sealed record PlannedWrite(SkinChannelWrite Write, long Mtime, long Length,
        byte[] OriginalChunk, byte[] EntryBytes, byte[] HeaderChecksum);

    private sealed class GameRunningException() : IOException("游戏可能仍在运行，确认退出对局后自动还原") { }

    private bool GameMayBeRunning()
    {
        try { return _gameRunning(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception
            or UnauthorizedAccessException)
        {
            // 无法查询进程时同样不改动游戏文件，下一次监测会重新确认。
            return true;
        }
    }

    private void RequireStoppedGame(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (GameMayBeRunning()) throw new GameRunningException();
    }

    private ClientFeatureResult? ReadRecovery(out SkinPatchStore.Journal? journal, out SkinPatchStore.Applied? applied)
    {
        var state = _store.Load(out journal, out applied, out string error);
        if (state is SkinPatchStore.RecordState.Ready or SkinPatchStore.RecordState.Invalid) _recordSeen = true;
        // 启动时若目录本身暂不可读，恢复可读后首次确认确实没有记录，应解除等待状态。
        if (state == SkinPatchStore.RecordState.Empty && !_recordSeen && _recoveryPending)
        {
            _watch?.Change(Timeout.Infinite, Timeout.Infinite);
            _recoveryPending = false;
            _status = new(false, "当前没有补丁需要还原");
            Notify();
        }
        return state switch
        {
            SkinPatchStore.RecordState.Empty when _recordSeen =>
                Pending("未找到之前的恢复记录，请核对游戏文件。" + RepairHint),
            SkinPatchStore.RecordState.Invalid => Pending(error + "。" + RepairHint),
            SkinPatchStore.RecordState.Unavailable => Pending(error, retry: true),
            _ => null
        };
    }

    /// <summary>关闭、切换、取消、退出与启动恢复都由这里核对记录和游戏状态。</summary>
    public ClientFeatureResult Restore(string reason = "手动还原")
    {
        lock (Gate)
        {
            if (ReadRecovery(out var journal, out var applied) is { } failure) return failure;
            if (journal is null || applied is null)
            {
                _status = new(false, "未应用");
                return ClientFeatureResult.Success("当前没有补丁需要还原");
            }
            return RestoreLocked(journal, applied, reason);
        }
    }

    public ClientFeatureResult RestoreAfterGame() => Restore("对局结束");

    private ClientFeatureResult RestoreLocked(SkinPatchStore.Journal journal, SkinPatchStore.Applied applied, string reason)
    {
        try
        {
            RequireStoppedGame();
            if (journal.Parts is { Count: > 0 } parts)
            {
                if (!parts.Any(part => part is not null && part.EntryIndex == journal.EntryIndex
                    && string.Equals(journal.WadPath, part.WadPath, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("恢复记录缺少主文件");
                RestoreParts(parts, applied.GameDirectory);
            }
            else if (journal.AppliedChunkSha256 is not null)
            {
                RestoreParts([new SkinPatchStore.JournalPart(journal.EntryIndex, journal.WadPath, journal.OriginalLength,
                    journal.ChunkOffset, journal.EntryBytes, journal.ChunkBytes, journal.HeaderChecksum,
                    journal.OriginalMtimeUtcTicks, journal.AppliedEntryBytes, journal.AppliedChunkSha256)], applied.GameDirectory);
            }
            else
            {
                RestoreLegacy(journal, applied);
            }

            _store.Clear();
            _recordSeen = false;
            _watch?.Change(Timeout.Infinite, Timeout.Infinite);
            _recoveryPending = false;
            _status = new(false, reason + "：已还原官方文件");
            RuntimeDiagnostics.Report("落盘换肤", "还原完成", _status.Message);
            Notify();
            return ClientFeatureResult.Success(_status.Message);
        }
        catch (GameRunningException error)
        {
            return Pending(error.Message, waitForExit: true);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or NotSupportedException
            or DirectoryNotFoundException or FileNotFoundException or EndOfStreamException)
        {
            return Pending("还原未完成：" + error.Message + "。已保留恢复记录。" + RepairHint);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Pending("还原失败：" + error.Message, retry: true);
        }
    }

    private static void CheckTarget(string directory, string path, long ticks)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(directory) || !Path.IsPathFullyQualified(path)
            || !Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
                + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
            throw new InvalidDataException("恢复记录中的目录或时间无效");
    }

    private void RestoreParts(IReadOnlyList<SkinPatchStore.JournalPart> parts, string directory)
    {
        // 先核对整组文件，任何一项冲突都保留全部记录。重试时已恢复的部分会自然跳过。
        var files = new Dictionary<string, GameWad>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<SkinPatchStore.JournalPart>();
        try
        {
            foreach (var part in parts)
            {
                if (part is null || part.ChunkBytes is not { Length: > 0 })
                    throw new InvalidDataException("恢复记录缺少原始数据");
                CheckTarget(directory, part.WadPath, part.OriginalMtimeUtcTicks);
                if (!files.TryGetValue(part.WadPath, out var wad))
                {
                    RequireStoppedGame();
                    files.Add(part.WadPath, wad = GameWad.Open(part.WadPath));
                }
                if (wad.Length != part.OriginalLength
                    || !wad.EntryBytesAt(part.EntryIndex).AsSpan().SequenceEqual(part.EntryBytes)
                    || !wad.HeaderChecksumBytes().AsSpan().SequenceEqual(part.HeaderChecksum))
                    throw new InvalidDataException("游戏文件版本已变化，未覆盖：" + part.WadPath);
                var entry = wad.Entries[part.EntryIndex];
                // 旧记录使用 int 保存 WAD 的 uint 偏移，2 GiB 之后的条目要按原始位模式核对。
                if (entry.Offset != unchecked((uint)part.ChunkOffset) || entry.CompressedSize != part.ChunkBytes.Length)
                    throw new InvalidDataException("恢复记录与原始文件位置不符");
                byte[] current = wad.ReadStoredAt(entry.Offset, part.ChunkBytes.Length);
                if (current.AsSpan().SequenceEqual(part.ChunkBytes)) continue;
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(current)), part.AppliedChunkSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("游戏文件已被其他程序修改，未覆盖：" + part.WadPath);
                pending.Add(part);
            }

            foreach (var part in pending)
            {
                var wad = files[part.WadPath];
                long offset = wad.Entries[part.EntryIndex].Offset;
                RequireStoppedGame();
                wad.WriteStoredAt(offset, part.ChunkBytes);
                if (!wad.ReadStoredAt(offset, part.ChunkBytes.Length).AsSpan().SequenceEqual(part.ChunkBytes))
                    throw new IOException("还原后文件校验失败：" + part.WadPath);
            }
        }
        finally
        {
            foreach (var wad in files.Values) wad.Dispose();
        }
        foreach (var part in parts.DistinctBy(item => item.WadPath, StringComparer.OrdinalIgnoreCase))
        {
            RequireStoppedGame();
            File.SetLastWriteTimeUtc(part.WadPath, new DateTime(part.OriginalMtimeUtcTicks, DateTimeKind.Utc));
        }
    }

    private void RestoreLegacy(SkinPatchStore.Journal journal, SkinPatchStore.Applied applied)
    {
        CheckTarget(applied.GameDirectory, journal.WadPath, journal.OriginalMtimeUtcTicks);
        if (journal.EntryBytes is not { Length: GameWad.EntrySize } || journal.HeaderChecksum is not { Length: 8 }
            || journal.AppliedEntryBytes is not { Length: GameWad.EntrySize } || journal.ChunkBytes is not { Length: > 0 })
            throw new InvalidDataException("旧版恢复记录不完整");
        using (var wad = GameWad.Open(journal.WadPath))
        {
            // 旧版只追加一个数据块。截断前必须确认原始数据仍在原位置，尾部没有其他条目引用。
            long originalOffset = BinaryPrimitives.ReadUInt32LittleEndian(journal.EntryBytes.AsSpan(8));
            int originalSize = BinaryPrimitives.ReadInt32LittleEndian(journal.EntryBytes.AsSpan(12));
            long appendedOffset = BinaryPrimitives.ReadUInt32LittleEndian(journal.AppliedEntryBytes.AsSpan(8));
            int appendedSize = BinaryPrimitives.ReadInt32LittleEndian(journal.AppliedEntryBytes.AsSpan(12));
            long tableEnd = GameWad.HeaderSize + (long)wad.Count * GameWad.EntrySize;
            if (originalOffset < tableEnd || originalOffset != unchecked((uint)journal.ChunkOffset)
                || originalSize != journal.ChunkBytes.Length || originalOffset + originalSize > journal.OriginalLength
                || appendedOffset != journal.OriginalLength || appendedSize <= 0
                || appendedOffset + appendedSize != applied.AppliedLength
                || !journal.EntryBytes.AsSpan(0, 8).SequenceEqual(journal.AppliedEntryBytes.AsSpan(0, 8))
                || wad.Entries.Any(entry => entry.Index != journal.EntryIndex
                    && (entry.CompressedSize < 0 || entry.Offset + (long)entry.CompressedSize > journal.OriginalLength))
                || !wad.ReadStoredAt(originalOffset, originalSize).AsSpan().SequenceEqual(journal.ChunkBytes))
                throw new InvalidDataException("旧版恢复记录与原始文件范围或内容不符，已取消还原");
            byte[] current = wad.EntryBytesAt(journal.EntryIndex);
            if (current.AsSpan().SequenceEqual(journal.EntryBytes) && wad.Length == journal.OriginalLength
                && wad.HeaderChecksumBytes().AsSpan().SequenceEqual(journal.HeaderChecksum)) return;
            if (wad.Length != applied.AppliedLength || !current.AsSpan().SequenceEqual(journal.AppliedEntryBytes))
                throw new InvalidDataException("游戏文件已更新或修复，未覆盖");
            RequireStoppedGame();
            wad.Restore(new GameWad.CommitResult(journal.EntryIndex, journal.OriginalLength,
                journal.EntryBytes, journal.ChunkBytes, journal.HeaderChecksum));
        }
        RequireStoppedGame();
        File.SetLastWriteTimeUtc(journal.WadPath, new DateTime(journal.OriginalMtimeUtcTicks, DateTimeKind.Utc));
    }

    private ClientFeatureResult Pending(string message, bool waitForExit = false, bool retry = false)
    {
        if (retry) message += "。将自动重试";
        _recoveryPending = true;
        _needsRepair = !waitForExit && !retry;
        if (waitForExit || retry)
        {
            StartWatch();
            _gameSeen = waitForExit;
            if (retry) _retryAt = DateTime.UtcNow.AddSeconds(15);
        }
        else
        {
            _retryAt = DateTime.MaxValue;
            _watch?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        if (!_status.Applied || _status.Message != message)
        {
            _status = new(true, message);
            RuntimeDiagnostics.Report("落盘换肤", "待恢复", message);
            Notify();
        }
        return ClientFeatureResult.Failure(message);
    }

    private static string BuildNote(SkinChannelBuild build) =>
        $"{(build.BorrowedGlobal ? "Global 借位" : "直塞")} {build.Writes.Count} 槽 / skin0 "
        + $"{build.ChampionWrite.CompressedSize} 字节";

    /// <summary>写盘后盯游戏进程：真正起来过再退出就还原；没起来则 5 分钟后还原。</summary>
    private void StartWatch()
    {
        if (_disposed) return;
        _gameSeen = false;
        _missingSince = DateTime.MinValue;
        _phaseProbeInFlight = false;
        _phaseRetryAt = DateTime.MinValue;
        _appliedAt = DateTime.UtcNow;
        _retryAt = DateTime.MaxValue;
        _watch ??= new System.Threading.Timer(_ => WatchTick(), null, Timeout.Infinite, Timeout.Infinite);
        _watch.Change(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    private void WatchTick()
    {
        lock (Gate)
        {
            if (_disposed || !_status.Applied) return;
            if (GameMayBeRunning()) { _gameSeen = true; _missingSince = DateTime.MinValue; return; }
            if (_gameSeen)
            {
                if (_missingSince == DateTime.MinValue) { _missingSince = DateTime.UtcNow; return; }
                double missing = (DateTime.UtcNow - _missingSince).TotalSeconds;
                if (missing < 1) return;
                // 进程退出后向 LCU 确认对局阶段：已经离开对局就立即还原（约 1 秒），
                // 仍在 InProgress 说明可能是重连过程，保留补丁继续等待。
                if (_gameFlowPhase is not null && missing < 20)
                {
                    if (!_phaseProbeInFlight && DateTime.UtcNow >= _phaseRetryAt)
                    {
                        _phaseProbeInFlight = true;
                        _phaseRetryAt = DateTime.UtcNow.AddSeconds(1);
                        _ = ProbeGameFlowPhaseAsync();
                    }
                    return;
                }
                RestoreAfterGame();
            }
            else if (_recoveryPending)
            {
                if (DateTime.UtcNow >= _retryAt) Restore("重试还原");
            }
            else if (DateTime.UtcNow - _appliedAt > TimeSpan.FromMinutes(5))
            {
                Restore("没有进入游戏");
            }
        }
    }

    private async Task ProbeGameFlowPhaseAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            string? raw = await _gameFlowPhase!(timeout.Token).ConfigureAwait(false);
            string phase = (raw ?? "").Trim().Trim('"');
            lock (Gate)
            {
                if (_disposed || !_status.Applied) return;
                if (phase.Contains("InProgress", StringComparison.OrdinalIgnoreCase)
                    || phase.Contains("Reconnect", StringComparison.OrdinalIgnoreCase))
                {
                    _missingSince = DateTime.UtcNow;
                    return;
                }
                if (phase.Length > 0) RestoreAfterGame();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException
            or System.Text.Json.JsonException)
        {
        }
        finally
        {
            lock (Gate) _phaseProbeInFlight = false;
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watch?.Dispose();
            _watch = null;
            if (!GameMayBeRunning()) Restore("助手退出");
        }
    }

    private void Notify()
    {
        try { Changed?.Invoke(); }
        catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
    }
}
