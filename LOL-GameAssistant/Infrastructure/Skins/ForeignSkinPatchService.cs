using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using Newtonsoft.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 外服换肤：落盘 WAD 补丁，目录指向 Riot 直营客户端。
/// 与国服共用 <see cref="SkinPatchEngine"/>，不再注入游戏进程，也不需要内核中继。
/// </summary>
public sealed class ForeignSkinPatchService : IForeignSkinService, IForeignSkinState, IDisposable
{
    private readonly IApplicationSettingsStore _settings;
    private readonly ILcuRequestSender _lcu;
    private readonly Func<bool> _gameRunning;
    private readonly SkinPatchEngine _patch;
    private readonly SkinSelectionResolver _selections;
    private readonly object _sync = new();
    private ForeignSkinTarget _target = ForeignSkinTarget.Empty;
    private string _status = "尚未检测到外服客户端，请选择 League of Legends 安装目录。";
    private string? _lastError;
    private volatile bool _disposed;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private CancellationTokenSource? _request;
    private long _revision;
    private long _appliedRevision = -1;
    private long _ignoreIntentsThrough;
    private Draft? _draft;
    private Draft? _appliedDraft;
    private ForeignSkinCatalog? _catalog;

    private readonly record struct Draft(long GameId, int ChampionId, long SummonerId, string? Puuid)
    {
        internal static Draft? From(ChampSelectSession? session)
        {
            if (session is null || session.LocalPlayerCellId < 0) return null;
            var member = session.MyTeam?.FirstOrDefault(item => item.CellId == session.LocalPlayerCellId);
            return member is { ChampionId: > 0 }
                ? new Draft(session.GameId, member.ChampionId, member.SummonerId, member.Puuid)
                : null;
        }
    }

    bool IForeignSkinState.NeedsRestore => _patch.IsApplied;
    bool IForeignSkinState.RecoveryPending => _patch.RecoveryPending;
    bool IForeignSkinState.CanConfirmRepair => _patch.CanConfirmRepair;

