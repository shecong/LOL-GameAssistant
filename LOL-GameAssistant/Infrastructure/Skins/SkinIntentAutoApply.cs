using LOL_GameAssistant.Domain.LeagueClient;
using System.Text;
using System.Text.Json;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// Turns a champion-select skin click into a skin application.
///
/// Two intent sources are merged:
/// 1. the LCU champion-select session (authoritative; the client UI writes
///    selectedSkinId there and the event stream mirrors it with zero extra IO);
/// 2. the Pengu plugin's <c>runtime.json</c> (instant when the client's request
///    transport is hookable, but it depends on the client bundle layout).
///
/// The session source exists because the 2026 client update moved champion select
/// into a frame the plugin cannot see; relying on the request hook alone silently
/// disables skin unlocking.
/// </summary>
public sealed class SkinIntentAutoApply : IDisposable
{
    private static readonly byte[] KeyPattern = Encoding.Unicode.GetBytes("_sc_intent");
    private static readonly TimeSpan DuplicateWindow = TimeSpan.FromMilliseconds(2500);

    private sealed record SkinIntent(int ChampionId, int SkinId, int ChromaId, long At, string Source)
    {
        internal string Key => $"{ChampionId}:{SkinId}:{ChromaId}:{At}";
        internal string SelectionKey => $"{ChampionId}:{SkinId}:{ChromaId}";
    }

    private readonly ICslolSkinService _files;
    private readonly ISkinCoreService _core;
    private readonly Wad.SkinPatchEngine _patch;
    private readonly Application.Skins.IForeignSkinService? _foreign;
    private readonly LoadoutTicker _loadoutTicker;
    private readonly IApplicationSettingsStore _settings;
    private readonly ILcuRequestSender _lcu;
    private readonly Func<string> _pluginsDirectory;
    private readonly string _levelDbDirectory;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile GameFlowPhase _phase;
    private Task? _worker;
    private int _disposed;
    private (string Path, long Length, DateTime Modified)? _pluginStamp;
    private (string, long, DateTime) _intentStamp;
    private long _lastLogDiscovery;
    private int _resetIntent;
    private int _restoreRequested;
    private int _releaseFileRequested;
    private long _draftStartedAt;
    private long _gameId;
    private int _draftChampion;
    private CancellationTokenSource? _activeTick;

    internal void SetPhase(GameFlowPhase phase)
    {
        var previous = _phase;
        if (previous == phase || Volatile.Read(ref _disposed) != 0) return;
        _phase = phase;
        if (phase is GameFlowPhase.GameStart or GameFlowPhase.InProgress && RuntimeDiagnostics.Enabled
            && _files is OptionalCslolSkinService files && _settings.ReadRuntime().SkinEngineMode == SkinEngineMode.File)
            files.ReportGamePhase(phase == GameFlowPhase.GameStart ? "游戏启动" : "进入对局");
        bool ended = phase is GameFlowPhase.Lobby or GameFlowPhase.WaitingForStats or GameFlowPhase.EndOfGame
            or GameFlowPhase.Matchmaking or GameFlowPhase.ReadyCheck;
        if (phase == GameFlowPhase.ChampSelect || ended ||
            phase is GameFlowPhase.None or GameFlowPhase.Closed or GameFlowPhase.TerminatedInError)
        {
            if (phase != GameFlowPhase.ChampSelect && _foreign is ForeignSkinPatchService service)
                service.EndSelection();
            lock (_intentSync)
            {
                _gameId = 0;
                _draftChampion = 0;
                InvalidateDraftLocked();
                // 短暂断线只取消旧请求，不把它当成对局结束。
                if (ended) Interlocked.Exchange(ref _restoreRequested, 1);
                if (ended || phase == GameFlowPhase.ChampSelect || previous == GameFlowPhase.ChampSelect)
                    Interlocked.Exchange(ref _releaseFileRequested, 1);
            }
        }
        Signal();
    }

    private void InvalidateDraftLocked()
    {
        _draftStartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _latestIntent = null;
        Interlocked.Exchange(ref _resetIntent, 1);
        if (_activeTick is not null) _ = _activeTick.CancelAsync();
    }

    // 和自动应用在同一个工作循环执行，上一局的还原不能晚于下一局的应用。
    private async Task RestoreAfterChampSelectAsync(CancellationToken token)
    {
        if (_foreign is ForeignSkinPatchService service)
            await service.RestoreAfterSelectionAsync(token).ConfigureAwait(false);
        else if (_foreignCommitted) _foreign?.Restore("离开选人/对局结束还原");
        _foreignCommitted = false;
        if (_patch.IsApplied) _patch.Restore("离开选人/对局结束还原");
    }

    private void QueueFileRelease()
    {
        Interlocked.Exchange(ref _releaseFileRequested, 1);
        Signal();
    }

    // 只回收选人自动启动的进程。结算界面有时早于游戏进程退出，需要等到它真正退出。
    private async Task<bool> ReleaseFileIntentAsync(CancellationToken token)
    {
        if (_phase is GameFlowPhase.InProgress or GameFlowPhase.Reconnect) return true;
        if (_files is OptionalCslolSkinService { HasIntentOverlay: false }) return true;
        try
        {
            await _files.ReleaseIntentOverlayAsync(token).ConfigureAwait(false);
            return _files is not OptionalCslolSkinService { HasIntentOverlay: true };
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            SetStatus("自动覆盖尚未停止，将重试。" + error.Message);
            return false;
        }
    }

