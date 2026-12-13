using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Helper;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

public sealed partial class LcuClientFeatureService
{
    // 禁用自动重定向和持久 Cookie；登录态只在本次请求内发送至固定的腾讯服务。
    private static readonly HttpClient RewardHttp = new(NetworkTrafficService.Handler(NetworkModule.Rewards, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }))
    { Timeout = TimeSpan.FromSeconds(15) };

    private readonly HttpClient _rewardHttp;
    private const string DailyGoodsId = "338943";
    private const string MallApi = "https://apps.game.qq.com/daoju/igw/main";

    public async Task<IReadOnlyList<ClientRewardGrant>> GetPendingRewardsAsync(CancellationToken cancellationToken = default) =>
        (await ScanRewardsAsync(cancellationToken).ConfigureAwait(false)).Rewards;

    public async Task<ClientRewardScan> ScanRewardsAsync(CancellationToken cancellationToken = default)
    {
        var rewards = new List<ClientRewardGrant>();
        var sources = new List<ClientRewardSourceStatus>();
        await Scan("客户端奖励接口", async () =>
        {
            // 国服当前未开放 Swagger；使用真实 /help 目录识别已知协议，不遍历试写接口。
            var help = await ReadRewardJson("/help", cancellationToken) as JObject;
            var functions = help?["functions"] as JObject;
            if (functions == null) throw new InvalidOperationException("接口目录暂不可用");
            string[] names = ["GetLolRewardsV1Grants", "PostLolRewardsV1GrantsByGrantIdSelect",
                "GetLolEventHubV1Events", "GetLolEventHubV1EventsByEventIdRewardTrackItems",
                "PostLolEventHubV1EventsByEventIdRewardTrackClaimAll", "GetLolTencentCookieRelayV1TftCookies"];
            int found = names.Count(name => functions.Property(name) != null);
            return $"已从 /help 识别 {found}/{names.Length} 项奖励相关接口；各来源的可用状态见下方";
        });
        // 各源独立失败；不能把无法查询解释为“已全部领取”。
        await Scan("待选奖励", async () =>
        {
            string? raw = await _lcu.GetStringAsync("/lol-rewards/v1/grants", cancellationToken).ConfigureAwait(false);
            if (ParseRewardJson(raw) is not JArray data) throw new InvalidOperationException("奖励接口暂不可用");
            var grants = ParseSelectionRewards(data);
            rewards.AddRange(grants);
            return $"{grants.Count} 组待选奖励";
        });
        await Scan("战令", async () =>
        {
            if (await ReadRewardJson("/lol-event-hub/v1/events", cancellationToken) is not JArray events)
                throw new InvalidOperationException("活动目录暂不可用");
            foreach (var entry in events.OfType<JObject>())
            {
                string? id = entry.Value<string>("eventId");
                if (string.IsNullOrEmpty(id)) continue;
                string root = EventRewardPath(id);
                var progress = await ReadRewardJson(root + "/progress", cancellationToken) as JObject;
                var items = await ReadRewardJson(root + "/items", cancellationToken) as JArray;
                var unclaimed = await ReadRewardJson(root + "/unclaimed-rewards", cancellationToken) as JObject;
                string name = entry.SelectToken("eventInfo.eventName")?.ToString() ?? "战令";
                if (progress == null || items == null || unclaimed?["rewardsCount"] == null)
                { sources.Add(new(name, "逐级奖励接口暂不可用，未判定已领完")); continue; }
                string detail = string.Join("\n", items.OfType<JObject>().Select(item =>
                    $"第 {item["threshold"]} 级：" + string.Join("；", (item["rewardOptions"] as JArray ?? [])
                        .OfType<JObject>().Select(option => $"{option["rewardName"]}（{RewardState(option.Value<string>("state"))}）"))));
                int count = unclaimed.Value<int>("rewardsCount");
                sources.Add(new(name, $"当前 {progress["level"]}/{progress["totalLevels"]} 级，可领取 {count} 项\n{detail}"));
                if (count <= 0) continue;
                rewards.Add(new("event:" + id, name + $" · {count} 项已解锁奖励", 0, [])
                {
                    Source = "战令",
                    RequiresSelection = false,
                    MinimumSelections = 0,
                    Description = "领取该战令所有已解锁奖励；需要自选的奖励会进入待选奖励。"
                });
            }
            return "已扫描各活动的等级进度和逐级奖励";
        });
        await Scan("商城每日精粹箱", async () =>
        {
            var session = await GetScanSession(cancellationToken).ConfigureAwait(false);
            int remaining = await GetDailyRemaining(session, cancellationToken).ConfigureAwait(false);
            if (remaining > 0)
                rewards.Add(new("mall:daily-essence", "商城每日免费精粹箱", 0, [])
                {
                    Source = "商城每日精粹箱",
                    RequiresSelection = false,
                    MinimumSelections = 0,
                    Description = "领取 1 个每日免费箱，不消耗点券、精粹或魄罗币。"
                });
            return remaining > 0 ? "今日可领取" : "今日无可领取次数";
        });
        await Scan("好运魄罗", async () =>
        {
            MallSession session;
            try { session = await GetScanSession(cancellationToken).ConfigureAwait(false); }
            catch (SessionUnavailableException e) when (!cancellationToken.IsCancellationRequested)
            { return e.Message + "；" + await PreviewPoroMonthAsync(cancellationToken).ConfigureAwait(false); }
            PoroScan scan;
            try { scan = await ScanPoroRewardsAsync(cancellationToken, session).ConfigureAwait(false); }
            catch (Exception ex) when (!session.HasSkey && !cancellationToken.IsCancellationRequested && ex is HttpRequestException
                or InvalidOperationException or JsonException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
            { return await PreviewPoroMonthAsync(cancellationToken).ConfigureAwait(false); }
            foreach (var gift in scan.Gifts.Where(g => g.CanClaim))
                rewards.Add(new($"poro:{scan.Month}:{gift.Stage}", gift.Name, 0, [])
                { Source = "好运魄罗", RequiresSelection = false, MinimumSelections = 0, Description = gift.Description });
            return $"本月已签到 {scan.Days} 天，可领取 {scan.Gifts.Count(g => g.CanClaim)} 组礼包\n" +
                string.Join("\n", scan.Gifts.Select(g => $"{(g.Stage == "0" ? "掌盟礼包" : g.Stage + " 天礼包")}：{g.Name}（{g.State}） {g.Description}"));
        });
        PalmDirectory? palmDirectory = null;
        await Scan("掌盟活动目录", async () =>
        {
            palmDirectory = await ScanPalmDirectoryAsync(cancellationToken).ConfigureAwait(false);
            return palmDirectory.Status.Message;
        });
        if (palmDirectory != null)
            await AddPalmMatchHintsAsync(palmDirectory.Activities, sources, cancellationToken).ConfigureAwait(false);
        foreach (var activity in PalmEvents.Where(e => palmDirectory?.Activities.Any(uri => MatchesPalmEvent(uri, e)) == true))
            await Scan(activity.Name, async () =>
            {
                var scan = await ReadPalmEventAsync(activity, cancellationToken).ConfigureAwait(false);
                rewards.AddRange(scan.Rewards);
                return scan.Message;
            });
        return new(rewards, sources);

        async Task Scan(string source, Func<Task<string>> read)
        {
            try
            {
                string message = await read().ConfigureAwait(false);
                sources.Add(new(source, message)
                { OfficialUrl = source == "掌盟活动目录" ? PalmActivityCenter : PalmEvents.FirstOrDefault(e => e.Name == source) is { } activity ? PalmEventUrl(activity) : null });
                RuntimeDiagnostics.Report("客户端奖励", source, message.Replace('\n', ' '));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException
                or System.Net.WebSockets.WebSocketException or FormatException or ArgumentException or OverflowException)
            {
                string reason = e switch
                {
                    SessionUnavailableException or RegionUnavailableException => e.Message,
                    OperationCanceledException => "请求超时，请稍后重试",
                    HttpRequestException => "网络请求失败，请检查连接",
                    JsonException => "接口返回格式异常",
                    _ => "未能确认奖励状态，请稍后重试"
                };
                sources.Add(new(source, "扫描未完成，" + reason));
                RuntimeDiagnostics.Report("客户端奖励", source, "扫描未完成：" + reason);
            }
        }
    }

    // 仅用公开月表展示门槛；不发起签到，也不把目录当成账号可领列表。
    private async Task<string> PreviewPoroMonthAsync(CancellationToken token)
    {
        const string note = "赏金任务完成后自动到账。签到请看「喜庆魄罗的礼物」；账号查询未完成，签到天数和领取记录未确认。";
        string month = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMM", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            var data = await ReadPoroObjectAsync(new Uri($"https://lol.qq.com/act/a20170405signin/publish/LOL_SignInReward_{month}.js"),
                "LOLSignInReward", token).ConfigureAwait(false);
            if (data["date"]?.ToString() != month || data["stage-reward"] is not JArray stages || stages.Count == 0)
                return note + " 月表未确认。";
            var lines = new List<string> { note, $"{month} 官方月表（非领取状态）" };
            foreach (var gift in stages.OfType<JObject>())
                if (int.TryParse(gift["stage"]?.ToString(), out int days) && days is >= 1 and <= 31)
                    lines.Add($"累计 {days} 天：{ToPoroGift(gift, days.ToString(), false, null).Description}");
            if (data["initial-reward"] is JObject initial)
                lines.Add("掌盟独立礼包：" + ToPoroGift(initial, "0", false, null).Description);
            return string.Join("\n", lines);
        }
        catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException or ArgumentException)
        { return note + " 月表读取失败。"; }
    }

    // 两个活动按北京时间区分统计起点。仅计算能辨认的匹配对局，不能代替官方记录。
    internal static (int Games, int Wins) CountPalmGames(JArray games, int startDay)
    {
        long from = new DateTimeOffset(2026, 11, startDay, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        long until = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        return CountMatchedGames(games, from, until);
    }

    internal static (int Games, int Wins) CountMatchedGames(JArray games, long from, long until)
    {
        var ids = new HashSet<long>();
        int wins = 0;
        foreach (var g in games.OfType<JObject>())
        {
            if (!long.TryParse(g["gameCreation"]?.ToString(), out var time) || time < from || time >= until
                || !long.TryParse(g["gameId"]?.ToString(), out var id) || id <= 0
                || g["gameType"]?.ToString() != "MATCHED_GAME"
                || g["queueId"]?.ToString() is not ("2400" or "450" or "420" or "430" or "440")
                || !int.TryParse(g["gameDuration"]?.ToString(), out int duration) || duration < 300
                || g["participants"] is not JArray { Count: 1 } players || players[0] is not JObject player
                || player["stats"] is not JObject stats || stats["gameEndedInEarlySurrender"]?.ToString() != "False"
                || stats["leaver"]?.ToString() == "True" || stats["win"]?.Type != JTokenType.Boolean || !ids.Add(id)) continue;
            if (stats.Value<bool>("win")) wins++;
        }
        return (ids.Count, wins);
    }

    private async Task AddPalmMatchHintsAsync(IReadOnlyList<Uri> urls, List<ClientRewardSourceStatus> sources, CancellationToken token)
    {
        const string cup = "https://lol.qq.com/act/a20261115champion/index.html";
        const string cheer = "https://lol.qq.com/act/a20261111support/index.html";
        bool showCup = urls.Any(u => u.GetLeftPart(UriPartial.Path) == cup);
        bool showCheer = urls.Any(u => u.GetLeftPart(UriPartial.Path) == cheer);
        if (!showCup && !showCheer) return;
        JArray? games = null;
        try
        {
            if (await ReadRewardJson("/lol-summoner/v1/current-summoner", token) is JObject me
                && me.Value<string>("puuid") is { Length: > 0 } id)
            {
                string path = $"/lol-match-history/v1/products/lol/{Uri.EscapeDataString(id)}/matches?begIndex=0&endIndex=20";
                games = (await ReadRewardJson(path, token))?.SelectToken("games.games") as JArray;
            }
        }
        catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException or ArgumentException or FormatException)
        { /* 战绩不可用时仍提供官方入口。 */ }
        token.ThrowIfCancellationRequested();
        const string check = "仅供估算，请在官方页核对绑定大区和领取记录。";
        if (showCup)
        {
            string progress = games == null ? "战绩不可用" : $"近期识别到 {CountPalmGames(games, 19).Games} 场";
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var recent = games == null ? 0 : CountMatchedGames(games, now - 604800000L, now).Wins;
            string inventory = "库存未确认";
            try
            {
                var icons = await ReadRewardJson("/lol-inventory/v2/inventory/SUMMONER_ICON", token);
                var emotes = await ReadRewardJson("/lol-inventory/v2/inventory/EMOTE", token);
                inventory = ChampionInventory(icons, emotes);
            }
            catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException or ArgumentException or FormatException)
            { /* 不能把库存查询失败解释为未拥有。 */ }
            token.ThrowIfCancellationRequested();
            string wins = games == null ? "战绩未确认" : $"近 7 天识别到 {recent} 胜";
            sources.Add(new("冠军纪念图标与表情", $"{wins}（本区需 1 胜）。{inventory}。是否可领以官方页为准。") { OfficialUrl = cup + "#icon" });
            sources.Add(new("BLG 夺冠庆典", $"{progress}；皮肤和图标各需 1 场，臻彩需 2 场。{check}") { OfficialUrl = cup });
        }
        if (showCheer)
        {
            string progress = games == null ? "战绩不可用" : $"近期识别到 {CountPalmGames(games, 9).Wins} 胜";
            sources.Add(new("BLG 决赛助威", $"{progress}；随机皮肤需 3 胜。{check}") { OfficialUrl = cheer });
        }
    }

    internal static string ChampionInventory(JToken? icons, JToken? emotes)
    {
        if (icons is not JArray { Count: > 0 } a || emotes is not JArray { Count: > 0 } b)
            return "库存未确认";
        var missing = new List<string>();
        // 16.24 本地 summoner-icons / summoner-emotes 目录中的纪念道具。
        foreach (var (items, id, name) in new[] { (a, 7356, "总决赛图标"), (b, 5237, "总决赛表情"),
            (a, 7124, "先锋赛图标"), (b, 5071, "先锋赛表情") })
        {
            if (!items.OfType<JObject>().Any(i => i["itemId"]?.Type == JTokenType.Integer && i["ownershipType"] != null))
                return "库存未确认";
            if (!items.OfType<JObject>().Any(i => i["itemId"]?.ToString() == id.ToString() && i["ownershipType"]?.ToString() == "OWNED"))
                missing.Add(name);
        }
        return missing.Count == 0 ? "四件均已拥有" : "库存未见：" + string.Join("、", missing);
    }

    private static string RewardState(string? state) => state switch
    { "Selected" => "已领取", "Unlocked" or "Unselected" => "已解锁", "Locked" => "未解锁", _ => "状态待确认" };

    private static string EventRewardPath(string id) => $"/lol-event-hub/v1/events/{Uri.EscapeDataString(id)}/reward-track";

    private static JToken? ParseRewardJson(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JToken.Parse(raw); } catch (JsonException) { return null; }
    }

    private async Task<JToken?> ReadRewardJson(string route, CancellationToken token) =>
        ParseRewardJson(await _lcu.GetStringAsync(route, token).ConfigureAwait(false));

    private async Task<ClientFeatureResult> ClaimEventRewardsAsync(string eventId, CancellationToken token)
    {
        var events = await ReadRewardJson("/lol-event-hub/v1/events", token) as JArray;
        if (events?.OfType<JObject>().Any(e => e.Value<string>("eventId") == eventId) != true)
            return ClientFeatureResult.Failure("战令已变化，请重新扫描");
        string root = EventRewardPath(eventId);
        var before = await ReadRewardJson(root + "/unclaimed-rewards", token) as JObject;
        if (before?.Value<int?>("rewardsCount") is not > 0)
            return ClientFeatureResult.Failure("未确认该战令有可领取奖励，请重新扫描");
        if (!await _lcu.PostAsync(root + "/claim-all", "{}", token).ConfigureAwait(false))
            return ClientFeatureResult.Failure("客户端未接受战令领取请求");
        var after = await ReadRewardJson(root + "/unclaimed-rewards", token) as JObject;
        return ClientFeatureResult.Success(after?.Value<int?>("rewardsCount") == 0
            ? "已核对战令奖励领取完成；自选奖励请在待选奖励中选择"
            : "战令领取请求已提交，最终状态未确认，请重新扫描");
    }

    private sealed record MallSession(string Cookie, string Uin, int Area, string Platform, string Csrf, bool HasSkey);

    private sealed class SessionUnavailableException(string message) : InvalidOperationException(message);
    private sealed class RegionUnavailableException() : InvalidOperationException("未识别当前区服，请进入国服大厅后重试");

    /// <summary>
    /// 从 LCU 登录会话的 idToken 读取 QQ 号与区服（lol[0].ptrid / lol[0].cpid）。
    /// 选人、对局期间 RPCS 偶发握手超时，商城与魄罗都会跟着失败；这份登录态由客户端直接给出，不依赖 RPCS。
    /// </summary>
    private async Task<TencentClientIdentity?> TryReadLcuIdentityAsync(CancellationToken token)
    {
        if (await ReadRewardJson("/lol-login/v1/session", token) is not JObject session
            || session.Value<string>("state") != "SUCCEEDED") return null;
        string? idToken = session.Value<string>("idToken");
        if (string.IsNullOrEmpty(idToken)) return null;
        try
        {
            string[] parts = idToken.Split('.');
            if (parts.Length < 2) return null;
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload += new string('=', (4 - payload.Length % 4) % 4);
            var claims = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            var claim = (claims["lol"] as JArray)?.OfType<JObject>().FirstOrDefault();
            string? qq = claim?.Value<string>("ptrid");
            int zone = ZoneOf(claim?.Value<string>("cpid"));
            if (qq is not { Length: > 0 } || !qq.All(char.IsAsciiDigit) || zone == 0) return null;
            return new TencentClientIdentity("1", qq.TrimStart('0'), zone);
        }
        catch (Exception error) when (error is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>平台标识到腾讯 zone：HN1=257、WT1=258…，与 RPCS 身份返回的 zone 一致。</summary>
    private static int ZoneOf(string? platform)
    {
        if (platform is null) return 0;
        if (platform is "EDU1") return 65539;
        if (platform is "BGP1") return 261;
        if (platform is "BGP2") return 517;
        if (platform.Length <= 2
            || !int.TryParse(platform[2..], NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return 0;
        return platform[..2] switch { "HN" => number * 256 + 1, "WT" => number * 256 + 2, _ => 0 };
    }

    // 仅重试扫描前的只读会话获取，绝不重放签到、领取或兑换。
    private async Task<MallSession> GetScanSession(CancellationToken token)
    {
        try { return await GetMallSession(token).ConfigureAwait(false); }
        catch (SessionUnavailableException) when (!token.IsCancellationRequested)
        {
            await Task.Delay(350, token).ConfigureAwait(false);
            return await GetMallSession(token).ConfigureAwait(false);
        }
    }

    private async Task<(string Platform, int Area)> GetRewardRegion(CancellationToken token)
    {
        var authorization = await ReadRewardJson("/lol-rso-auth/v1/authorization", token) as JObject;
        string? platform = authorization?.Value<string>("currentPlatformId");
        // 腾讯官网 lol_zone_area.js 的 areaid；未知或测试区不猜测、不向其它区提交。
        int area = platform switch
        {
            "HN1" => 1,
            "HN2" => 3,
            "HN3" => 4,
            "HN4" => 5,
            "HN5" => 7,
            "HN6" => 8,
            "HN7" => 10,
            "HN8" => 11,
            "HN9" => 13,
            "HN10" => 14,
            "HN11" => 15,
            "HN12" => 17,
            "HN13" => 18,
            "HN14" => 19,
            "HN15" => 22,
            "HN16" => 23,
            "HN17" => 24,
            "HN18" => 25,
            "HN19" => 27,
            "WT1" => 2,
            "WT2" => 6,
            "WT3" => 9,
            "WT4" => 12,
            "WT5" => 16,
            "WT6" => 20,
            "WT7" => 26,
            "EDU1" => 21,
            "BGP1" => 30,
            "BGP2" => 31,
            _ => 0
        };
        if (area == 0) throw new RegionUnavailableException();
        return (platform!, area);
    }

    private async Task<MallSession> GetMallSession(CancellationToken token)
    {
        var (platform, area) = await GetRewardRegion(token).ConfigureAwait(false);
        var relay = await ReadRewardJson("/lol-tencent-cookie-relay/v1/tft-cookies", token) as JObject;
        // 旧版 relay 直接给商城 Cookie；16.24 起只给 lol.qq.com 的开放令牌，商城接口同样接受。
        var mall = relay?["https://apps.game.qq.com"] as JObject;
        string? uin = mall?.Value<string>("uin"), key = mall?.Value<string>("skey");
        if (SafeCookieValue(uin) && SafeCookieValue(key))
            return new($"uin={uin}; skey={key}", uin!.TrimStart('o', '0'), area, platform, key!, HasSkey: true);
        var oauth = relay?["https://lol.qq.com"] as JObject;
        string? access = oauth?.Value<string>("access_token"), openId = oauth?.Value<string>("openid");
        string? appId = oauth?.Value<string>("appid"), accountType = oauth?.Value<string>("acctype") ?? "qc";
        if (!SafeCookieValue(access) || !SafeCookieValue(openId) || !SafeCookieValue(appId) || !SafeCookieValue(accountType))
            throw new SessionUnavailableException("客户端未提供完整的商城登录信息，请回到大厅后重新扫描");
        // 商城 roleid 必须是 QQ 号：优先用 LCU 登录 idToken（不依赖 RPCS），RPCS 只在拿不到时兜底。
        TencentClientIdentity? identity = await TryReadLcuIdentityAsync(token).ConfigureAwait(false);
        if (identity is null)
        {
            try { identity = await _poroRpc.GetIdentityAsync(token).ConfigureAwait(false); }
            catch (Exception e) when (!token.IsCancellationRequested && e is InvalidOperationException
                or System.Net.WebSockets.WebSocketException or HttpRequestException or OperationCanceledException)
            { throw new SessionUnavailableException("客户端账号服务（RPCS）未就绪，请稍后重新扫描"); }
        }
        if (identity.AccountType != "1" || identity.Uin.Length == 0)
            throw new SessionUnavailableException("未确认当前登录的 QQ 账号");
        string cookie = $"access_token={access}; openid={openId}; appid={appId}; acctype={accountType}";
        return new(cookie, identity.Uin, area, platform, access!, HasSkey: false);
    }

    /// <summary>Cookie 值只允许可见的单值字符，拼接时不会引入额外字段。</summary>
    private static bool SafeCookieValue(string? value) => value is { Length: > 0 and <= 512 }
        && value.All(c => !char.IsControl(c) && c is not (';' or ' ' or ','));

    /// <summary>官方 g_tk/p_tk 算法：对 skey（令牌登录时为 access_token）做 DJB 散列。</summary>
    private static string MallCsrf(MallSession session) => TencentDjb(session.Csrf);

    private static string TencentDjb(string value)
    {
        uint hash = 5381;
        foreach (char ch in value) hash = unchecked(hash * 33 + ch);
        return (hash & 0x7fffffff).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<JObject> MallRequest(MallSession session, Dictionary<string, string> fields, CancellationToken token)
    {
        fields["_app_id"] = "1006"; fields["_biz_code"] = "lol";
        fields["areaid"] = session.Area.ToString(System.Globalization.CultureInfo.InvariantCulture);
        fields["roleid"] = session.Uin;
        string query = string.Join("&", fields.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        using var request = new HttpRequestMessage(HttpMethod.Get, MallApi + "?" + query);
        request.Headers.TryAddWithoutValidation("Cookie", session.Cookie);
        request.Headers.Referrer = new Uri("https://lol.qq.com/act/mall/index-list.html");
        using var response = await _rewardHttp.SendAsync(request, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("商城接口暂不可用");
        return JObject.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
    }

    private async Task<int> GetDailyRemaining(MallSession session, CancellationToken token)
    {
        var data = await MallRequest(session, new()
        {
            ["_service"] = "goods.hs.items",
            ["_act_id"] = "22565",
            ["propid"] = DailyGoodsId,
            ["fields"] = "userLeft",
            ["set"] = "2"
        }, token).ConfigureAwait(false);
        if (data["result"]?.ToString() != "0" || !int.TryParse(data.SelectToken("data.goods[0].userLeft")?.ToString(), out int count) || count < 0)
            throw new InvalidOperationException("未取得每日免费次数");
        return count;
    }

    private async Task<ClientFeatureResult> ClaimDailyEssenceAsync(CancellationToken token)
    {
        try
        {
            var session = await GetMallSession(token).ConfigureAwait(false);
            if (await GetDailyRemaining(session, token).ConfigureAwait(false) <= 0)
                return ClientFeatureResult.Failure("今日免费箱已无领取次数");
            var resource = await MallRequest(session, new() { ["_service"] = "goods.hs.res", ["_act_id"] = "22565", ["set"] = "2" }, token).ConfigureAwait(false);
            string? md5 = resource.SelectToken("data.sfileMD5")?.ToString();
            if (string.IsNullOrWhiteSpace(md5)) return ClientFeatureResult.Failure("商城道具版本未确认，请重新扫描后重试");
            if (session != await GetMallSession(token).ConfigureAwait(false))
                return ClientFeatureResult.Failure("客户端账号或区服已变化，请重新扫描");
            var result = await MallRequest(session, new()
            {
                ["_service"] = "buy.plug.svr.sysc_ext",
                ["paytype"] = "8",
                ["iActionId"] = "22565",
                ["propid"] = DailyGoodsId,
                ["buyNum"] = "1",
                ["_plug_id"] = "72007",
                ["appext"] = JsonConvert.SerializeObject(new { sfileMD5 = md5, user_price = 0 })
            }, token).ConfigureAwait(false);
            if (result["ret"]?.ToString() != "0") return ClientFeatureResult.Failure("商城未确认免费箱领取成功，请在客户端核对后重试");
            int remaining = await GetDailyRemaining(session, token).ConfigureAwait(false);
            return ClientFeatureResult.Success(remaining == 0 ? "已核对商城每日精粹箱领取完成" : "免费箱请求已提交，剩余次数尚未更新，请重新扫描");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException or FormatException or ArgumentException or OverflowException)
        { return ClientFeatureResult.Failure("商城领取结果未确认，请先在客户端核对，避免重复提交"); }
    }
}