    async Task<ClientFeatureResult> IForeignSkinState.ConfirmRepairAsync(CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_patch.CanConfirmRepair || _gameRunning()) return Fail("无法归档，请先退出对局并核对恢复状态。");
            Disable();
            InvalidateSession(null);
            var result = _patch.ConfirmRepair();
            SetStatus(result.Message, !result.Succeeded);
            return result;
        }
        finally { _operations.Release(); Notify(); }
    }

    bool IForeignSkinState.IsCurrent(ForeignSkinCatalog catalog)
    {
        lock (_sync) return ReferenceEquals(_catalog, catalog);
    }

    public ForeignSkinPatchService(IApplicationSettingsStore settings, ILcuRequestSender lcu,
        Func<bool>? gameRunning = null)
    {
        _settings = settings;
        _lcu = lcu;
        _gameRunning = gameRunning ?? CslolSkinService.IsGameRunning;
        _selections = new SkinSelectionResolver(new LcuSkinCache(lcu));
        _patch = new SkinPatchEngine(
            new SkinPatchStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LOL-GameAssistant", "SkinPatchForeign")),
            () => { lock (_sync) return _target.IsValid ? _target.GameDirectory : null; },
            _gameRunning,
            (championId, token) => SkinPatchEngine.ReadChampionAliasAsync(_lcu, championId, token),
            _selections.ResolveSlotAsync);
        _target = ResolveTarget(_settings.Load().ForeignSkinGamePath);
        bool hadJournal = _patch.Store.HasJournal;
        var recovery = _patch.RestoreOnStartup();
        if (!recovery.Succeeded || hadJournal)
            SetStatus(recovery.Message, !recovery.Succeeded);
        else if (_target.IsValid)
            SetStatus($"已识别外服客户端（{_target.Version}）。");
        _patch.Changed += OnPatchChanged;
        ChampionSelectSessionCache.Shared.Changed += OnSessionChanged;
    }

    public event Action? Changed;

    public bool Enabled
    {
        get
        {
            AssistantSettings current = _settings.Load();
            return current.SkinEngineMode == SkinEngineMode.Foreign && current.ForeignSkinEnabled;
        }
    }

    public ForeignSkinTarget Target { get { lock (_sync) return _target; } }

    /// <summary>皮肤/炫彩目录解析，供外服皮肤页和注入校验使用。</summary>
    public SkinSelectionResolver Selections => _selections;

    public bool Available => Target is { IsValid: true, LooksLikeGlobalClient: true } target
        && File.Exists(target.ExecutablePath) && !ForeignSkinLocator.LooksLikeChinaClient(target.GameDirectory);

    public ForeignSkinAvailability Availability => Available
        ? ForeignSkinAvailability.Available
        : string.IsNullOrEmpty(_settings.Load().ForeignSkinGamePath)
            ? ForeignSkinAvailability.GamePathMissing
            : ForeignSkinAvailability.ExecutableMissing;

    public string GamePath => Target.GameDirectory;

    public string Status { get { lock (_sync) return _status; } }

    public string? LastError { get { lock (_sync) return _lastError; } }

    public bool SetGamePath(string path)
    {
        bool Reject(string message)
        {
            SetStatus(message, true);
            return false;
        }
        if (!_operations.Wait(0)) return Reject("外服换肤正在处理上一次操作，请稍后重试。");
        try
        {
            if (_gameRunning() || _patch.IsApplied)
                return Reject("请先退出对局并还原外服文件，再更换目录。");
            var target = ResolveTarget(path);
            if (!target.IsValid)
                return Reject(ForeignSkinLocator.LooksLikeChinaClient(path)
                    ? "检测到国服目录，请选择 Riot 外服安装目录。"
                    : "未找到有效的外服客户端，已保留原目录。");
            _settings.Update(config => config.ForeignSkinGamePath = target.GameDirectory);
            lock (_sync) _target = target;
            InvalidateSession(null);
            IgnoreOlderIntents();
            SetStatus($"已识别外服客户端（{target.Version}）。");
            return true;
        }
        finally { _operations.Release(); Notify(); }
    }

    private void Disable()
    {
        _settings.Update(config =>
        {
            config.ForeignSkinEnabled = false;
            if (config.SkinEngineMode == SkinEngineMode.Foreign) config.SkinEngineMode = SkinEngineMode.None;
        });
    }

    public async Task SetEnabledAsync(bool enabled, CancellationToken token = default)
    {
        if (!enabled) InvalidateSession(null);
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!enabled)
            {
                Disable();
                var result = await Task.Run(() => _patch.Restore("关闭外服换肤")).ConfigureAwait(false);
                SetStatus(result.Message, !result.Succeeded);
                if (!result.Succeeded) throw new InvalidOperationException(result.Message);
                return;
            }
            if (_gameRunning()) throw new InvalidOperationException("请先退出对局，再启用外服换肤。");
            if (!Available) throw new InvalidOperationException("请先选择正确的外服安装目录。");
            if (_patch.IsApplied)
            {
                var recovery = _patch.Restore("启用前还原");
                if (!recovery.Succeeded) throw new InvalidOperationException(recovery.Message);
            }
            ForeignSkinUnlock.Result unlock = await Task.Run(() => ForeignSkinUnlock.Ensure(Target.GameDirectory), token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!unlock.Ready) throw new InvalidOperationException(unlock.Message);
            if (_disposed || _gameRunning()) throw new InvalidOperationException("无法启用外服换肤，操作已取消。");
            InvalidateSession(null);
            IgnoreOlderIntents();
            _settings.Update(config =>
            {
                if (config.SkinEngineMode != SkinEngineMode.Foreign)
                    throw new InvalidOperationException("换肤模式已改变，请重新启用外服换肤。");
                config.ForeignSkinEnabled = true;
            });
            SetStatus($"外服目录：{Target.GameDirectory}\r\n对局结束后自动还原。\r\n{unlock.Message}");
            if (unlock.RestartNeeded)
                _ = ClientRestartPolicy.RestartWhenSafeAsync(_lcu, _gameRunning);
        }
        catch (InvalidOperationException error)
        {
            SetStatus(error.Message, true);
            throw;
        }
        finally { _operations.Release(); Notify(); }
    }

    public async Task<ForeignSkinCatalog?> ReadCatalogAsync(CancellationToken token = default)
    {
        long revision = Volatile.Read(ref _revision);
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!Enabled || !Available) throw new InvalidOperationException("请先启用外服换肤并确认目录。");
            var draft = Draft.From(await ReadSessionAsync(token).ConfigureAwait(false));
            if (draft is null) throw new InvalidOperationException("请在选人阶段选定英雄后再读取。");
            if (!AcceptDraft(draft.Value, revision))
                throw new InvalidOperationException("选人信息已变更，请重新读取。");
            int championId = draft.Value.ChampionId;
            var data = await _selections.Cache.GetAsync(championId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (data is null || data.Skins.Count == 0)
                throw new InvalidOperationException("读取当前英雄的皮肤目录失败。");
            if (_selections.Cache.Peek(championId) is null)
                throw new InvalidOperationException("暂时无法确认当前账号的皮肤库存，请重新读取。");

            var entries = new List<ForeignSkinCatalogEntry>();
            var seen = new HashSet<int>();
            var chromas = data.Chromas.ToLookup(item => item.ParentSkinId);
            foreach (var skin in data.Skins.OrderBy(item => item.SkinNumber))
            {
                if (!seen.Add(skin.SkinId)) continue;
                entries.Add(new ForeignSkinCatalogEntry(skin.SkinId, skin.SkinNumber, skin.Name,
                    skin.IsBase, false, 0, skin.Owned));
                foreach (var chroma in chromas[skin.SkinId].OrderBy(item => item.ChromaId))
                {
                    if (!seen.Add(chroma.ChromaId)) continue;
                    entries.Add(new ForeignSkinCatalogEntry(chroma.ChromaId, chroma.ChromaId % 1000,
                        skin.Name + "（" + chroma.Name + "）", false, true, skin.SkinId, chroma.Owned));
                }
            }
            lock (_sync)
            {
                if (_revision != revision) throw new InvalidOperationException("选人信息已变更，请重新读取。");
                _lastError = null;
                _status = $"已读取 {data.Name} 的 {entries.Count} 个皮肤与炫彩。";
                return _catalog = new ForeignSkinCatalog(championId, data.Alias, data.Name, entries);
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException)
        {
            lock (_sync) _catalog = null;
            SetStatus(error.Message, true);
            return null;
        }
        finally { _operations.Release(); }
    }

    public Task<ClientFeatureResult> ApplyAsync(int championId, int skinId, int chromaId,
        CancellationToken token = default, bool allowWhileRunning = false) =>
        ApplyCoreAsync(championId, skinId, chromaId, null, token);

    internal Task<ClientFeatureResult> ApplyIntentAsync(int championId, int skinId, int chromaId, long at,
        CancellationToken token) => ApplyCoreAsync(championId, skinId, chromaId, at, token);

    private async Task<ClientFeatureResult> ApplyCoreAsync(int championId, int skinId, int chromaId, long? at,
        CancellationToken cancellation)
    {
        long revision = Volatile.Read(ref _revision);
        await _operations.WaitAsync(cancellation).ConfigureAwait(false);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = request.Token;
        try
        {
            lock (_sync)
            {
                if (revision != _revision || at <= _ignoreIntentsThrough)
                    return ClientFeatureResult.Failure("选择已过期，已忽略。");
                _request = request;
            }
            if (!Enabled || !Available) return Fail("外服换肤未启用或安装目录不可用。");
            if (_disposed || _gameRunning()) return Fail("对局已启动或服务已关闭，本次操作已取消。");
            if (_patch.RecoveryPending) return Fail(_patch.Current.Message);
            var session = await ReadSessionAsync(token).ConfigureAwait(false);
            var draft = Draft.From(session);
            if (draft is null || !AcceptDraft(draft.Value, revision) || draft.Value.ChampionId != championId)
                return Fail("当前选人或英雄已变化，请重新读取。");

            var data = await _selections.Cache.GetAsync(championId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (data is null)
                return Fail("无法确认当前英雄和账号库存，已取消操作。");
            var chroma = data.Chromas.FirstOrDefault(item => item.ChromaId == (chromaId > 0 ? chromaId : skinId));
            if (chromaId > 0 && (chroma is null || (skinId != chroma.ParentSkinId && skinId != chromaId)))
                return Fail("所选炫彩与当前皮肤不匹配。");
            var skin = data.Skins.FirstOrDefault(item => item.SkinId == (chroma?.ParentSkinId ?? skinId));
            if (skin is null) return Fail("所选皮肤不属于当前英雄，已取消操作。");
            if ((!skin.IsBase || chroma is not null) && _selections.Cache.Peek(championId) is null)
                return Fail("无法确认当前账号库存，已取消操作。");

            token.ThrowIfCancellationRequested();
            if (!Enabled || _gameRunning()) return Fail("换肤已关闭或对局已启动。");
            ClientFeatureResult result;
            if ((skin.IsBase || skin.Owned) && (chroma is null || chroma.Owned))
            {
                // 先确认先前的文件状态已还原，再使用客户端本身允许的选择。
                result = _patch.Restore("恢复客户端原生选择");
                if (result.Succeeded)
                {
                    token.ThrowIfCancellationRequested();
                    int selectedId = chroma?.ChromaId ?? skin.SkinId;
                    var player = session!.MyTeam.First(member => member.CellId == session.LocalPlayerCellId);
                    int currentId = player.SelectedChromaId > 0 ? player.SelectedChromaId : player.SelectedSkinId;
                    bool selected = currentId == selectedId || await _lcu.PatchAsync("/lol-champ-select/v1/session/my-selection",
                        JsonConvert.SerializeObject(new { selectedSkinId = selectedId }), token).ConfigureAwait(false);
                    result = selected ? ClientFeatureResult.Success("已还原官方文件，使用客户端选择。")
                        : ClientFeatureResult.Failure("文件已还原，客户端未接受本次选择，请在选人页确认。");
                }
            }
            else
            {
                BaseSkinForceResult baseSkin = await BaseSkinForcer.ForceAsync(_lcu, championId, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!baseSkin.BaseSelected) return Fail(baseSkin.Message);
                if (!Enabled || _gameRunning()) return Fail("换肤已关闭或对局已启动。");
                result = await _patch.ApplyAsync(championId, skinId, chromaId, token).ConfigureAwait(false);
                if (result.Succeeded)
                {
                    _appliedRevision = revision;
                    lock (_sync) _appliedDraft = draft;
                }
            }
            token.ThrowIfCancellationRequested();
            if (!at.HasValue && result.Succeeded) IgnoreOlderIntents();
            SetStatus(result.Message, !result.Succeeded);
            return result;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException)
        {
            return Fail(error.Message);
        }
        finally
        {
            lock (_sync) _request = null;
            _operations.Release();
            Notify();
        }
    }

    public ClientFeatureResult Restore(string reason)
    {
        CancelRequest();
        _operations.Wait();
        try
        {
            IgnoreOlderIntents();
            var result = _patch.Restore(reason);
            SetStatus(result.Message, !result.Succeeded);
            return result;
        }
        finally { _operations.Release(); Notify(); }
    }

    internal void EndSelection()
    {
        // 流程事件和选人快照独立到达，不能依赖先收到选人会话的删除事件。
        lock (_sync)
        {
            if (_draft is null && _request is null && _catalog is null) return;
            InvalidateSession(null);
        }
        Notify();
    }

    internal async Task RestoreAfterSelectionAsync(CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // 新会话中的手动选择可能先于排队的旧会话清理完成。
            if (!_disposed && _appliedRevision < Volatile.Read(ref _revision) && _patch.IsApplied)
            {
                var result = await Task.Run(() => _patch.Restore("离开选人/对局结束还原"), token).ConfigureAwait(false);
                SetStatus(result.Message, !result.Succeeded);
            }
        }
        finally { _operations.Release(); }
    }

    private async Task<ChampSelectSession?> ReadSessionAsync(CancellationToken token)
    {
        string? json = await _lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<ChampSelectSession>(json);
    }

    private bool AcceptDraft(Draft draft, long revision)
    {
        lock (_sync)
        {
            if (_disposed || revision != _revision) return false;
            if (_draft == draft || (_draft is null && (_appliedDraft is null || _appliedDraft == draft)))
            {
                _draft = draft;
                return true;
            }
            // 主动查询先于事件发现变化时，也需排队恢复上一个英雄。
            InvalidateSession(draft);
        }
        _ = RestoreOnExchangeAsync();
        Notify();
        return false;
    }

    private void OnSessionChanged()
    {
        if (_disposed) return;
        bool exchanged;
        lock (_sync)
        {
            ChampionSelectSessionCache.Shared.TryGetCurrent(out var session);
            var next = Draft.From(session);
            if (_draft == next && session is not null) return;
            // 断线时选人快照会被清空。重新连接可能直接进入下一局，不能只看上一份快照。
            exchanged = session is not null && (_draft.HasValue ||
                (next.HasValue && _appliedDraft.HasValue && next != _appliedDraft));
            InvalidateSession(next);
        }
        if (exchanged) _ = RestoreOnExchangeAsync();
        Notify();
    }

    private async Task RestoreOnExchangeAsync()
    {
        try { await RestoreAfterSelectionAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
    }

    private void InvalidateSession(Draft? next)
    {
        lock (_sync)
        {
            _revision++;
            _catalog = null;
            _draft = next;
            _selections.Cache.Invalidate();
            if (_request is not null) _ = _request.CancelAsync();
        }
    }

    private void IgnoreOlderIntents()
    {
        lock (_sync) _ignoreIntentsThrough = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private void CancelRequest()
    {
        lock (_sync)
        {
            if (_request is not null) _ = _request.CancelAsync();
        }
    }

    private void OnPatchChanged()
    {
        var status = _patch.Current;
        if (!status.Applied)
        {
            lock (_sync) _appliedDraft = null;
        }
        SetStatus(status.Message, _patch.RecoveryPending);
        Notify();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ChampionSelectSessionCache.Shared.Changed -= OnSessionChanged;
        _patch.Changed -= OnPatchChanged;
        InvalidateSession(null);
        _patch.Dispose();
    }

    private static ForeignSkinTarget ResolveTarget(string? path)
    {
        string? directory = string.IsNullOrWhiteSpace(path) ? ForeignSkinLocator.Detect() : ForeignSkinLocator.NormalizeGameDirectory(path);
        return directory is null ? ForeignSkinTarget.Empty : ForeignSkinLocator.Describe(directory);
    }

    private ClientFeatureResult Fail(string message)
    {
        SetStatus(message, true);
        return ClientFeatureResult.Failure(message);
    }

    private void SetStatus(string status, bool failed = false)
    {
        lock (_sync)
        {
            _status = status;
            _lastError = failed ? status : null;
        }
    }

    private void Notify()
    {
        if (_disposed || Changed is not { } changed) return;
        foreach (Action handler in changed.GetInvocationList())
        {
            try { handler(); }
            catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
        }
    }
}
