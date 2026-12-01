using System.Text;
using System.Text.Json;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// Turns a champion-select skin click into a CSLOL pre-mount.
///
/// The intent comes from the Pengu plugin (<c>skin-intent.json</c>); when the plugin
/// bridge is unavailable the same record is read back from the client's localStorage
/// leveldb, where the patched client bundle writes it.
/// </summary>
public sealed class SkinIntentAutoApply : IDisposable
{
    private static readonly byte[] KeyPattern = Encoding.Unicode.GetBytes("_sc_intent");
    private readonly ICslolSkinService _files;
    private readonly ISkinCoreService _core;
    private readonly IApplicationSettingsStore _settings;
    private readonly Func<string> _pluginsDirectory;
    private readonly string _levelDbDirectory;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _seenKey = "";
    private string _pendingKey = "";
    private string _memoryAttemptKey = "";
    private DateTime _memoryAttemptAt = DateTime.MinValue;
    private string _status = "";
    private IReadOnlyList<CslolSkinEntry>? _catalog;
    private CancellationTokenSource? _prewarm;
    private string _prewarmChampion = "";
    private DateTime _nextChampionProbe = DateTime.MinValue;

    public SkinIntentAutoApply(ICslolSkinService files, ISkinCoreService core,
        IApplicationSettingsStore settings, Func<string> pluginsDirectory)
    {
        _files = files;
        _core = core;
        _settings = settings;
        _pluginsDirectory = pluginsDirectory;
        _levelDbDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Riot Games", "League of Legends", "Cache", "Local Storage", "leveldb");
    }

    public string CurrentStatus => Volatile.Read(ref _status);

