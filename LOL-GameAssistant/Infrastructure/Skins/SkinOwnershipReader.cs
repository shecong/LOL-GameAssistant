using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Entity;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LOL_GameAssistant.Infrastructure.Skins;

// 仅供展示，不写入换肤流程使用的 LcuSkinCache，也不读取选人轮播里的 ownership。
internal sealed class SkinOwnershipReader(ILcuRequestSender lcu)
{
    internal sealed record Account(string Puuid, long SummonerId);
    internal sealed record Inventory(Account Owner, HashSet<int> Ids, Dictionary<string, int> Models);
    internal sealed record Item(int Id, string Name);
    internal sealed record Draft(long GameId, int ChampionId, string? Puuid, long SummonerId)
    {
        internal static Draft? From(ChampSelectSession? session)
        {
            if (session?.MyTeam == null) return null;
            var member = session.MyTeam.FirstOrDefault(m => m.CellId == session.LocalPlayerCellId);
            return member?.ChampionId > 0
                ? new(session.GameId, member.ChampionId, member.Puuid, member.SummonerId) : null;
        }

        internal bool Matches(Account account) =>
            (string.IsNullOrWhiteSpace(Puuid) || string.Equals(Puuid, account.Puuid, StringComparison.OrdinalIgnoreCase)) &&
            (SummonerId <= 0 || SummonerId == account.SummonerId);
    }

    internal async Task<Draft?> DraftAsync(CancellationToken token)
    {
        var json = await lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? null : Draft.From(JsonConvert.DeserializeObject<ChampSelectSession>(json));
    }

    internal async Task<Account?> CurrentAsync(CancellationToken token)
    {
        var json = await lcu.GetStringAsync("/lol-summoner/v1/current-summoner", token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        var user = JObject.Parse(json);
        var puuid = user.Value<string>("puuid")?.Trim();
        long id = user.Value<long?>("summonerId") ?? 0;
        return !string.IsNullOrWhiteSpace(puuid) && puuid != "0" &&
            puuid != Guid.Empty.ToString() && id > 0 ? new(puuid.ToLowerInvariant(), id) : null;
    }

    internal async Task<Inventory?> ReadAsync(Account account, CancellationToken token)
    {
        var json = await lcu.GetStringAsync("/lol-inventory/v2/inventory/CHAMPION_SKIN", token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        var owned = new HashSet<int>();
        var excluded = new HashSet<int>();
        var unknown = new HashSet<int>();
        foreach (var entry in JArray.Parse(json).OfType<JObject>())
        {
            if (entry.Value<string>("puuid") is { Length: > 0 } puuid &&
                !string.Equals(puuid.Trim(), account.Puuid, StringComparison.OrdinalIgnoreCase)) return null;
            if (!int.TryParse(entry["itemId"]?.ToString(), out int id) || id < 1000 || id % 1000 == 0) continue;
            var type = entry.Value<string>("ownershipType");
            if (Temporary(entry) || entry.SelectToken("ownership.owned")?.Value<bool?>() == false)
                excluded.Add(id);
            else if (string.Equals(type, "OWNED", StringComparison.OrdinalIgnoreCase))
                owned.Add(id);
            else if (string.IsNullOrWhiteSpace(type))
                unknown.Add(id);
            else
                excluded.Add(id);
        }

        // 部分客户端的库存只有 itemId。以本账号的英雄库存交叉确认，不能把可用等同于拥有。
        if (unknown.Count != 0)
        {
            var detail = await lcu.GetStringAsync($"/lol-champions/v1/inventories/{account.SummonerId}/champions", token)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(detail))
                foreach (var hero in JArray.Parse(detail).OfType<JObject>())
                {
                    foreach (var skin in hero["skins"]?.OfType<JObject>() ?? [])
                    {
                        Confirm(skin);
                        foreach (var chroma in skin["chromas"]?.OfType<JObject>() ?? []) Confirm(chroma);
                    }
                    foreach (var chroma in hero["chromas"]?.OfType<JObject>() ?? []) Confirm(chroma);
                }
        }
        owned.ExceptWith(excluded);
        var models = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var summary = await lcu.GetStringAsync("/lol-game-data/assets/v1/champion-summary.json", token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(summary))
                foreach (var hero in JArray.Parse(summary).OfType<JObject>())
                    if (hero.Value<string>("alias") is { Length: > 0 } model && hero.Value<int?>("id") is int id && id > 0)
                        models[model] = id;
        }
        catch (Exception e) when (e is HttpRequestException or Newtonsoft.Json.JsonException)
        {
            // 缺少模型映射时仍可按完整 ID 展示。
        }
        return new(account, owned, models);

        void Confirm(JObject entry)
        {
            if (int.TryParse(entry["id"]?.ToString(), out int id) && unknown.Contains(id) &&
                entry.SelectToken("ownership.owned")?.Value<bool?>() == true && !Temporary(entry))
                owned.Add(id);
        }
    }

    private static bool Temporary(JObject row) =>
        row.Value<bool?>("disabled") == true || row.Value<bool?>("isDisabled") == true ||
        row.Value<string>("itemStatus")?.ToUpperInvariant() is "DISABLED" or "EXPIRED" or "REVOKED" ||
        row.Value<long?>("quantity") is <= 0 ||
        row.SelectToken("ownership.rental.rented")?.Value<bool?>() == true ||
        row.SelectToken("rental.rented")?.Value<bool?>() == true ||
        row.Value<bool?>("rented") == true || row.Value<bool?>("isRental") == true ||
        row.Value<bool?>("isTemporary") == true || row.Value<bool?>("isExpired") == true ||
        row.Value<bool?>("permanent") == false ||
        row["expirationDate"]?.ToString() is { Length: > 0 } date && date != "0" && date != "-1";

    internal async Task<Item[]> ReadNamesAsync(int championId, Inventory inventory, CancellationToken token)
    {
        var json = await lcu.GetStringAsync($"/lol-game-data/assets/v1/champions/{championId}.json", token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return [];
        var hero = JObject.Parse(json);
        var names = new Dictionary<int, string>();
        var items = new Dictionary<int, Item>();
        foreach (var skin in hero["skins"]?.OfType<JObject>() ?? [])
        {
            int parent = skin.Value<int?>("id") ?? 0;
            names[parent] = skin.Value<string>("name") ?? $"#{parent}";
            Add(skin, null);
            foreach (var chroma in skin["chromas"]?.OfType<JObject>() ?? []) Add(chroma, names[parent]);
        }
        foreach (var chroma in hero["chromas"]?.OfType<JObject>() ?? [])
            Add(chroma, names.GetValueOrDefault(chroma.Value<int?>("parentSkinId") ?? 0) ?? "");
        return items.Values.ToArray();

        void Add(JObject row, string? parent)
        {
            int id = row.Value<int?>("id") ?? 0;
            if (id / 1000 != championId || !inventory.Ids.Contains(id)) return;
            var name = row.Value<string>("name");
            if (string.IsNullOrWhiteSpace(name)) name = $"#{id}";
            if (parent != null)
            {
                if (parent.Length > 0 && name.StartsWith(parent, StringComparison.OrdinalIgnoreCase))
                    name = name[parent.Length..].Trim(' ', '·', '-', '（', '）', '(', ')');
                if (name.Length == 0) name = $"#{id}";
                name = parent.Length == 0 ? $"炫彩 · {name}" : $"炫彩 {name} · {parent}";
            }
            items.TryAdd(id, new(id, name));
        }
    }
}
