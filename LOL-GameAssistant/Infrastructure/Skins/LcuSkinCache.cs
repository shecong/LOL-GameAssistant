using LOL_GameAssistant.Application.LeagueClient;
using Newtonsoft.Json.Linq;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>客户端插件目录里的一只皮肤（父皮肤，不含炫彩）。</summary>
public sealed record LcuSkinEntry(int SkinId, int SkinNumber, string Name, bool IsBase, bool Owned);

/// <summary>一只炫彩：ParentSkinId 是它所属的皮肤。</summary>
public sealed record LcuChromaEntry(int ChromaId, int ParentSkinId, string Name, bool Owned);

/// <summary>一个英雄在客户端里的皮肤/炫彩目录（对齐 Rose 的 ChampionSkinCache）。</summary>
public sealed record LcuChampionSkins(int ChampionId, string Alias, string Name,
    IReadOnlyList<LcuSkinEntry> Skins, IReadOnlyList<LcuChromaEntry> Chromas);

/// <summary>
/// 读 LCU 的英雄皮肤数据并缓存：skins、chromas、parentSkinId、ownership。
/// Rose 用 <c>ChampionSkinCache</c> + <c>chroma_id_map</c> 做同一件事。
/// </summary>
public sealed class LcuSkinCache(ILcuRequestSender lcu)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan OwnedLifetime = TimeSpan.FromMinutes(5);
    // 目录只存公共数据。带拥有标记的视图仅在本次库存有效期间复用。
    private readonly Dictionary<int, (LcuChampionSkins Data, DateTime Expires)> _catalog = new();
    private readonly Dictionary<int, LcuChampionSkins> _views = new();
    private readonly object _sync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private HashSet<int>? _ownedSkins;
    private DateTime _ownedExpiry;
    private long _generation;

    /// <summary>账号、选人会话或客户端切换时立即作废，旧请求完成后不得重新填充缓存。</summary>
    internal void Invalidate()
    {
        lock (_sync)
        {
            _generation++;
            _catalog.Clear();
            _views.Clear();
            _ownedSkins = null;
            _ownedExpiry = default;
        }
    }

    public async Task<LcuChampionSkins?> GetAsync(int championId, CancellationToken token)
    {
        if (championId <= 0) return null;
        long generation;
        lock (_sync)
        {
            if (PeekLocked(championId) is { } cached) return cached;
            generation = _generation;
        }
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            LcuChampionSkins? data;
            lock (_sync)
            {
                if (generation != _generation) return null;
                if (PeekLocked(championId) is { } cached) return cached;
                data = _catalog.TryGetValue(championId, out var entry) && entry.Expires > DateTime.UtcNow
                    ? entry.Data : null;
            }
            bool refreshCatalog = data is null;
            if (data is null)
            {
                string? json = await lcu.GetStringAsync($"/lol-game-data/assets/v1/champions/{championId}.json", token)
                    .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) return null;
                data = Parse(championId, JObject.Parse(json));
            }
            lock (_sync)
            {
                if (generation != _generation) return null;
                if (refreshCatalog)
                {
                    _catalog[championId] = (data, DateTime.UtcNow + Lifetime);
                    _views.Remove(championId);
                }
                if (_ownedSkins is not null && _ownedExpiry > DateTime.UtcNow)
                    return _views[championId] = WithOwnership(data, _ownedSkins);
            }
            var owned = await GetOwnedSkinsAsync(token).ConfigureAwait(false);
            lock (_sync)
            {
                if (generation != _generation) return null;
                _views.Clear();
                _ownedSkins = owned;
                // 读取失败只返回公共目录，下次查询会重试，绝不沿用过期账号的拥有信息。
                if (owned is null) return data;
                _ownedExpiry = DateTime.UtcNow + OwnedLifetime;
                return _views[championId] = WithOwnership(data, owned);
            }
        }
        catch (Exception error) when (error is HttpRequestException or Newtonsoft.Json.JsonException
            or OperationCanceledException or InvalidOperationException or FormatException or OverflowException)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public LcuChampionSkins? Peek(int championId)
    {
        lock (_sync) return PeekLocked(championId);
    }

    private LcuChampionSkins? PeekLocked(int championId)
    {
        DateTime now = DateTime.UtcNow;
        return _ownedExpiry > now && _catalog.TryGetValue(championId, out var entry) && entry.Expires > now
            ? _views.GetValueOrDefault(championId) : null;
    }

    private static LcuChampionSkins WithOwnership(LcuChampionSkins data, HashSet<int> owned) => data with
    {
        Skins = data.Skins.Select(item => item with { Owned = owned.Contains(item.SkinId) }).ToArray(),
        Chromas = data.Chromas.Select(item => item with { Owned = owned.Contains(item.ChromaId) }).ToArray()
    };

    /// <summary>Rose 的 <c>owned_skins()</c>：/lol-inventory/v2/inventory/CHAMPION_SKIN 的 itemId。</summary>
    private async Task<HashSet<int>?> GetOwnedSkinsAsync(CancellationToken token)
    {
        try
        {
            string? json = await lcu.GetStringAsync("/lol-inventory/v2/inventory/CHAMPION_SKIN", token)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return null;
            var ids = new HashSet<int>();
            foreach (JObject item in JArray.Parse(json).OfType<JObject>())
            {
                if (item.Value<int?>("itemId") is int id && id > 0) ids.Add(id);
            }
            return ids;
        }
        catch (Exception error) when (error is HttpRequestException or Newtonsoft.Json.JsonException
            or InvalidOperationException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static LcuChampionSkins Parse(int championId, JObject data)
    {
        string alias = data.Value<string>("alias") ?? "";
        string name = data.Value<string>("name") ?? alias;
        var skins = new List<LcuSkinEntry>();
        var chromas = new List<LcuChromaEntry>();
        var seenSkins = new HashSet<int>();
        var seenChromas = new HashSet<int>();

        void AddSkin(int id, string itemName)
        {
            if (id <= 0 || !seenSkins.Add(id)) return;
            skins.Add(new LcuSkinEntry(id, id % 1000, itemName, id % 1000 == 0, false));
        }
        void AddChroma(int id, int parent, string itemName)
        {
            if (id <= 0 || parent <= 0 || !seenChromas.Add(id)) return;
            chromas.Add(new LcuChromaEntry(id, parent, itemName, false));
        }

        if (data["skins"] is JArray skinArray)
        {
            foreach (JObject skin in skinArray.OfType<JObject>())
            {
                int id = skin.Value<int>("id");
                string skinName = skin.Value<string>("name") ?? "";
                AddSkin(id, skinName);
                if (skin["chromas"] is not JArray nested) continue;
                foreach (JObject chroma in nested.OfType<JObject>())
                    AddChroma(chroma.Value<int>("id"), chroma.Value<int?>("parentSkinId") ?? id,
                        chroma.Value<string>("name") ?? "");
            }
        }
        if (data["chromas"] is JArray chromaArray)
        {
            foreach (JObject chroma in chromaArray.OfType<JObject>())
            {
                int parent = chroma.Value<int?>("parentSkinId") ?? 0;
                AddChroma(chroma.Value<int>("id"), parent, chroma.Value<string>("name") ?? "");
            }
        }
        return new LcuChampionSkins(championId, alias, name, skins, chromas);
    }
}
