using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.Net.Security;

namespace LOL_GameAssistant.Infrastructure.LiveGame;

/// <summary>
/// 读取游戏客户端本机 Live Client Data API 中与当前玩家有关的数据。
/// 仅在游戏进程已运行时可用，且不会请求位置、敌方冷却等信息。
/// </summary>
internal static class LocalLiveClientDataReader
{
    public static async Task<IReadOnlyList<LiveScoreboardPlayer>?> GetScoreboardAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Client.GetAsync("https://127.0.0.1:2999/liveclientdata/playerlist", cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseScoreboard(content);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    internal static IReadOnlyList<LiveScoreboardPlayer> ParseScoreboard(string content) =>
        JArray.Parse(content).OfType<JObject>().Select(ParsePlayer).ToArray();

    private static LiveScoreboardPlayer ParsePlayer(JObject player)
    {
        // 旧客户端可能把整个 scores、符文槽或单项数值写成 null。只忽略受影响的字段。
        var scores = player["scores"] as JObject;
        var runes = player["runes"] as JObject;
        var spells = player["summonerSpells"] as JObject;
        string identity = Text(player["riotId"]);
        if (string.IsNullOrWhiteSpace(identity))
        {
            string name = Text(player["riotIdGameName"]);
            string tag = player["riotIdTagLine"] is JValue { Value: long suffix }
                ? suffix.ToString(CultureInfo.InvariantCulture) : Text(player["riotIdTagLine"]);
            identity = name.Length > 0 && tag.Length > 0 ? name + "#" + tag : name;
        }
        bool? dead = player["isDead"] is JValue { Value: bool value } ? value : null;
        return new LiveScoreboardPlayer(identity, Text(player["summonerName"]), Text(player["team"]),
            Integer(scores?["kills"]), Integer(scores?["deaths"]), Integer(scores?["assists"]),
            Integer(scores?["creepScore"]), Number(scores?["wardScore"]))
        {
            ChampionName = Text(player["championName"]),
            IsBot = player["isBot"] is JValue { Value: true or 1L } ||
                bool.TryParse(Text(player["isBot"]), out bool bot) && bot,
            Level = Integer(player["level"]) is int level && level > 0 ? level : null,
            IsDead = dead,
            RespawnSeconds = dead == true && Number(player["respawnTimer"]) is double seconds && seconds <= int.MaxValue
                ? (int)Math.Ceiling(seconds) : null,
            Position = MatchParticipant.ResolvePosition(Text(player["position"]), null, null, null, null, null),
            Loadout = new(ParseRune(runes?["keystone"]), ParseRune(runes?["primaryRuneTree"]),
                ParseRune(runes?["secondaryRuneTree"]), ParseSpell(spells?["summonerSpellOne"]),
                ParseSpell(spells?["summonerSpellTwo"]))
        };
    }

    private static string Text(JToken? token) => token is JValue { Value: string text } ? text : "";

    private static double? Number(JToken? token)
    {
        double number = (token as JValue)?.Value switch
        {
            long n => n,
            double n => n,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) => n,
            _ => double.NaN
        };
        return double.IsFinite(number) && number >= 0 ? number : null;
    }

    private static int? Integer(JToken? token) =>
        Number(token) is double number && number <= int.MaxValue && number == Math.Truncate(number) ? (int)number : null;

    private static LiveGameAbility? ParseRune(JToken? value) =>
        value is JObject rune ? new(Integer(rune["id"]) ?? 0, Text(rune["displayName"])) : null;

    private static LiveGameAbility? ParseSpell(JToken? value)
    {
        if (value is not JObject spell) return null;
        string raw = Text(spell["rawDisplayName"]);
        const string prefix = "GeneratedTip_SummonerSpell_";
        const string suffix = "_DisplayName";
        string key = raw.StartsWith(prefix, StringComparison.Ordinal) && raw.EndsWith(suffix, StringComparison.Ordinal)
            ? raw[prefix.Length..^suffix.Length] : raw;
        // Match stable internal identifiers, not translated names or broad substring guesses.
        int id = Integer(spell["id"]) ?? key switch
        {
            "SummonerBoost" => 1,
            "SummonerExhaust" => 3,
            "SummonerFlash" => 4,
            "SummonerHaste" => 6,
            "SummonerHeal" => 7,
            "SummonerSmite" => 11,
            "SummonerTeleport" => 12,
            "SummonerMana" => 13,
            "SummonerDot" => 14,
            "SummonerBarrier" => 21,
            "SummonerSnowball" => 32,
            "SummonerSnowURFSnowball_Mark" => 39,
            _ => 0
        };
        return new(id, Text(spell["displayName"]));
    }

    private static readonly HttpClient Client;

    /// <summary>初始化 LocalLiveClientDataReader 使用的共享状态。</summary>
    static LocalLiveClientDataReader()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = static (request, _, _, errors) =>
                request.RequestUri?.Host == "127.0.0.1" || errors == SslPolicyErrors.None
        };
        Client = new HttpClient(NetworkTrafficService.Handler(NetworkModule.LiveGame, handler)) { Timeout = TimeSpan.FromSeconds(3) };
    }

    /// <summary>读取当前玩家的金币、装备及游戏时间状态。</summary>
    public static async Task<LocalLiveClientOwnState?> GetOwnStateAsync(CancellationToken cancellationToken = default)
    {
        LocalLiveClientSnapshot? snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return snapshot == null
            ? null
            : new LocalLiveClientOwnState(snapshot.CurrentGold, snapshot.Items, snapshot.GameTimeSeconds);
    }

    /// <summary>
    /// 一次读取 allgamedata，关联 activePlayer 与 allPlayers 中的本人，获得一致的状态、装备和事件。
    /// </summary>
    public static async Task<LocalLiveClientSnapshot?> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Client.GetAsync("https://127.0.0.1:2999/liveclientdata/allgamedata", cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return CoachingTelemetryParser.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        catch (Newtonsoft.Json.JsonReaderException)
        {
            return null;
        }
    }

    /// <summary>读取游戏客户端返回的当前玩法模式。</summary>
    public static async Task<string?> GetGameModeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using HttpResponseMessage response = await Client.GetAsync(
                "https://127.0.0.1:2999/liveclientdata/gamestats",
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return JObject.Parse(content)["gameMode"]?.Value<string>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取当前对局已进行的秒数。</summary>
    public static async Task<int?> GetGameTimeSecondsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using HttpResponseMessage response = await Client.GetAsync(
                "https://127.0.0.1:2999/liveclientdata/gamestats",
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (int)Math.Max(0, JObject.Parse(content)["gameTime"]?.Value<double>() ?? 0);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>从 Live Client API 提取的当前玩家金币、装备和游戏时间。</summary>
internal sealed record LocalLiveClientOwnState(int CurrentGold, IReadOnlyList<string> Items, int GameTimeSeconds);
/// <summary>一次读取得到的玩家状态、游戏时间和模式快照。</summary>
internal sealed record LocalLiveClientSnapshot(int CurrentGold, IReadOnlyList<string> Items, int GameTimeSeconds, string? GameMode)
{ public LOL_GameAssistant.Domain.Coaching.CoachingTelemetry? Telemetry { get; init; } }
