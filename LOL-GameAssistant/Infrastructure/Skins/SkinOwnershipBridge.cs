using System.Security.Cryptography;
using System.Text;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.Pengu;
using Newtonsoft.Json.Linq;
using static LOL_GameAssistant.Infrastructure.Skins.SkinOwnershipReader;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>只读判断选人页展示能力。插件未确认显示时，交由助手显示随选人页更新的清单。</summary>
internal sealed class SkinOwnershipBridge(ILcuRequestSender lcu, Func<string?> pluginsDirectory)
{
    internal sealed record Display(string? Directory = null, long RenderedUntil = 0, int RenderedChampion = 0);
    private readonly object _gate = new();
    private string? _clientKey, _clientPath, _packageStamp;
    private bool _builtIn;
    private string? _publishedTo;
    private SkinOwnershipHint? _published;
    private Inventory? _source;

    internal async Task<Display?> DetectAsync(string clientKey, CancellationToken token)
    {
        var root = PluginBridgeLocator.Resolve(pluginsDirectory);
        bool livePlugin = false;
        try
        {
            var file = string.IsNullOrWhiteSpace(root) ? null :
                new FileInfo(Path.Combine(root, PluginBridgeLocator.PluginFolder, PluginBridgeLocator.RuntimeFile));
            if (file is { Exists: true, Length: > 0 and <= 131072 })
            {
                var state = JObject.Parse(await File.ReadAllTextAsync(file.FullName, token).ConfigureAwait(false));
                var stamp = state["timestamp"]?.ToObject<DateTimeOffset>();
                var age = (DateTimeOffset.UtcNow - stamp)?.TotalSeconds;
                livePlugin = age is >= -3 and < 25 && state.Value<bool?>("active") == true;
                if (livePlugin &&
                    state.Value<bool?>("unlockEnabled") == true && state.Value<bool?>("enabled") != false)
                {
                    if (state.Value<bool?>("managed") == true && state.Value<bool?>("skinOwnershipBadges") == true)
                        return new(root, state.Value<long?>("skinOwnershipUntil") ?? 0,
                            state.Value<int?>("skinOwnershipChampion") ?? 0);
                    return new();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
        {
            // 心跳文件可能正在替换，仍可检查当前客户端的独立选人页。
        }

        // 国服可只启用内置选人页。只检查当前连接的目录，客户端或文件变动后才重新验包。
        if (_clientKey != clientKey || _clientPath == null)
        {
            var path = await ClientInstallDirectory.ReadAsync(lcu, token).ConfigureAwait(false);
            _clientPath = ClientPluginUnlock.ResolveClientDirectory(path);
            _clientKey = clientKey;
            _packageStamp = null;
        }
        if (_clientPath == null) return null;
        if (!livePlugin)
        {
            foreach (var loader in new[] { PenguRegionalLoaders.China, PenguRegionalLoaders.International })
            {
                if (loader.ReadSession() is not { } session ||
                    !string.Equals(ClientPluginUnlock.ResolveClientDirectory(session.ClientDirectory), _clientPath,
                        StringComparison.OrdinalIgnoreCase)) continue;
                var plugins = session.PluginsDirectory ?? loader.PluginsDirectory;
                if (!string.IsNullOrWhiteSpace(plugins) &&
                    File.Exists(Path.Combine(plugins, PluginBridgeLocator.PluginFolder, "settings.json")) &&
                    new PenguVisualSettingsService(() => plugins).Read() is { Enabled: true, UnlockLockedSkins: true })
                    return new();
            }
        }
        string fingerprint = string.Join('|', ClientPluginUnlock.Targets.Select(target =>
        {
            var info = new FileInfo(ClientPluginUnlock.WadPath(_clientPath, target));
            return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "-";
        }));
        if (_packageStamp != fingerprint)
        {
            _builtIn = ClientPluginUnlock.Inspect(_clientPath).Any(result => result.State == "patched");
            _packageStamp = fingerprint;
        }
        return _builtIn ? new() : null;
    }

    // 限于本英雄，插件必须用当前账号重新计算才能匹配。不要把 PUUID 和库存明文写入插件。
    internal bool UseInline(Display display, Inventory inventory, int championId, Func<bool> current)
    {
        lock (_gate)
        {
            if (!current()) return false;
            string? root = display.Directory;
            if (root != _publishedTo || championId <= 0 || _published?.ChampionId != championId ||
                _source != inventory) Clear();
            if (root == null || championId <= 0) return false;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            bool acknowledged = _published != null && display.RenderedChampion == championId &&
                display.RenderedUntil == _published.Until && _published.Until > now;
            if (_published == null || _published.Until - now < 7000)
            {
                bool first = _published == null;
                long until = now + 20000;
                string puuid = inventory.Owner.Puuid;
                var marks = inventory.Ids.Where(id => id / 1000 == championId)
                    .Select(id => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
                        FormattableString.Invariant($"{until}:{puuid}:{id}"))))).ToArray();
                if (marks.Length == 0) return false;
                var hint = new SkinOwnershipHint(championId, until, marks);
                if (!current() || !new PenguVisualSettingsService(() => root).PublishSkinOwnership(hint)) return false;
                _source = inventory;
                _published = hint;
                _publishedTo = root;
                // 首次等插件一轮。已切到伴随清单时，续期不反复隐藏清单。
                return first || acknowledged;
            }
            return acknowledged;
        }
    }

    internal void RequestClear()
    {
        var previous = Volatile.Read(ref _published);
        if (previous != null) _ = Task.Run(() => Clear(previous));
    }

    internal void Clear(SkinOwnershipHint? expected = null)
    {
        lock (_gate)
        {
            if (_publishedTo == null || expected != null && !ReferenceEquals(expected, _published)) return;
            try { new PenguVisualSettingsService(() => _publishedTo).PublishSkinOwnership(null, _published?.Until); }
            catch (Exception) { /* 文件暂不可写时插件仍会按到期时间自行清除。 */ }
            _source = null;
            _published = null;
            _publishedTo = null;
        }
    }
}