    public void Start()
    {
        // Anything already stored is stale by definition: only a new click should apply.
        try { if (TryReadIntent(out int championId, out int skinId, out long at)) _seenKey = $"{championId}:{skinId}:{at}"; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try { await TickAsync(_lifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
            try { await Task.Delay(200, _lifetime.Token).ConfigureAwait(false); }
            catch { return; }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        if (!TryReadIntent(out int championId, out int skinId, out long at))
        {
            await MaybePrewarmAsync(token).ConfigureAwait(false);
            return;
        }
        string key = $"{championId}:{skinId}:{at}";
        if (key != _seenKey)
        {
            _seenKey = key;
            _pendingKey = key;
        }
        if (_pendingKey.Length == 0)
        {
            await MaybePrewarmAsync(token).ConfigureAwait(false);
            return;
        }
        var settings = _settings.Load();
        switch (settings.SkinEngineMode)
        {
            case SkinEngineMode.Memory when _core.Enabled:
                await ApplyMemoryAsync(championId, skinId, token).ConfigureAwait(false);
                return;
            case SkinEngineMode.Memory:
                SetStatus($"内存换肤未启用（skin={skinId}），开启后自动应用");
                return;
            case SkinEngineMode.File:
                await ApplyFileAsync(championId, skinId, token).ConfigureAwait(false);
                return;
            default:
                SetStatus($"当前换肤模式（{settings.SkinEngineMode}）不支持自动换肤，已忽略本次点击");
                _pendingKey = "";
                return;
        }
    }

    /// <summary>
    /// 选人阶段后台预热：把当前英雄的覆盖层提前生成好，点击时只剩启动注入。
    /// 对局中、非文件模式或正在预热时直接跳过。
    /// </summary>
    private async Task MaybePrewarmAsync(CancellationToken token)
    {
        var settings = _settings.Load();
        if (settings.SkinEngineMode != SkinEngineMode.File) return;
        if (!_files.IsAvailable || CslolSkinService.IsGameRunning()) return;
        if (_prewarm is { IsCancellationRequested: false }) return;
        if (DateTime.UtcNow < _nextChampionProbe) return;
        _nextChampionProbe = DateTime.UtcNow.AddSeconds(1);
        int championId = await CurrentChampionIdAsync(token).ConfigureAwait(false);
        if (championId <= 0) return;
        if (_prewarmChampion == championId.ToString() && _prewarm is { IsCancellationRequested: false }) return;
        _prewarmChampion = championId.ToString();
        var prewarm = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _prewarm = prewarm;
        RuntimeDiagnostics.Report("皮肤意图", "预热", $"选人阶段预热英雄 {championId} 的覆盖层");
        _ = Task.Run(async () =>
        {
            try
            {
                IReadOnlyList<CslolSkinEntry> catalog = _catalog ??= await _files.LoadCatalogAsync(prewarm.Token).ConfigureAwait(false);
                CslolSkinEntry[] skins = catalog
                    .Where(entry => entry.ChampionId == championId ||
                        (entry.ChampionId == 0 && entry.SkinId / 1000 == championId))
                    .OrderBy(entry => entry.SkinNum)
                    .Take(12)
                    .ToArray();
                if (skins.Length == 0) return;
                bool built = await _files.PrewarmAsync(settings.CslolGamePath, skins, prewarm.Token).ConfigureAwait(false);
                RuntimeDiagnostics.Report("皮肤意图", "预热",
                    built ? $"英雄 {championId} 覆盖层预热完成（{skins.Length} 个候选皮肤）" : $"英雄 {championId} 覆盖层已是最新");
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
        }, prewarm.Token);
    }

    private void CancelPrewarm()
    {
        try { _prewarm?.Cancel(); } catch { /* ignore */ }
        _prewarm = null;
        _prewarmChampion = "";
    }

    /// <summary>内存换肤：游戏内直接写皮肤编号，等游戏进程起来后再应用。</summary>
    private async Task ApplyMemoryAsync(int championId, int skinId, CancellationToken token)
    {
        if (!CslolSkinService.IsGameRunning()) return;
        string key = _pendingKey;
        if (_memoryAttemptKey != key) { _memoryAttemptKey = key; _memoryAttemptAt = DateTime.MinValue; }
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
            int skinNum = championId > 0 ? skinId - championId * 1000 : skinId % 1000;
            if (skinNum < 0) skinNum = 0;
            SkinEntry? entry = catalog.Entries.FirstOrDefault(item => item.SkinNum == skinNum)
                ?? (skinNum >= 100 ? catalog.Entries.FirstOrDefault(item => item.SkinNum == skinNum % 100) : null);
            if (entry is null)
            {
                SetStatus($"内存换肤目录里没有 skinNum={skinNum}（skin={skinId}）");
                return;
            }
            SkinCoreReply applied = await _core.ApplyAsync(catalog.Session, entry.EntryId, token).ConfigureAwait(false);
            if (applied.Ok)
            {
                _pendingKey = "";
                SetStatus($"已应用 {entry.Name}");
            }
            else SetStatus($"内存换肤应用失败：{applied.Error}");
        }
        finally { _gate.Release(); }
    }

    /// <summary>游戏外换肤：进游戏前用 CSLOL 预挂载目标皮肤。</summary>
    private async Task ApplyFileAsync(int championId, int skinId, CancellationToken token)
    {
        CancelPrewarm();   // 点击优先，让预热先释放覆盖层锁
        if (CslolSkinService.IsGameRunning())
        {
            SetStatus("游戏已启动，跳过本次预挂载");
            _pendingKey = "";
            return;
        }
        // The client also re-applies the persisted skin when champion select opens,
        // which produces a stray PATCH for the previous champion. Only accept intents
        // that match the champion the player is actually picking.
        int currentChampion = await CurrentChampionIdAsync(token).ConfigureAwait(false);
        if (currentChampion > 0 && championId > 0 && currentChampion != championId)
        {
            SetStatus($"意图英雄 {championId} 与当前选人英雄 {currentChampion} 不一致，跳过");
            _pendingKey = "";
            return;
        }
        var settings = _settings.Load();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            IReadOnlyList<CslolSkinEntry> catalog = _catalog ??= await _files.LoadCatalogAsync(token).ConfigureAwait(false);
            CslolSkinEntry? entry = catalog.FirstOrDefault(item => item.SkinId == skinId && (item.ChampionId == 0 || item.ChampionId == championId))
                ?? catalog.FirstOrDefault(item => item.SkinId == skinId)
                ?? catalog.FirstOrDefault(item => string.Equals(item.ChromaId, skinId.ToString(), StringComparison.Ordinal));
            if (entry is null)
            {
                SetStatus($"未找到皮肤资源包（champion={championId} skin={skinId}）");
                _pendingKey = "";
                return;
            }
            if (_files.IsRunning)
            {
                CslolApplyResult stopped = await _files.StopAsync().ConfigureAwait(false);
                if (!stopped.Ok) { SetStatus("停止旧覆盖层失败：" + stopped.Message); return; }
            }
            SetStatus($"正在预挂载 {entry.DisplayName}");
            CslolApplyResult result = await _files
                .ApplyAsync(settings.CslolGamePath, new[] { entry }, ignoreConflict: true, token)
                .ConfigureAwait(false);
            if (result.Ok)
            {
                _pendingKey = "";
                var cache = _files.GetOverlayCacheInfo();
                SetStatus($"已预挂载 {entry.DisplayName}（缓存 {cache.Count} 项 {cache.Bytes / 1048576d:F0} MB）");
            }
            else SetStatus($"预挂载失败：{result.Stage} {result.Message}");
        }
        finally { _gate.Release(); }
    }

    private static async Task<int> CurrentChampionIdAsync(CancellationToken token)
    {
        try
        {
            var session = await LoLApi.Select_Api.GetSessionAsync(token).ConfigureAwait(false);
            if (session is null) return 0;
            var mine = session.MyTeam?.FirstOrDefault(member => member.CellId == session.LocalPlayerCellId);
            return mine?.ChampionId ?? 0;
        }
        catch (Exception) { return 0; }
    }

    private void SetStatus(string message)
    {
        if (message == _status) return;
        _status = message;
        RuntimeDiagnostics.Report("皮肤意图", "自动换肤", message);
    }

    private bool TryReadIntent(out int championId, out int skinId, out long at)
    {
        championId = 0;
        skinId = 0;
        at = 0;
        try
        {
            string directory = _pluginsDirectory();
            if (!string.IsNullOrWhiteSpace(directory))
            {
                // The Pengu bridge only exposes the plugin's own status file, so the
                // intent travels inside runtime.json as a "skinIntent" field.
                string runtime = Path.Combine(directory, "lol-game-assistant-visuals", "runtime.json");
                if (File.Exists(runtime) &&
                    TryParseIntent(File.ReadAllText(runtime), out championId, out skinId, out at)) return true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return TryScanLevelDb(out championId, out skinId, out at);
    }

    private bool TryScanLevelDb(out int championId, out int skinId, out long at)
    {
        championId = 0;
        skinId = 0;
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
                        TryParseIntent(json, out championId, out skinId, out at)) return true;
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

    private static bool TryParseIntent(string json, out int championId, out int skinId, out long at)
    {
        championId = 0;
        skinId = 0;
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
        CancelPrewarm();
        _lifetime.Cancel();
        _gate.Dispose();
        _lifetime.Dispose();
    }
}
