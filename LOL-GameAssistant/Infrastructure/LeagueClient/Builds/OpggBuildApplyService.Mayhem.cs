using LOL_GameAssistant.Application.Builds;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

public sealed partial class OpggBuildApplyService
{
    private const string MayhemDataHost = "https://data.aramkit.com";

    /// <summary>Fetch the same versioned ARAM: Mayhem data for both builds and augments.</summary>
    private async Task<OpggBuildPayload> FetchMayhemBuildPayloadAsync(int championId, CancellationToken token)
    {
        var index = JObject.Parse(await _mayhemHttp.GetStringAsync(
            $"{MayhemDataHost}/data/versions.json", token).ConfigureAwait(false));
        string? version = (index["latest"] as JValue)?.Value as string;
        var selected = MayhemRows(index["versions"]).FirstOrDefault(row =>
            ((row["version"] as JValue)?.Value as string) == version);
        string? path = (selected?["dataPath"] as JValue)?.Value as string;
        if (string.IsNullOrWhiteSpace(version) || path == null ||
            !Regex.IsMatch(path, @"\Adata/[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant))
            throw new JsonException("missing ARAMKit version path");

        var detail = JObject.Parse(await _mayhemHttp.GetStringAsync(
            $"{MayhemDataHost}/{path}/stats/all/champion-details/{championId}.json", token).ConfigureAwait(false));
        if (MayhemId(detail.SelectToken("champion.id")) != championId)
            throw new JsonException("unexpected ARAMKit champion");
        token.ThrowIfCancellationRequested();
        return ParseMayhemDetail(detail, version);
    }

    internal static OpggBuildPayload ParseMayhemDetail(JObject detail, string version)
    {
        var augments = MayhemRows(detail.SelectToken("augments.all"))
            .Select(row => (Id: MayhemId(row["id"]), Samples: MayhemSamples(row), Win: MayhemRatio(row["winRate"])))
            .Where(row => row.Id >= 1000 && row.Samples >= 100 && row.Win.HasValue)
            .OrderByDescending(row => row.Samples)
            .DistinctBy(row => row.Id)
            .Select(row => new OpggAugmentRecommendation(row.Id, -1, row.Samples,
                (int)Math.Round(row.Win!.Value * row.Samples)))
            .OrderByDescending(row => row.WinRate).ThenByDescending(row => row.Matches)
            .ToArray();

        int[] spells = MayhemRows(detail["summoners"]).OrderByDescending(MayhemSamples)
            .Select(row => MayhemIds(row["spells"]))
            .FirstOrDefault(ids => IsDistinctList(ids, 2)) ?? [];
        int total = MayhemId(detail.SelectToken("champion.stats.sampleCount"));

        var options = new List<OpggBuildOption>();
        foreach (var profile in MayhemRows(detail.SelectToken("builds.filtered.archetypes"))
            .SelectMany(archetype => MayhemRows(archetype["profiles"]))
            .OrderByDescending(MayhemSamples))
        {
            int[] itemSet = MayhemIds(profile["itemSet"]);
            int samples = MayhemSamples(profile);
            if (!IsDistinctList(itemSet, 3) || samples == 0 || MayhemRatio(profile["winRate"]) is not double win)
                continue;

            // Stats are for the three-item set across purchase orders. Display its
            // most sampled observed order, not the ordering of an unrelated route.
            var route = MayhemRows(profile["routes"]).OrderByDescending(MayhemSamples)
                .Select(row => (Row: row, Core: MayhemIds(row["purchaseOrder"])))
                .FirstOrDefault(row => IsDistinctList(row.Core, 3) && itemSet.All(row.Core.Contains));
            int[] core = route.Core ?? itemSet;
            var starter = MayhemRows(route.Row?["starters"]).OrderByDescending(MayhemSamples)
                .Select(row => MayhemIds(row["items"]))
                .FirstOrDefault(ids => ids.Length is > 0 and <= 5 && ids.All(id => id > 0)) ?? [];
            var optional = MayhemRows(route.Row?["boots"]).OrderByDescending(MayhemSamples)
                .Select(row => MayhemId(row.SelectToken("item.id"))).Where(id => id > 0 && !core.Contains(id)).Take(1)
                .Concat(MayhemRows(route.Row?["laterItems"]).OrderByDescending(MayhemSamples)
                    .Select(row => MayhemId(row.SelectToken("item.id"))))
                .Where(id => id > 0 && !core.Contains(id)).Distinct().Take(6).ToArray();

            // ARAMKit's profile pickRate is conditional on its archetype, not on
            // all champion games. Normalize to the same denominator across builds.
            double? pick = total >= samples ? samples * 100d / total : null;
            options.Add(new OpggBuildOption(options.Count + 1, starter, core, optional,
                0, 0, [], samples, (int)Math.Round(win * samples), spells, "aram_mayhem", win * 100d, pick));
        }

        return new OpggBuildPayload(options, augments, [], version);
    }

    private static IEnumerable<JObject> MayhemRows(JToken? token) => (token as JArray)?.OfType<JObject>() ?? [];
    private static int MayhemSamples(JObject row) => MayhemId(row["sampleCount"]);
    private static int MayhemId(JToken? token) =>
        token?.Type == JTokenType.Integer &&
        int.TryParse(token.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0;
    private static int[] MayhemIds(JToken? token) => token is JArray array
        ? array.Select(row => row is JObject entry ? MayhemId(entry["id"]) : 0).ToArray() : [];
    private static bool IsDistinctList(int[] ids, int length) =>
        ids.Length == length && ids.All(id => id > 0) && ids.Distinct().Count() == length;

    private static double? MayhemRatio(JToken? token)
    {
        if (token?.Type is not (JTokenType.Integer or JTokenType.Float)) return null;
        double value = token.Value<double>();
        return value is >= 0 and <= 1 ? value : null;
    }
}
