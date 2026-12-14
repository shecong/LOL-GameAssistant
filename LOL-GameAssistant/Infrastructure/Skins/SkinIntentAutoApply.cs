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

    /// <summary>Rose 的 skin_write_ms（injection_threshold，默认 1.0s，允许 1~2s）：倒计时剩余多少毫秒时真正写盘。</summary>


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
    private readonly SkinHistoryStore _history;
    private SkinIntent? _modeIntent;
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

    internal void SetPhase(GameFlowPhase phase)
    {
        if (_phase == phase || Volatile.Read(ref _disposed) != 0) return;
        _phase = phase;
        // 新的一次选人从零开始；离开选人时也把“已写盘”标记清掉，避免下一局被误冻结。
        if (phase == GameFlowPhase.ChampSelect) ClearWritten();
        else _loadoutTicker.Reset();
        if (phase is GameFlowPhase.Lobby or GameFlowPhase.None or GameFlowPhase.EndOfGame
            or GameFlowPhase.WaitingForStats or GameFlowPhase.TerminatedInError)
        {
            Interlocked.Exchange(ref _resetIntent, 1);
            ClearWritten();
        }
        // 只有“这一局确实没进游戏”或“对局已经结束”才还原。
        // None / TerminatedInError 是客户端的瞬时抖动（重连、加载中掉线都会报），
        // Rose 对 None 要连续 3 次才认，对局中还有 180 秒宽限；这里直接交给 WatchTick 等进程退出。
        if (phase is GameFlowPhase.Lobby or GameFlowPhase.WaitingForStats or GameFlowPhase.EndOfGame)
        {
            RestoreAfterChampSelect();
        }
        Signal();
    }

    /// <summary>离开选人/对局结束后还原；游戏进程还在跑就交给 WatchTick，绝不改正在被读的 WAD。</summary>
    private void RestoreAfterChampSelect()
    {
        if (CslolSkinService.IsGameRunning()) return;
        // Rose 在离开选人/对局结束后还原早期补丁；dodge 时游戏没启动也要还原。
        if (_patchCommitted || _patch.IsApplied)
        {
            _ = Task.Run(() =>
            {
                try { _patch.Restore("离开选人/对局结束还原"); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    RuntimeDiagnostics.WriteException(error);
                }
            });
        }
        // 外服补丁走独立引擎（SkinPatchForeign），必须单独还原，否则 dodge 后只能等 5 分钟超时。
        if (_foreignCommitted && _foreign is not null)
        {
            _foreignCommitted = false;
            _ = Task.Run(() =>
            {
                try { _foreign.Restore("离开选人/对局结束还原"); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                    or InvalidOperationException)
                {
                    RuntimeDiagnostics.WriteException(error);
                }
            });
        }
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





    private bool _patchCommitted;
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
        _history = new SkinHistoryStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "SkinHistory.json"));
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
                if (Interlocked.Exchange(ref _resetIntent, 0) != 0)
                {
                    ClearPending();
                    _seenKey = LatestIntent?.Key ?? "";
                }
                if (_phase is GameFlowPhase.ChampSelect or GameFlowPhase.GameStart or GameFlowPhase.InProgress)
                    await TickAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        // 默认按阶段节奏唤醒；写盘阈值临近时由写盘分支改成更精确的间隔。
        _nextWakeMs = DelayFor(_phase, _pendingKey.Length != 0);
        // 离开选人/加载阶段后，允许下一次选人重新写入。
        if (_phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart))
        {
            _patchCommitted = false;
            _foreignCommitted = false;
        }
        if (_phase is GameFlowPhase.ChampSelect or GameFlowPhase.GameStart)
        {
            RefreshPluginIntent();
            RefreshSessionIntent();
            await RefreshLogIntentAsync(token).ConfigureAwait(false);
            await RefreshModeIntentAsync(token).ConfigureAwait(false);
        }
        if (_phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart or GameFlowPhase.InProgress)) return;

        SkinIntent? intent = LatestIntent;
        if (intent is null) return;

        if (!string.Equals(intent.Key, _seenKey, StringComparison.Ordinal))
        {
            _seenKey = intent.Key;
            // 双通道可能报同一次点击：已在等待应用的意图保持不动，
            // 刚应用成功的同一选择在窗口内也不再重复触发。
            bool duplicate = (_pendingKey.Length > 0 &&
                    string.Equals(intent.SelectionKey, _pendingSelection, StringComparison.Ordinal))
                || (string.Equals(intent.SelectionKey, _lastAppliedSelection, StringComparison.Ordinal) &&
                    DateTime.UtcNow - _lastAppliedAt < DuplicateWindow);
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
            case SkinEngineMode.Foreign when _foreign is not null:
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
            if (string.Equals(key, _latestIntent?.Key, StringComparison.Ordinal)) return;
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
            ChampSelectSkinState? state = cache.TryGetCurrent(out var session)
                ? ChampSelectSkinReader.FromSession(session)
                : null;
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

    /// <summary>插件 modes.json（Alt+R 随机 / Alt+H 历史），存在时覆盖 UI 开关。</summary>
    private bool TryReadPluginModes(out bool random, out bool historic)
    {
        random = false;
        historic = false;
        try
        {
            // 插件状态目录不能只看 session：区域 Loader 没有会话时也要能读到 runtime.json。
            string? directory = PluginBridgeLocator.Resolve(_pluginsDirectory);
            if (string.IsNullOrWhiteSpace(directory)) return false;
            string path = Path.Combine(directory, "lol-game-assistant-visuals", "modes.json");
            if (!File.Exists(path)) return false;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            random = json.RootElement.TryGetProperty("random", out var r)
                && r.ValueKind == System.Text.Json.JsonValueKind.True;
            historic = json.RootElement.TryGetProperty("historic", out var h)
                && h.ValueKind == System.Text.Json.JsonValueKind.True;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException)
        {
            return false;
        }
    }
    /// <summary>Rose Random/Historic：英雄锁定后，历史优先，其次随机，覆盖当前选择。</summary>
    private async Task RefreshModeIntentAsync(CancellationToken token)
    {
        var settings = _settings.ReadRuntime();
        bool randomEnabled = settings.RandomSkinEnabled;
        bool historicEnabled = settings.HistoricSkinEnabled;
        if (TryReadPluginModes(out bool pluginRandom, out bool pluginHistoric))
        {
            randomEnabled = pluginRandom;
            historicEnabled = pluginHistoric;
        }
        if ((!randomEnabled && !historicEnabled)
            || _phase is not (GameFlowPhase.ChampSelect or GameFlowPhase.GameStart))
        {
            _modeIntent = null;
            return;
        }
        var tick = await _loadoutTicker.PollAsync(_phase, 0, token).ConfigureAwait(false);
        if (!tick.Ready || tick.ChampionId <= 0) return;
        lock (_intentSync)
        {
            if (_modeIntent is not null && _modeIntent.ChampionId == tick.ChampionId)
            {
                _latestIntent = _modeIntent;
                return;
            }
        }
        SkinIntent? pick = null;
        if (historicEnabled && _history.TryGet(tick.ChampionId) is { SkinId: > 0 } history)
            pick = new SkinIntent(tick.ChampionId, history.SkinId, history.ChromaId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "historic");
        if (pick is null && randomEnabled)
            pick = await RandomPickAsync(tick.ChampionId, token).ConfigureAwait(false);
        if (pick is null) return;
        lock (_intentSync)
        {
            _modeIntent = pick;
            _latestIntent = pick;
        }
    }

    private async Task<SkinIntent?> RandomPickAsync(int championId, CancellationToken token)
    {
        var data = await LOL_GameAssistant.Bootstrap.AppCompositionRoot.SkinSelections.Cache
            .GetAsync(championId, token).ConfigureAwait(false);
        if (data is null) return null;
        var candidates = new List<(int SkinId, int ChromaId)>();
        foreach (var skin in data.Skins)
            if (!skin.IsBase) candidates.Add((skin.SkinId, 0));
        foreach (var chroma in data.Chromas)
            candidates.Add((chroma.ParentSkinId, chroma.ChromaId));
        if (candidates.Count == 0) return null;
        var pick = candidates[Random.Shared.Next(candidates.Count)];
        RuntimeDiagnostics.Report("落盘换肤", "随机选择",
            $"champion={championId} skin={pick.SkinId} chroma={pick.ChromaId}");
        return new SkinIntent(championId, pick.SkinId, pick.ChromaId,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "random");
    }
    private string ResolveUxLogPath()
    {
        try
        {
            // 国服和外服的客户端日志是两个目录：取最近写入的那个，否则外服在玩却一直读国服的旧日志。
            var settings = _settings.Load();
            FileInfo? newest = null;
            foreach (string configured in new[] { settings.CslolGamePath, settings.ForeignSkinGamePath })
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
            catch (Exception error) when (error is IOException or InvalidOperationException)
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
                _history.Set(intent.ChampionId, intent.SkinId, intent.ChromaId);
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
            var result = await _patch.ApplyAsync(intent.ChampionId, intent.SkinId, intent.ChromaId, token, allowWhileRunning: true).ConfigureAwait(false);
            if (result.Succeeded)
            {
                ClearPending();
                _patchCommitted = true;
                MarkWritten(intent);
                _history.Set(intent.ChampionId, intent.SkinId, intent.ChromaId);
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
            // 基础皮肤回写由 IForeignSkinService 统一负责（手动应用走同一条路）。
            var result = await _foreign.ApplyAsync(intent.ChampionId, intent.SkinId, intent.ChromaId, token, allowWhileRunning: true).ConfigureAwait(false);
            if (result.Succeeded)
            {
                ClearPending();
                _patchCommitted = true;
                _foreignCommitted = true;
                MarkWritten(intent);
                _history.Set(intent.ChampionId, intent.SkinId, intent.ChromaId);
            }
            SetStatus(result.Message);
        }
        finally { _gate.Release(); }
    }

    /// <summary>游戏外换肤：进游戏前用 CSLOL 预挂载目标皮肤。</summary>
    private async Task ApplyFileAsync(SkinIntent intent, CancellationToken token)
    {
        // 同一个意图在冷却窗口内只执行一次。
        string intentKey = intent.Key;
        if (intentKey.Length > 0 && intentKey == _lastAppliedKey &&
            DateTime.UtcNow - _lastAppliedAt < TimeSpan.FromSeconds(5))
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
            return;
        }
        var settings = _settings.Load();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int? confirmed = await FileSkinSlotSelection.ReadStableSlotAsync(intent.ChampionId,
                ct => _lcu.GetStringAsync(FileSkinSlotSelection.SessionEndpoint, ct), token).ConfigureAwait(false);
            if (LatestIntent is { } newest && !string.Equals(newest.Key, intentKey, StringComparison.Ordinal))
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
            var route = FileSkinSlotSelection.Choose(confirmed, requestedSlot, entry);
            if (entry is null || route is FileSkinSlotRoute.Native or FileSkinSlotRoute.Unknown or FileSkinSlotRoute.Unsupported)
            {
                ClearPending();
                await _files.ReleaseIntentOverlayAsync(token).ConfigureAwait(false);
                SetStatus(route switch
                {
                    FileSkinSlotRoute.Native => $"英雄 {intent.ChampionId} 的 skin{confirmed} 已由客户端选中，无需文件覆盖",
                    FileSkinSlotRoute.Unknown => $"未确认英雄 {intent.ChampionId} 的实际皮肤槽位，未自动覆盖；可在换肤页手动应用",
                    _ => $"未找到可用目标皮肤资源（英雄 {intent.ChampionId} · skin{requestedSlot}）"
                });
                return;
            }
            int sourceSlot = confirmed.GetValueOrDefault();
            // 客户端回退到 skin0 时走“英雄基座 + 本地包”：只追加几 KB，切换 200–400 ms。
            // 其它槽位（例如身上还挂着已拥有皮肤）继续用整份覆盖层，避免基座无法覆盖非 0 槽位。
            CslolApplyResult? result = null;
            bool usedBase = false;
            if (route == FileSkinSlotRoute.Default)
            {
                SetStatus($"正在应用 {entry.DisplayName}（基座 + 本地包）");
                result = await _files.ApplyChampionBaseAsync(settings.CslolGamePath, entry, token).ConfigureAwait(false);
                usedBase = result is not null;
            }
            if (result is null)
            {
                SetStatus($"正在预挂载 {entry.DisplayName}（覆盖 skin{sourceSlot}）");
                result = await _files.ApplyFromIntentAsync(settings.CslolGamePath, entry, token, sourceSlot)
                    .ConfigureAwait(false);
            }
            if (result is { Ok: true })
            {
                ClearPending();
                _lastAppliedKey = intentKey;
                _lastAppliedSelection = intent.SelectionKey;
                _lastAppliedAt = DateTime.UtcNow;
                _history.Set(intent.ChampionId, intent.SkinId, intent.ChromaId);
                SetStatus(result.ResourceReview is { } review
                    ? $"已准备 {entry.DisplayName}（覆盖 skin{sourceSlot}）：{review.Summary}"
                    : $"已应用 {entry.DisplayName}（{(usedBase ? "基座" : "覆盖 skin" + sourceSlot)}）");
            }
            else
            {
                // 失败后丢弃本次意图，避免轮询反复启动工具。
                ClearPending();
                SetStatus(result?.Stage == "manual-slot-active"
                    ? result.Message
                    : $"预挂载失败：{result?.Stage} {result?.Message}");
            }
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
