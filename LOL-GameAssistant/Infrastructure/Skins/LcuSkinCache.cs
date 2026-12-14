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
    private readonly Dictionary<int, (LcuChampionSkins Data, DateTime Expires)> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _ownedGate = new(1, 1);
    private HashSet<int>? _ownedSkins;
    private DateTime _ownedExpiry;

    public async Task<LcuChampionSkins?> GetAsync(int championId, CancellationToken token)
    {
        if (championId <= 0) return null;
        if (TryGet(championId, out var cached)) return cached;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (TryGet(championId, out cached)) return cached;
            string? json = await lcu.GetStringAsync($"/lol-game-data/assets/v1/champions/{championId}.json", token)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return null;
            var data = Parse(championId, JObject.Parse(json));
            if (data is null) return null;
            var owned = await GetOwnedSkinsAsync(token).ConfigureAwait(false);
            if (owned is { Count: > 0 })
            {
                data = data with
                {
                    Skins = data.Skins.Select(item => item with { Owned = owned.Contains(item.SkinId) }).ToArray(),
                    Chromas = data.Chromas.Select(item => item with { Owned = owned.Contains(item.ChromaId) }).ToArray()
                };
            }
            _cache[championId] = (data, DateTime.UtcNow + Lifetime);
            return data;
        }
        catch (Exception error) when (error is HttpRequestException or Newtonsoft.Json.JsonException
            or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public LcuChampionSkins? Peek(int championId) => TryGet(championId, out var data) ? data : null;

    private bool TryGet(int championId, out LcuChampionSkins? data)
    {
        data = null;
        if (!_cache.TryGetValue(championId, out var item) || item.Expires <= DateTime.UtcNow) return false;
        data = item.Data;
        return true;
    }

    /// <summary>Rose 的 <c>owned_skins()</c>：/lol-inventory/v2/inventory/CHAMPION_SKIN 的 itemId。</summary>
    private async Task<HashSet<int>?> GetOwnedSkinsAsync(CancellationToken token)
    {
        if (_ownedSkins is not null && _ownedExpiry > DateTime.UtcNow) return _ownedSkins;
        await _ownedGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_ownedSkins is not null && _ownedExpiry > DateTime.UtcNow) return _ownedSkins;
            string? json = await lcu.GetStringAsync("/lol-inventory/v2/inventory/CHAMPION_SKIN", token)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return _ownedSkins;
            var ids = new HashSet<int>();
            foreach (JObject item in JArray.Parse(json).OfType<JObject>())
            {
                if (item.Value<int?>("itemId") is int id && id > 0) ids.Add(id);
            }
            _ownedSkins = ids;
            _ownedExpiry = DateTime.UtcNow + OwnedLifetime;
            return ids;
        }
        catch (Exception error) when (error is HttpRequestException or Newtonsoft.Json.JsonException
            or OperationCanceledException or InvalidOperationException)
        {
            return _ownedSkins;
        }
        finally
        {
            _ownedGate.Release();
        }
    }

    private static LcuChampionSkins? Parse(int championId, JObject data)
    {
        string alias = data.Value<string>("alias") ?? "";
        string name = data.Value<string>("name") ?? alias;
        var skins = new List<LcuSkinEntry>();
        var chromas = new List<LcuChromaEntry>();
        var seenSkins = new HashSet<int>();
        var seenChromas = new HashSet<int>();

        void AddSkin(int id, string itemName, bool owned)
        {
            if (id <= 0 || !seenSkins.Add(id)) return;
            skins.Add(new LcuSkinEntry(id, id % 1000, itemName, id % 1000 == 0, owned));
        }
        void AddChroma(int id, int parent, string itemName, bool owned)
        {
            if (id <= 0 || parent <= 0 || !seenChromas.Add(id)) return;
            chromas.Add(new LcuChromaEntry(id, parent, itemName, owned));
        }

        if (data["skins"] is JArray skinArray)
        {
            foreach (JObject skin in skinArray.OfType<JObject>())
            {
                int id = skin.Value<int>("id");
                string skinName = skin.Value<string>("name") ?? "";
                bool skinOwned = skin["ownership"]?["owned"]?.Value<bool?>() ?? false;
                AddSkin(id, skinName, skinOwned);
                if (skin["chromas"] is not JArray nested) continue;
                foreach (JObject chroma in nested.OfType<JObject>())
                    AddChroma(chroma.Value<int>("id"), chroma.Value<int?>("parentSkinId") ?? id,
                        chroma.Value<string>("name") ?? "",
                        chroma["ownership"]?["owned"]?.Value<bool?>() ?? false);
            }
        }
        if (data["chromas"] is JArray chromaArray)
        {
            foreach (JObject chroma in chromaArray.OfType<JObject>())
            {
                int parent = chroma.Value<int?>("parentSkinId") ?? 0;
                AddChroma(chroma.Value<int>("id"), parent, chroma.Value<string>("name") ?? "",
                    chroma["ownership"]?["owned"]?.Value<bool?>() ?? false);
            }
        }
        return new LcuChampionSkins(championId, alias, name, skins, chromas);
    }
}
