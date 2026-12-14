using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 外服换肤：落盘 WAD 补丁，目录指向 Riot 直营客户端。
/// 与国服共用 <see cref="SkinPatchEngine"/>，不再注入游戏进程，也不需要内核中继。
/// </summary>
public sealed class ForeignSkinPatchService : IForeignSkinService, IDisposable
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
    private bool _disposed;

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
        RefreshTarget(_settings.Load().ForeignSkinGamePath);
        // 上次异常退出留下的外服补丁在这里还原，避免外服游戏文件停在修改状态。
        _patch.RestoreOnStartup();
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

    public bool Available => Target.IsValid;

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
        bool ok = RefreshTarget(path);
        _settings.Update(config => config.ForeignSkinGamePath = ok ? Target.GameDirectory : path.Trim());
        SetStatus(ok
            ? $"已识别外服客户端（{Target.Version}）。"
            : string.IsNullOrWhiteSpace(path) ? "已清空安装目录，将自动检测。" : "目录内未找到 League of Legends.exe。");
        Notify();
        return ok;
    }

    public async Task SetEnabledAsync(bool enabled, CancellationToken token = default)
    {
        await Task.Yield();
        if (enabled)
        {
            if (!RefreshTarget(_settings.Load().ForeignSkinGamePath))
                throw new InvalidOperationException("未找到外服 League of Legends.exe，请先选择正确的安装目录。");
            if (_settings.Load().SkinEngineMode != SkinEngineMode.Foreign && _gameRunning())
                throw new InvalidOperationException("请先退出对局，再启用外服换肤。");
            _settings.Update(config => config.ForeignSkinEnabled = true);
            // 选人页解锁并进这个开关：外服必须有解锁才能点到未拥有皮肤，否则补丁永远没有意图可写。
            ForeignSkinUnlock.Result unlock = await Task.Run(() => ForeignSkinUnlock.Ensure(Target.GameDirectory), token)
                .ConfigureAwait(false);
            SetStatus($"外服目录：{Target.GameDirectory}\r\n选人时自动写入补丁，对局结束还原。\r\n{unlock.Message}");
            _lastError = unlock.Ready ? null : unlock.Message;
            if (unlock.Ready && unlock.RestartNeeded)
                _ = ClientRestartPolicy.RestartWhenSafeAsync(_lcu, _gameRunning);
        }
        else
        {
            _settings.Update(config => config.ForeignSkinEnabled = false);
            var result = _patch.Restore("关闭外服换肤");
            SetStatus(result.Message);
            if (!result.Succeeded) _lastError = result.Message;
        }
        Notify();
    }

    public async Task<ForeignSkinCatalog?> ReadCatalogAsync(CancellationToken token = default)
    {
        try
        {
            string? sessionJson = await _lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sessionJson))
            {
                _lastError = "当前不在选人阶段，进入选人后再读取。";
                return null;
            }
            var session = JObject.Parse(sessionJson);
            int cell = session.Value<int>("localPlayerCellId");
            int championId = (session["myTeam"] as JArray ?? []).OfType<JObject>()
                .FirstOrDefault(member => member.Value<int>("cellId") == cell)?.Value<int>("championId") ?? 0;
            if (championId <= 0)
            {
                _lastError = "尚未选择英雄，锁定英雄后再读取。";
                return null;
            }
            string? detail = await _lcu.GetStringAsync($"/lol-game-data/assets/v1/champions/{championId}.json", token)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(detail))
            {
                _lastError = "读取英雄目录失败。";
                return null;
            }
            var data = JObject.Parse(detail);
            string alias = data.Value<string>("alias") ?? "";
            string name = data.Value<string>("name") ?? alias;
            var skinData = await _selections.Cache.GetAsync(championId, token).ConfigureAwait(false);
            var entries = new List<ForeignSkinCatalogEntry>();
            var seen = new HashSet<int>();
            if (skinData is not null)
            {
                foreach (var skin in skinData.Skins.OrderBy(item => item.SkinNumber))
                {
                    if (skin.SkinId <= 0 || !seen.Add(skin.SkinId)) continue;
                    entries.Add(new ForeignSkinCatalogEntry(skin.SkinId, skin.SkinNumber, skin.Name,
                        skin.IsBase, false, 0, skin.Owned));
                    foreach (var chroma in skinData.Chromas
                        .Where(item => item.ParentSkinId == skin.SkinId)
                        .OrderBy(item => item.ChromaId))
                    {
                        if (!seen.Add(chroma.ChromaId)) continue;
                        entries.Add(new ForeignSkinCatalogEntry(chroma.ChromaId, chroma.ChromaId % 1000,
                            skin.Name + "（" + chroma.Name + "）", false, true, skin.SkinId, chroma.Owned));
                    }
                }
            }
            if (entries.Count == 0)
            {
                entries = (data["skins"] as JArray ?? []).OfType<JObject>()
                    .Select(skin => (Id: skin.Value<int>("id"), Name: skin.Value<string>("name") ?? ""))
                    .Where(item => item.Id > 0)
                    .Select(item => new ForeignSkinCatalogEntry(item.Id, item.Id % 1000, item.Name, item.Id % 1000 == 0))
                    .OrderBy(item => item.SkinNumber)
                    .ToList();
            }
            _lastError = null;
            return new ForeignSkinCatalog(championId, alias, name, entries);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException
            or OperationCanceledException)
        {
            _lastError = "读取失败：" + exception.Message;
            return null;
        }
    }

    public async Task<ClientFeatureResult> ApplyAsync(int championId, int skinId, int chromaId, CancellationToken token = default, bool allowWhileRunning = false)
    {
        if (!Available) return ClientFeatureResult.Failure("未找到外服 League of Legends.exe，请先选择安装目录。");
        if (!allowWhileRunning)
        {
            // Rose 在选人阶段（游戏进程可能已在启动）允许注入；手动应用同样放行。
            try
            {
                string? session = await _lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(session)) allowWhileRunning = true;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
            }
        }
        // 补丁写的是 skin0.bin：先把客户端选中的皮肤写回基础皮肤，否则已拥有皮肤会把补丁盖掉。
        BaseSkinForceResult baseSkin = await BaseSkinForcer.ForceAsync(_lcu, championId, token).ConfigureAwait(false);
        RuntimeDiagnostics.Report("外服换肤", "基础皮肤", baseSkin.Message);
        var result = await _patch.ApplyAsync(championId, skinId, chromaId, token, allowWhileRunning).ConfigureAwait(false);
        if (!baseSkin.BaseSelected && result.Succeeded) result = result with { Message = result.Message + "；" + baseSkin.Message };
        SetStatus(result.Message);
        if (!result.Succeeded) _lastError = result.Message;
        else _lastError = null;
        Notify();
        return result;
    }

    public ClientFeatureResult Restore(string reason)
    {
        var result = _patch.Restore(reason);
        SetStatus(result.Message);
        if (!result.Succeeded) _lastError = result.Message;
        Notify();
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _patch.Dispose();
    }

    private bool RefreshTarget(string? path)
    {
        string? directory = string.IsNullOrWhiteSpace(path) ? ForeignSkinLocator.Detect() : ForeignSkinLocator.NormalizeGameDirectory(path);
        var target = directory is null ? ForeignSkinTarget.Empty : ForeignSkinLocator.Describe(directory);
        lock (_sync) _target = target;
        return target.IsValid;
    }

    private void SetStatus(string status)
    {
        lock (_sync) _status = status;
    }

    private void Notify() => Changed?.Invoke();
}