    private void ResetDraft()
    {
        ClearPending();
        ClearWritten();
        _loadoutTicker.Reset();
        _seenKey = _lastAppliedKey = _lastAppliedSelection = _memoryAttemptKey = "";
        _lastAppliedAt = _memoryAttemptAt = _recentChromaAt = DateTime.MinValue;
        _recentChromaParent = 0;
        _logPrimed = false;
        _logPath = _logPartial = "";
        _nextLogProbe = DateTime.MinValue;
        _lastLogDiscovery = 0;
    }

    private void Signal()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* a refresh is already queued */ }
        catch (ObjectDisposedException) { /* shutdown */ }
    }

    internal static int DelayFor(GameFlowPhase phase, bool pending) => phase switch
    {
        GameFlowPhase.ChampSelect => 400,
        GameFlowPhase.GameStart or GameFlowPhase.InProgress when pending => 2000,
        _ => Timeout.Infinite
    };
    private readonly ChampSelectSkinWatcher _sessionWatcher = new();
    private readonly object _intentSync = new();
    private SkinIntent? _latestIntent;
    private string _seenKey = "";
    private string _pendingKey = "";
    private string _pendingSelection = "";
    private string _lastAppliedKey = "";
    private string _lastAppliedSelection = "";
    private DateTime _lastAppliedAt = DateTime.MinValue;
    /// <summary>本次选人已经写盘的那次选择；置位后 Rose 的语义是“后续改动一律忽略”。</summary>
    private string _writtenIntentKey = "";
    /// <summary>下一轮唤醒间隔：阈值临近时按剩余时间精确唤醒，不再固定 400ms。</summary>
    private int _nextWakeMs = Timeout.Infinite;
    private string _memoryAttemptKey = "";
    private DateTime _memoryAttemptAt = DateTime.MinValue;
    private string _status = "";
    private DateTime _nextLevelDbScan = DateTime.MinValue;
    private string _logPath = "";
    private long _logOffset;
    private string _logPartial = "";
    private DateTime _nextLogProbe = DateTime.MinValue;
    private bool _logPrimed;
    private string _bridgeDirectory = "";

    private bool _foreignCommitted;
    private int _recentChromaParent;
    private DateTime _recentChromaAt = DateTime.MinValue;

    public SkinIntentAutoApply(ICslolSkinService files, ISkinCoreService core,
        IApplicationSettingsStore settings, Func<string> pluginsDirectory, ILcuRequestSender lcu,
        Wad.SkinPatchEngine patch, Application.Skins.IForeignSkinService? foreign = null)
    {
        _files = files;
        _core = core;
        _settings = settings;
        _lcu = lcu;
        _pluginsDirectory = pluginsDirectory;
        _patch = patch;
        _foreign = foreign;
        _loadoutTicker = new LoadoutTicker(lcu);
        _levelDbDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Riot Games", "League of Legends", "Cache", "Local Storage", "leveldb");
    }

    public string CurrentStatus => Volatile.Read(ref _status);

    private SkinIntent? LatestIntent
    {
        get { lock (_intentSync) return _latestIntent; }
    }

    public void Start()
    {
        // 事件一到就判定皮肤变化，避免客户端“先乐观选中、再被服务器回退”的瞬时值被轮询漏掉。
        ChampionSelectSessionCache.Shared.Changed += OnChampionSelectChanged;
        // Anything already stored is stale by definition: only a new click should apply.
        try { RefreshPluginIntent(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _seenKey = LatestIntent?.Key ?? "";
        ClearPending();
        _worker = Task.Run(LoopAsync);
    }

    private void OnChampionSelectChanged()
    {
        if (_phase != GameFlowPhase.ChampSelect) return;
        RefreshSessionIntent();
        Signal();
    }

    private async Task LoopAsync()
    {
        var token = _lifetime.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(_nextWakeMs, token).ConfigureAwait(false);
                _nextWakeMs = Timeout.Infinite;
                bool retryRelease = Interlocked.Exchange(ref _releaseFileRequested, 0) != 0
                    && !await ReleaseFileIntentAsync(token).ConfigureAwait(false);
                if (retryRelease)
                {
                    Interlocked.Exchange(ref _releaseFileRequested, 1);
                    _nextWakeMs = 2000;
                }
                if (Interlocked.Exchange(ref _restoreRequested, 0) != 0)
                    await RestoreAfterChampSelectAsync(token).ConfigureAwait(false);
                if (retryRelease) continue;
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(token);
                lock (_intentSync)
                {
                    if (Volatile.Read(ref _restoreRequested) != 0 || Volatile.Read(ref _releaseFileRequested) != 0) continue;
                    if (Interlocked.Exchange(ref _resetIntent, 0) != 0) ResetDraft();
                    if (_phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart or GameFlowPhase.InProgress))
                        continue;
                    _activeTick = tick;
                }
                try { await TickAsync(tick.Token).ConfigureAwait(false); }
                finally { lock (_intentSync) _activeTick = null; }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { /* 新的选人会话已取代旧请求。 */ }
            catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        // 默认按阶段节奏唤醒；写盘阈值临近时由写盘分支改成更精确的间隔。
        _nextWakeMs = DelayFor(_phase, _pendingKey.Length != 0);
        if (_phase is GameFlowPhase.ChampSelect or GameFlowPhase.GameStart)
        {
            RefreshPluginIntent();
            RefreshSessionIntent();
            await RefreshLogIntentAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        if (_phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart or GameFlowPhase.InProgress)) return;

        SkinIntent? intent = LatestIntent;
        if (intent is null) return;

        if (!string.Equals(intent.Key, _seenKey, StringComparison.Ordinal))
        {
            _seenKey = intent.Key;
            // 双通道可能报同一次点击：已在等待应用的意图保持不动，
            // 文件覆盖已停止或退出后，用户可以立即重新选择同一款皮肤。
            bool duplicate = (_pendingKey.Length > 0 &&
                    string.Equals(intent.SelectionKey, _pendingSelection, StringComparison.Ordinal))
                || (string.Equals(intent.SelectionKey, _lastAppliedSelection, StringComparison.Ordinal) &&
                    DateTime.UtcNow - _lastAppliedAt < DuplicateWindow &&
                    (_settings.ReadRuntime().SkinEngineMode != SkinEngineMode.File || HasActiveFileIntent));
            if (duplicate)
                return;
            _pendingKey = intent.Key;
            _pendingSelection = intent.SelectionKey;
        }
        if (_pendingKey.Length == 0)
            return;

        var settings = _settings.ReadRuntime();
        switch (settings.SkinEngineMode)
        {
            case SkinEngineMode.Memory when _core.Enabled:
                await ApplyMemoryAsync(intent, token).ConfigureAwait(false);
                return;
            case SkinEngineMode.Memory:
                SetStatus($"内存换肤未启用（skin={intent.SkinId}），开启后自动应用");
                return;
            case SkinEngineMode.File:
                await ApplyFileAsync(intent, token).ConfigureAwait(false);
                return;
            case SkinEngineMode.Patch:
                await ApplyPatchAsync(intent, token).ConfigureAwait(false);
                return;
            case SkinEngineMode.Foreign when _foreign?.Enabled == true:
                await ApplyForeignAsync(intent, token).ConfigureAwait(false);
                return;
            default:
                SetStatus($"当前换肤模式（{settings.SkinEngineMode}）不支持自动换肤，已忽略本次点击");
                ClearPending();
                return;
        }
    }

    /// <summary>插件通道：runtime.json 里的 skinIntent 字段。</summary>
    private void RefreshPluginIntent()
    {
        if (!TryReadPluginIntent(out int championId, out int skinId, out int chromaId, out long at))
            return;
        string key = $"{championId}:{skinId}:{chromaId}:{at}";
        lock (_intentSync)
        {
            if (at < _draftStartedAt || string.Equals(key, _latestIntent?.Key, StringComparison.Ordinal)) return;
            // 会话通道总是比插件更“新”；旧插件的残留意图不能把新点击顶掉。
            if (_latestIntent is { } current && at < current.At) return;
            _latestIntent = new SkinIntent(championId, skinId, chromaId, at, "pengu");
        }
    }

    /// <summary>会话通道：LCU 事件流已经推送的选人快照，读取不产生任何 HTTP 请求。</summary>
    private void RefreshSessionIntent()
    {
        lock (_intentSync)
        {
            ChampionSelectSessionCache cache = ChampionSelectSessionCache.Shared;
            cache.TryGetCurrent(out var session);
            ChampSelectSkinState? state = ChampSelectSkinReader.FromSession(session);
            if (session is not null)
            {
                // 连续两次选人的阶段名可能相同，交换英雄也不一定产生阶段事件。
                bool newGame = session.GameId > 0 && _gameId > 0 && session.GameId != _gameId;
                int champion = state?.ChampionId ?? 0;
                if (newGame || (champion > 0 && _draftChampion > 0 && champion != _draftChampion))
                {
                    InvalidateDraftLocked();
                    if (newGame) Interlocked.Exchange(ref _restoreRequested, 1);
                    QueueFileRelease();
                }
                if (session.GameId > 0) _gameId = session.GameId;
                if (champion > 0 || newGame) _draftChampion = champion;
            }
            if (_sessionWatcher.Observe(cache.Epoch, state, DateTime.UtcNow) is not { } clicked)
                return;
            _latestIntent = new SkinIntent(clicked.ChampionId, clicked.SkinId, clicked.ChromaId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "session");
        }
    }

    /// <summary>
    /// 日志通道：客户端自己会把每次点击写进 LeagueClientUx.log。
    /// 未拥有/被服务器拒绝的皮肤点击不会进选人会话，但一定写日志，
    /// 这条通道负责“识别到点了什么”，再交给换肤引擎。
    /// </summary>
    private async Task RefreshLogIntentAsync(CancellationToken token)
    {
        if (DateTime.UtcNow < _nextLogProbe) return;
        _nextLogProbe = DateTime.UtcNow.AddMilliseconds(400);
        string path = _logPath;
        if (Environment.TickCount64 >= _lastLogDiscovery)
        {
            _lastLogDiscovery = Environment.TickCount64 + 5000;
            path = ResolveUxLogPath();
        }
        if (path.Length == 0) return;
        if (!string.Equals(path, _logPath, StringComparison.OrdinalIgnoreCase))
        {
            // 首次定位日志直接跳到文件末尾：否则会把上一局的历史点击当成新意图
            // （实测重启助手后 2 秒内就冒出上一次的点击，英雄对不上整局不写盘）。
            long skip = _logPrimed ? 0 : SafeLength(path);
            _logPath = path;
            _logOffset = skip;
            _logPartial = "";
            _logPrimed = true;
        }
        foreach (string line in ReadNewLogLines())
            await HandleLogLineAsync(line, token).ConfigureAwait(false);
    }

    private string ResolveUxLogPath()
    {
        try
        {
            // 国服和外服的客户端日志是两个目录：取最近写入的那个，否则外服在玩却一直读国服的旧日志。
            var settings = _settings.Load();
            FileInfo? newest = null;
            string? fileGame = FileSkinGamePath.Resolve(settings.CslolGamePath, settings.GameClientPath);
            foreach (string? configured in new[] { fileGame, settings.ForeignSkinGamePath })
            {
                string gamePath = CslolSkinService.ResolveGameDirectory(configured ?? "") ?? "";
                if (gamePath.Length == 0) continue;
                string clientDirectory = Path.GetFullPath(Path.Combine(gamePath, "..", "LeagueClient"));
                if (!Directory.Exists(clientDirectory)) continue;
                foreach (string file in Directory.GetFiles(clientDirectory, "*LeagueClientUx.log"))
                {
                    var info = new FileInfo(file);
                    if (newest is null || info.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = info;
                }
            }
            return newest?.FullName ?? "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    private static long SafeLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
    }

    private List<string> ReadNewLogLines()
    {
        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < _logOffset)
            {
                _logOffset = 0;
                _logPartial = "";
            }
            if (stream.Length == _logOffset) return lines;
            stream.Seek(_logOffset, SeekOrigin.Begin);
            var buffer = new byte[stream.Length - _logOffset];
            int read = stream.Read(buffer, 0, buffer.Length);
            _logOffset += read;
            string text = _logPartial + Encoding.UTF8.GetString(buffer, 0, read);
            int start = 0;
            for (int index = 0; index < text.Length; index++)
            {
                if (text[index] != '\n') continue;
                lines.Add(text[start..index].TrimEnd('\r'));
                start = index + 1;
            }
            _logPartial = start < text.Length ? text[start..] : "";
            if (_logPartial.Length > 8192) _logPartial = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return lines;
    }

    private async Task HandleLogLineAsync(string line, CancellationToken token)
    {
        if (line.Length == 0) return;
        int id = 0;
        bool chroma = false;
        const string ChromaMarker = "click chroma skin button, skinId:";
        const string SkinMarker = "change skin selection item, skinId:";
        int marker = line.IndexOf(ChromaMarker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            id = ParseFollowingNumber(line, marker + ChromaMarker.Length);
            chroma = true;
        }
        else
        {
            marker = line.IndexOf(SkinMarker, StringComparison.Ordinal);
            if (marker < 0) return;
            id = ParseFollowingNumber(line, marker + SkinMarker.Length);
        }
        if (id <= 0) return;
        (int championId, int skinId, int chromaId) = await ResolveLogTargetAsync(id, chroma, token).ConfigureAwait(false);
        if (skinId <= 0) return;
        // 炫彩点击后客户端还会补一条“选中了父皮肤”，那是同一次操作的回显。
        if (!chroma && _recentChromaParent == skinId && DateTime.UtcNow - _recentChromaAt < TimeSpan.FromSeconds(2))
            return;
        if (chroma)
        {
            _recentChromaParent = skinId;
            _recentChromaAt = DateTime.UtcNow;
        }
        long at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_intentSync)
        {
            token.ThrowIfCancellationRequested();
            var intent = new SkinIntent(championId, skinId, chromaId, at, "log");
            if (string.Equals(intent.Key, _latestIntent?.Key, StringComparison.Ordinal)) return;
            _latestIntent = intent;
            RuntimeDiagnostics.Report("皮肤意图", "日志通道", $"识别到点击：champion={championId} skin={skinId} chroma={chromaId}");
        }
    }

    private static int ParseFollowingNumber(string line, int start)
    {
        int value = 0;
        bool any = false;
        for (int index = start; index < line.Length; index++)
        {
            char ch = line[index];
            if (ch is >= '0' and <= '9')
            {
                value = value * 10 + (ch - '0');
                any = true;
                if (value > 99_999_999) return 0;
            }
            else if (any) break;
            else if (ch is ' ' or ':' or ',') continue;
            else break;
        }
        return any ? value : 0;
    }

    private async Task<(int ChampionId, int SkinId, int ChromaId)> ResolveLogTargetAsync(int id, bool chroma, CancellationToken token)
    {
        IReadOnlyList<CslolSkinEntry> catalog = _files.Catalog;
        if (catalog.Count == 0)
        {
            try { catalog = await _files.LoadCatalogAsync(token).ConfigureAwait(false); }
            catch (Exception error) when (CslolSkinService.IsResourceError(error) || error is InvalidOperationException)
            {
                catalog = Array.Empty<CslolSkinEntry>();
            }
        }
        string text = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        CslolSkinEntry? byChroma = catalog.FirstOrDefault(entry =>
            string.Equals(entry.ChromaId, text, StringComparison.Ordinal));
        if (byChroma is not null) return (byChroma.ChampionId, byChroma.SkinId, id);
        CslolSkinEntry? bySkin = catalog.FirstOrDefault(entry =>
            entry.SkinId == id && string.IsNullOrEmpty(entry.ChromaId));
        if (bySkin is not null) return (bySkin.ChampionId, bySkin.SkinId, 0);
        return chroma ? (0, 0, 0) : (id / 1000, id, 0);
    }

    /// <summary>内存换肤：游戏内直接写皮肤编号，等游戏进程起来后再应用。</summary>
    private async Task ApplyMemoryAsync(SkinIntent intent, CancellationToken token)
    {
        if (!CslolSkinService.IsGameRunning()) return;
        string key = intent.Key;
        if (!string.Equals(_memoryAttemptKey, key, StringComparison.Ordinal))
        {
            _memoryAttemptKey = key;
            _memoryAttemptAt = DateTime.MinValue;
        }
        if ((DateTime.UtcNow - _memoryAttemptAt) < TimeSpan.FromSeconds(2)) return;
        _memoryAttemptAt = DateTime.UtcNow;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SkinCoreReply catalog = await _core.GetCatalogAsync(token).ConfigureAwait(false);
            if (!catalog.Ok)
            {
                SetStatus($"内存换肤目录不可用：{catalog.Error}");
                return;
            }
            int skinNum = intent.ChampionId > 0 ? intent.SkinId - intent.ChampionId * 1000 : intent.SkinId % 1000;
            if (skinNum < 0) skinNum = 0;
            SkinEntry? entry = catalog.Entries.FirstOrDefault(item => item.SkinNum == skinNum)
                ?? (skinNum >= 100 ? catalog.Entries.FirstOrDefault(item => item.SkinNum == skinNum % 100) : null);
            if (entry is null)
            {
                SetStatus($"内存换肤目录里没有 skinNum={skinNum}（skin={intent.SkinId}）");
                return;
            }
            SkinCoreReply applied = await _core.ApplyAsync(catalog.Session, entry.EntryId, token).ConfigureAwait(false);
            if (applied.Ok)
            {
                ClearPending();
                _lastAppliedSelection = intent.SelectionKey;
                _lastAppliedAt = DateTime.UtcNow;
                SetStatus($"已应用 {entry.Name}");
            }
            else SetStatus($"内存换肤应用失败：{applied.Error}");
        }
        finally { _gate.Release(); }
    }

    /// <summary>落盘换肤：把客户端自带的皮肤定义重键成基础皮肤，写进游戏 WAD，退出后还原。</summary>
    private async Task ApplyPatchAsync(SkinIntent intent, CancellationToken token)
    {
        if (await ShouldWriteAsync(intent, "皮肤", token).ConfigureAwait(false) != WriteVerdict.Write) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            BaseSkinForceResult baseSkin = await BaseSkinForcer.ForceAsync(_lcu, intent.ChampionId, token).ConfigureAwait(false);
            RuntimeDiagnostics.Report("落盘换肤", "基础皮肤", baseSkin.Message);
            var result = await _patch.ApplyAsync(intent.ChampionId, intent.SkinId, intent.ChromaId, token).ConfigureAwait(false);
            if (result.Succeeded)
            {
                ClearPending();
                MarkWritten(intent);
            }
            SetStatus(baseSkin.BaseSelected ? result.Message : result.Message + "；" + baseSkin.Message);
        }
        finally { _gate.Release(); }
    }

    /// <summary>外服换肤：写入外服游戏目录的英雄 WAD（同一套落盘引擎）。</summary>
    private async Task ApplyForeignAsync(SkinIntent intent, CancellationToken token)
    {
        if (_foreign is null) return;
        if (await ShouldWriteAsync(intent, "外服皮肤", token).ConfigureAwait(false) != WriteVerdict.Write) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            ClearPending();
            if (!_foreign.Enabled || _phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart)
                || LatestIntent?.Key != intent.Key) return;
            var result = _foreign is ForeignSkinPatchService service
                ? await service.ApplyIntentAsync(intent.ChampionId, intent.SkinId, intent.ChromaId, intent.At, token).ConfigureAwait(false)
                : await _foreign.ApplyAsync(intent.ChampionId, intent.SkinId, intent.ChromaId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Succeeded)
            {
                _foreignCommitted = true;
                MarkWritten(intent);
            }
            SetStatus(result.Message);
        }
        finally { _gate.Release(); }
    }

    private bool HasActiveFileIntent => _files is OptionalCslolSkinService service
        ? service.HasIntentOverlay : _files.IsRunning;

    /// <summary>游戏外换肤：进游戏前用 CSLOL 预挂载目标皮肤。</summary>
    private async Task ApplyFileAsync(SkinIntent intent, CancellationToken token)
    {
        var fileService = _files as OptionalCslolSkinService;
        long stopVersion = fileService?.StopVersion ?? 0;
        bool IsCurrentSelection()
        {
            if (fileService != null && fileService.StopVersion != stopVersion) return false;
            lock (_intentSync)
            {
                if (token.IsCancellationRequested || _resetIntent != 0 || _latestIntent is not { } latest ||
                    latest.SelectionKey != intent.SelectionKey) return false;
                // 同一次点击经不同通道到达，时间戳可能不同。合并这次回显，不中断正在准备的同一选择。
                _seenKey = latest.Key;
                return true;
            }
        }

        // 同一个意图在冷却窗口内只执行一次。
        string intentKey = intent.Key;
        if (intentKey.Length > 0 && intentKey == _lastAppliedKey &&
            DateTime.UtcNow - _lastAppliedAt < TimeSpan.FromSeconds(5) && HasActiveFileIntent)
        {
            ClearPending();
            return;
        }
        if (CslolSkinService.IsGameRunning())
        {
            SetStatus("游戏已启动，跳过本次预挂载");
            ClearPending();
            return;
        }
        int? requestedSlot = FileSkinSlotSelection.RequestedSlot(intent.ChampionId, intent.SkinId, intent.ChromaId);
        if (requestedSlot is null)
        {
            SetStatus($"选肤意图与英雄不匹配（champion={intent.ChampionId} skin={intent.SkinId}），未覆盖");
            ClearPending();
            QueueFileRelease();
            return;
        }
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int? confirmed = await FileSkinSlotSelection.ReadStableSlotAsync(intent.ChampionId,
                ct => _lcu.GetStringAsync(FileSkinSlotSelection.SessionEndpoint, ct), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_settings.ReadRuntime().SkinEngineMode != SkinEngineMode.File || !IsCurrentSelection())
            {
                // 等待期间用户又点了别的皮肤：保留新意图，交给下一轮。
                ClearPending();
                return;
            }
            CslolSkinEntry? entry = null;
            if (confirmed is int slot && slot != requestedSlot)
            {
                IReadOnlyList<CslolSkinEntry> catalog = _files.Catalog;
                if (catalog.Count == 0) catalog = await _files.LoadCatalogAsync(token).ConfigureAwait(false);
                entry = FileSkinSlotSelection.FindTarget(catalog, intent.ChampionId, intent.SkinId, intent.ChromaId);
            }
            token.ThrowIfCancellationRequested();
            var settings = _settings.Load();
            if (settings.SkinEngineMode != SkinEngineMode.File
                || _phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart) || !IsCurrentSelection())
            {
                ClearPending();
                return;
            }
            var route = FileSkinSlotSelection.Choose(confirmed, requestedSlot, entry);
            if (entry is null || route is FileSkinSlotRoute.Native or FileSkinSlotRoute.Unknown or FileSkinSlotRoute.Unsupported)
            {
                ClearPending();
                QueueFileRelease();
                SetStatus(route switch
                {
                    FileSkinSlotRoute.Native => $"英雄 {intent.ChampionId} 的 skin{confirmed} 已由客户端选中，无需文件覆盖",
                    FileSkinSlotRoute.Unknown => $"未确认英雄 {intent.ChampionId} 的实际皮肤槽位，未自动覆盖；可在换肤页手动应用",
                    _ => $"未找到可用目标皮肤资源（英雄 {intent.ChampionId} · skin{requestedSlot}）"
                });
                return;
            }
            string? gamePath = FileSkinGamePath.Resolve(settings.CslolGamePath, settings.GameClientPath);
            if (gamePath is null)
            {
                ClearPending();
                SetStatus("游戏外换肤目录不可用，请先选择有效的 Game 目录。");
                QueueFileRelease();
                return;
            }
            int sourceSlot = confirmed.GetValueOrDefault();
            // 统一走 mod-tools 完整 mkoverlay（overlay-cache 按皮肤复用），不再走“英雄基座 + 增量 WadPatcher”。
            // 原因：同一 chunk 可能同时存在于英雄 WAD 和地图/核心 WAD（例如提莫的
            // data/characters/teemomushroom/skins/skin0.bin 同时存在于 Teemo.wad.client 和 Map12.wad.client）。
            // 增量路径只改英雄 WAD 的 overlay，地图 overlay 仍留着上一个皮肤的压缩字节，
            // 游戏跨 WAD 同哈希内容校验会失败，挂载 Teemo.wad.client 时抛 ALE-18967994 Inconsistent。
            SetStatus($"正在预挂载 {entry.DisplayName}（{(route == FileSkinSlotRoute.Default ? "skin0" : "覆盖 skin" + sourceSlot)}）");
            RuntimeDiagnostics.Report("游戏外换肤", "选人请求",
                $"英雄 {entry.ChampionKey}，皮肤 {entry.SkinId}，客户端 skin{sourceSlot}，阶段 {_phase}");
            CslolApplyResult? result = fileService == null
                ? await _files.ApplyFromIntentAsync(gamePath, entry, token, sourceSlot).ConfigureAwait(false)
                : await fileService.ApplyPendingIntentAsync(gamePath, entry, token, sourceSlot, stopVersion).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var current = _settings.Load();
            if (current.SkinEngineMode != SkinEngineMode.File || !IsCurrentSelection()
                || !string.Equals(gamePath, FileSkinGamePath.Resolve(current.CslolGamePath, current.GameClientPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                ClearPending();
                QueueFileRelease();
                return;
            }
            if (result is { Ok: true })
            {
                ClearPending();
                if (fileService is { HasIntentOverlay: false })
                {
                    SetStatus("自动换肤进程已退出或已被手动应用替换。");
                    return;
                }
                _lastAppliedKey = intentKey;
                _lastAppliedSelection = intent.SelectionKey;
                _lastAppliedAt = DateTime.UtcNow;
                SetStatus(result.ResourceReview is { } review
                    ? $"已准备 {entry.DisplayName}（skin{sourceSlot}，PID {result.RunoverlayPid}），{review.Summary}"
                    : $"已启动 {entry.DisplayName} 的换肤进程（skin{sourceSlot}，PID {result.RunoverlayPid}），尚未确认局内效果。");
            }
            else
            {
                // 失败后丢弃本次意图，避免轮询反复启动工具。
                ClearPending();
                QueueFileRelease();
                SetStatus(result?.Stage == "manual-slot-active"
                    ? result.Message
                    : $"预挂载失败：{result?.Stage} {result?.Message}");
            }
        }
        catch (Exception error) when (CslolSkinService.IsResourceError(error) || error is InvalidOperationException)
        {
            ClearPending();
            QueueFileRelease();
            SetStatus("游戏外换肤未应用：" + error.Message);
        }
        finally { _gate.Release(); }
    }

    private void ClearPending()
    {
        _pendingKey = "";
        _pendingSelection = "";
    }

    private enum WriteVerdict { Wait, Ignore, Write }

    /// <summary>
    /// Rose 的写盘时序：选人全程只记录意图；倒计时剩 <c>SkinWriteThresholdMs</c> 毫秒才写盘；
    /// 本次选人写过一次之后，后续改动一律忽略（写盘窗口只有几百毫秒，再重写只会撕裂文件）。
    /// </summary>
    private async Task<WriteVerdict> ShouldWriteAsync(SkinIntent intent, string label, CancellationToken token)
    {
        LoadoutTick loadout = await _loadoutTicker.PollAsync(_phase, intent.ChampionId, token).ConfigureAwait(false);
        int threshold = Math.Clamp(_settings.ReadRuntime().SkinWriteThresholdMs, 350, 2000);
        _loadoutTicker.ThresholdMs = threshold;
        if (!loadout.Ready)
        {
            SetStatus($"已记录{label} {intent.SkinId}，{loadout.Reason ?? "等待英雄锁定"}");
            return WriteVerdict.Wait;
        }
        if (loadout.RemainingMs > threshold)
        {
            _nextWakeMs = WakeBeforeThreshold(loadout.RemainingMs, threshold);
            SetStatus($"已记录{label} {intent.SkinId}，倒计时剩 {loadout.RemainingMs / 1000.0:0.0} 秒时写盘（LCU {_loadoutTicker.LastRawLeftMs}ms）");
            return WriteVerdict.Wait;
        }
        string written;
        lock (_intentSync) written = _writtenIntentKey;
        if (written.Length > 0 && !string.Equals(written, intent.Key, StringComparison.Ordinal))
        {
            SetStatus("已过写入阈值，忽略这次皮肤更改");
            ClearPending();
            return WriteVerdict.Ignore;
        }
        if (string.Equals(intent.Key, _lastAppliedKey, StringComparison.Ordinal))
        {
            ClearPending();
            return WriteVerdict.Ignore;
        }
        // Rose 的硬约束：游戏进程一旦起来就不再动游戏文件。
        if (CslolSkinService.IsGameRunning())
        {
            SetStatus("游戏已启动，跳过本次写盘");
            ClearPending();
            return WriteVerdict.Ignore;
        }
        // GameStart 时 PollAsync 直接返回 0ms，绕过英雄校验；写盘前再核一次归属。
        int lockedChampion = await LoadoutTicker.ReadLockedChampionAsync(_lcu, token).ConfigureAwait(false);
        if (lockedChampion > 0 && intent.ChampionId > 0 && lockedChampion != intent.ChampionId)
        {
            SetStatus($"意图英雄 {intent.ChampionId} 与当前锁定英雄 {lockedChampion} 不一致，本次不写盘");
            ClearPending();
            return WriteVerdict.Ignore;
        }
        RuntimeDiagnostics.Report("皮肤意图", "写盘时机",
            $"{label} skin={intent.SkinId} remaining={loadout.RemainingMs}ms rawLeft={_loadoutTicker.LastRawLeftMs}ms phase={loadout.Phase} threshold={threshold}ms");
        return WriteVerdict.Write;
    }

    /// <summary>
    /// 按“离阈值还有多久”唤醒。临近阈值 20ms 级；最后 3 秒改用 100ms 上限，
    /// 因为客户端会把残留倒计时直接跳掉（实测从 4.2s 跳到 GameStart），400ms 粒度抓不到。
    /// </summary>
    private static int WakeBeforeThreshold(int remainingMs, int thresholdMs)
    {
        int due = remainingMs - thresholdMs;
        if (due <= 0) return 20;
        // 距阈值 4 秒内就改用 100ms：客户端可能把剩下的 4 秒直接跳掉，等不到阈值那一刻。
        int cap = remainingMs <= thresholdMs + 4000 ? 100 : 400;
        return Math.Clamp(due + 10, 20, cap);
    }

    private void MarkWritten(SkinIntent intent)
    {
        _lastAppliedKey = intent.Key;
        _lastAppliedSelection = intent.SelectionKey;
        _lastAppliedAt = DateTime.UtcNow;
        lock (_intentSync) _writtenIntentKey = intent.Key;
    }

    private void ClearWritten()
    {
        lock (_intentSync) _writtenIntentKey = "";
    }

    private void SetStatus(string message)
    {
        if (message == _status) return;
        _status = message;
        RuntimeDiagnostics.Report("皮肤意图", "自动换肤", message);
    }

    private bool TryReadPluginIntent(out int championId, out int skinId, out int chromaId, out long at)
    {
        championId = 0;
        skinId = 0;
        chromaId = 0;
        at = 0;
        try
        {
            string? directory = PluginBridgeLocator.Resolve(_pluginsDirectory);
            if (!string.IsNullOrWhiteSpace(directory)
                && !string.Equals(directory, _bridgeDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _bridgeDirectory = directory;
                RuntimeDiagnostics.Report("皮肤意图", "插件目录", directory);
            }
            if (!string.IsNullOrWhiteSpace(directory))
            {
                // 插件点击后立刻写的快速意图文件；比 10s 心跳的 runtime.json 更及时。
                string intentFile = Path.Combine(directory, "lol-game-assistant-visuals", "skin-intent.json");
                if (File.Exists(intentFile))
                {
                    var stamp = (intentFile, new FileInfo(intentFile).Length, File.GetLastWriteTimeUtc(intentFile));
                    if (_intentStamp != stamp)
                    {
                        _intentStamp = stamp;
                        if (TryParseIntent(File.ReadAllText(intentFile), out championId, out skinId, out chromaId, out at))
                            return true;
                    }
                }

                // The Pengu bridge only exposes the plugin's own status file, so the
                // intent travels inside runtime.json as a "skinIntent" field.
                string runtime = Path.Combine(directory, "lol-game-assistant-visuals", "runtime.json");
                if (File.Exists(runtime))
                {
                    // runtime.json 存在时只认它：解析不出意图就是没点皮肤，不再回落扫 leveldb。
                    var info = new FileInfo(runtime);
                    var stamp = (runtime, info.Length, info.LastWriteTimeUtc);
                    if (_pluginStamp == stamp) return false;
                    string json = File.ReadAllText(runtime);
                    _pluginStamp = stamp;
                    return TryParseIntent(json, out championId, out skinId, out chromaId, out at);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        // 只有插件状态文件缺失（未安装 / 无原生桥）时才回落，并且 5 秒最多扫一次。
        if (DateTime.UtcNow < _nextLevelDbScan) return false;
        _nextLevelDbScan = DateTime.UtcNow.AddSeconds(5);
        return TryScanLevelDb(out championId, out skinId, out chromaId, out at);
    }

    private bool TryScanLevelDb(out int championId, out int skinId, out int chromaId, out long at)
    {
        championId = 0;
        skinId = 0;
        chromaId = 0;
        at = 0;
        if (!Directory.Exists(_levelDbDirectory)) return false;
        try
        {
            foreach (FileInfo file in new DirectoryInfo(_levelDbDirectory).GetFiles()
                         .OrderByDescending(item => item.LastWriteTimeUtc).Take(8))
            {
                try
                {
                    using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    byte[] bytes = buffer.ToArray();
                    int index = IndexOf(bytes, KeyPattern);
                    if (index < 0) continue;
                    int start = index + KeyPattern.Length;
                    if (TryDecodeJson(bytes, start, out string json) &&
                        TryParseIntent(json, out championId, out skinId, out chromaId, out at)) return true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>Reads a UTF-16 JSON object that starts at or after <paramref name="start"/>.</summary>
    private static bool TryDecodeJson(byte[] bytes, int start, out string json)
    {
        json = "";
        int limit = Math.Min(bytes.Length - 1, start + 600);
        for (int index = start; index < limit; index++)
        {
            if (bytes[index] != (byte)'{' || bytes[index + 1] != 0) continue;
            for (int end = index; end < limit; end++)
            {
                if (bytes[end] != (byte)'}' || bytes[end + 1] != 0) continue;
                json = Encoding.Unicode.GetString(bytes, index, end + 2 - index);
                return true;
            }
        }
        return false;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int index = 0; index <= haystack.Length - needle.Length; index++)
        {
            bool match = true;
            for (int offset = 0; offset < needle.Length; offset++)
            {
                if (haystack[index + offset] == needle[offset]) continue;
                match = false;
                break;
            }
            if (match) return index;
        }
        return -1;
    }

    private static bool TryParseIntent(string json, out int championId, out int skinId, out int chromaId, out long at)
    {
        championId = 0;
        skinId = 0;
        chromaId = 0;
        at = 0;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("skinIntent", out JsonElement nested) &&
                nested.ValueKind == JsonValueKind.Object)
            {
                root = nested;
            }
            skinId = ReadInt(root, "skinId") ?? ReadInt(root, "s") ?? 0;
            chromaId = ReadInt(root, "chromaId") ?? ReadInt(root, "ch") ?? 0;
            championId = ReadInt(root, "championId") ?? ReadInt(root, "c") ?? (skinId > 0 ? skinId / 1000 : 0);
            at = ReadLong(root, "at") ?? ReadLong(root, "t") ?? 0;
            return skinId > 0;
        }
        catch (JsonException) { return false; }
    }

    private static int? ReadInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int parsed) ? parsed : null;

    private static long? ReadLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.TryGetInt64(out long parsed) ? parsed : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        ChampionSelectSessionCache.Shared.Changed -= OnChampionSelectChanged;
        _lifetime.Cancel();
        _ = (_worker ?? Task.CompletedTask).ContinueWith(_ =>
        {
            _wake.Dispose();
            _gate.Dispose();
            _lifetime.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
