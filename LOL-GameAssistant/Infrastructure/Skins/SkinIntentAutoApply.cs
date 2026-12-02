using System.Text;
using System.Text.Json;
using LOL_GameAssistant.Application.LeagueClient;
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
    private readonly ILcuRequestSender _lcu;
    private readonly Func<string> _pluginsDirectory;
    private readonly string _levelDbDirectory;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _seenKey = "";
    private string _pendingKey = "";
    private string _lastAppliedKey = "";
    private DateTime _lastAppliedAt = DateTime.MinValue;
    private string _memoryAttemptKey = "";
    private DateTime _memoryAttemptAt = DateTime.MinValue;
    private string _status = "";
    private DateTime _nextLevelDbScan = DateTime.MinValue;

    public SkinIntentAutoApply(ICslolSkinService files, ISkinCoreService core,
        IApplicationSettingsStore settings, Func<string> pluginsDirectory, ILcuRequestSender lcu)
    {
        _files = files;
        _core = core;
        _settings = settings;
        _lcu = lcu;
        _pluginsDirectory = pluginsDirectory;
        _levelDbDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Riot Games", "League of Legends", "Cache", "Local Storage", "leveldb");
    }

    public string CurrentStatus => Volatile.Read(ref _status);

    public void Start()
    {
        // Anything already stored is stale by definition: only a new click should apply.
        try { if (TryReadIntent(out int championId, out int skinId, out int chromaId, out long at)) _seenKey = $"{championId}:{skinId}:{chromaId}:{at}"; }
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
            try { await Task.Delay(100, _lifetime.Token).ConfigureAwait(false); }
            catch { return; }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        if (!TryReadIntent(out int championId, out int skinId, out int chromaId, out long at))
            return;
        string key = $"{championId}:{skinId}:{chromaId}:{at}";
        if (key != _seenKey)
        {
            _seenKey = key;
            _pendingKey = key;
        }
        if (_pendingKey.Length == 0)
            return;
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
                await ApplyFileAsync(championId, skinId, chromaId, token).ConfigureAwait(false);
                return;
            default:
                SetStatus($"当前换肤模式（{settings.SkinEngineMode}）不支持自动换肤，已忽略本次点击");
                _pendingKey = "";
                return;
        }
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
    private async Task ApplyFileAsync(int championId, int skinId, int chromaId, CancellationToken token)
    {
        // 同一个意图在冷却窗口内只执行一次。
        string intentKey = _pendingKey;
        if (intentKey.Length > 0 && intentKey == _lastAppliedKey &&
            DateTime.UtcNow - _lastAppliedAt < TimeSpan.FromSeconds(5))
        {
            _pendingKey = "";
            return;
        }
        if (CslolSkinService.IsGameRunning())
        {
            SetStatus("游戏已启动，跳过本次预挂载");
            _pendingKey = "";
            return;
        }
        int? requestedSlot = FileSkinSlotSelection.RequestedSlot(championId, skinId, chromaId);
        if (requestedSlot is null)
        {
            SetStatus($"选肤意图与英雄不匹配（champion={championId} skin={skinId}），未覆盖");
            _pendingKey = "";
            return;
        }
        var settings = _settings.Load();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int? confirmed = await FileSkinSlotSelection.ReadStableSlotAsync(championId,
                ct => _lcu.GetStringAsync(FileSkinSlotSelection.SessionEndpoint, ct), token).ConfigureAwait(false);
            if (TryReadIntent(out var newestChampion, out var newestSkin, out var newestChroma, out var newestAt) &&
                $"{newestChampion}:{newestSkin}:{newestChroma}:{newestAt}" != intentKey)
            {
                _pendingKey = "";
                return;
            }
            CslolSkinEntry? entry = null;
            if (confirmed is int slot && slot != requestedSlot)
            {
                IReadOnlyList<CslolSkinEntry> catalog = _files.Catalog;
                if (catalog.Count == 0) catalog = await _files.LoadCatalogAsync(token).ConfigureAwait(false);
                entry = FileSkinSlotSelection.FindTarget(catalog, championId, skinId, chromaId);
            }
            var route = FileSkinSlotSelection.Choose(confirmed, requestedSlot, entry);
            if (entry is null || route is FileSkinSlotRoute.Native or FileSkinSlotRoute.Unknown or FileSkinSlotRoute.Unsupported)
            {
                _pendingKey = "";
                await _files.ReleaseIntentOverlayAsync(token).ConfigureAwait(false);
                SetStatus(route switch
                {
                    FileSkinSlotRoute.Native => $"英雄 {championId} 的 skin{confirmed} 已由客户端选中，无需文件覆盖",
                    FileSkinSlotRoute.Unknown => $"未确认英雄 {championId} 的实际皮肤槽位，未自动覆盖；可在换肤页手动应用",
                    _ => $"未找到可用目标皮肤资源（英雄 {championId} · skin{requestedSlot}）"
                });
                return;
            }
            int sourceSlot = confirmed.GetValueOrDefault();
            // Only use overlays generated entirely by mod-tools; the game rejected rewritten champion bases.
            SetStatus($"正在预挂载 {entry.DisplayName}（覆盖 skin{sourceSlot}）");
            CslolApplyResult result = await _files
                .ApplyFromIntentAsync(settings.CslolGamePath, entry, token, sourceSlot)
                .ConfigureAwait(false);
            if (result.Ok)
            {
                _pendingKey = "";
                _lastAppliedKey = intentKey;
                _lastAppliedAt = DateTime.UtcNow;
                var cache = _files.GetOverlayCacheInfo();
                SetStatus($"已预挂载 {entry.DisplayName}（覆盖 skin{sourceSlot}；缓存 {cache.Count} 项 {cache.Bytes / 1048576d:F0} MB）");
            }
            else
            {
                // 失败后丢弃本次意图，避免轮询反复启动工具。
                _pendingKey = "";
                SetStatus(result.Stage == "manual-slot-active" ? result.Message : $"预挂载失败：{result.Stage} {result.Message}");
            }
        }
        finally { _gate.Release(); }
    }

    private void SetStatus(string message)
    {
        if (message == _status) return;
        _status = message;
        RuntimeDiagnostics.Report("皮肤意图", "自动换肤", message);
    }

    private bool TryReadIntent(out int championId, out int skinId, out int chromaId, out long at)
    {
        championId = 0;
        skinId = 0;
        chromaId = 0;
        at = 0;
        try
        {
            string directory = _pluginsDirectory();
            if (!string.IsNullOrWhiteSpace(directory))
            {
                // The Pengu bridge only exposes the plugin's own status file, so the
                // intent travels inside runtime.json as a "skinIntent" field.
                string runtime = Path.Combine(directory, "lol-game-assistant-visuals", "runtime.json");
                if (File.Exists(runtime))
                {
                    // runtime.json 存在时只认它：解析不出意图就是没点皮肤，不再回落扫 leveldb。
                    return TryParseIntent(File.ReadAllText(runtime), out championId, out skinId, out chromaId, out at);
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
        _lifetime.Cancel();
        _gate.Dispose();
        _lifetime.Dispose();
    }
}
