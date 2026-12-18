using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LOL_GameAssistant.Domain.TeamUp;

namespace LOL_GameAssistant.Infrastructure.WeGame;

/// <summary>人才市场接口错误（带服务端 error_code）。</summary>
public sealed class TeamUpApiException : Exception
{
    public TeamUpApiException(int errorCode, string message)
        : base($"[{errorCode}] {(string.IsNullOrWhiteSpace(message) ? Describe(errorCode) : message)}")
    {
        ErrorCode = errorCode;
        ServerMessage = message;
    }

    public int ErrorCode { get; }

    public string ServerMessage { get; }

    /// <summary>需要退避（触发人机校验）。</summary>
    public bool IsRateLimited => ErrorCode == 8000022;

    /// <summary>登录态失效，需要重新取 cookie。</summary>
    public bool IsAuthExpired => ErrorCode is 8000102 or 8025004;

    public static string Describe(int code) => code switch
    {
        0 => "成功",
        8000022 => "触发人机校验，请稍后重试",
        8000101 => "未选定大区",
        8000102 => "未登录或登录态失效",
        8000119 => "请求体格式非法",
        8025004 => "登录信息过期，请重新获取 WeGame 凭据",
        8256200 => "邀请码不存在",
        8256201 => "房间已开启或已解散",
        8256202 => "建房门槛不足：需等级 ≥31 或近一月 ≥5 场对局",
        _ => $"未知错误 {code}",
    };
}

/// <summary>GetRoomList / SearchRoom 的返回。</summary>
public sealed record TeamUpListPage(IReadOnlyList<TeamUpRoom> Rooms, int Total);

/// <summary>
/// WeGame 人才市场 HTTP 客户端。
///
/// 接口全部是 <c>POST https://www.wegame.com.cn/api/v1/wegame.pallas.game.TeamUp/&lt;Method&gt;</c>，
/// 无签名、无时间戳，鉴权只需要 <see cref="WeGameCookie"/> 里的 tgp_id + tgp_biz_ticket。
/// </summary>
public sealed class TeamUpApiClient
{
    private const string BaseUrl = "https://www.wegame.com.cn/api/v1/wegame.pallas.game.TeamUp/";
    private const string Origin = "https://www.wegame.com.cn";
    private const string Referer = "https://www.wegame.com.cn/helper/lol/index.html";
    private const string Caller = "wegame.pallas.game.TeamUp";
    private const string AppId = "lol";
    private const string FromSrc = "lol_team_up";

    private static readonly HttpClient SharedClient = CreateSharedClient();

    private readonly HttpClient _http;
    private readonly WeGameCookie _cookie;

    public TeamUpApiClient(HttpClient http, WeGameCookie cookie, int area = 1)
    {
        _http = http;
        _cookie = cookie;
        Area = area;
    }

    public int Area { get; }

    public WeGameCookie Cookie => _cookie;

    public static TeamUpApiClient Create(WeGameCookie cookie, int area = 1) => new(SharedClient, cookie, area);

    /// <summary>房间列表。filters 传空即全量。</summary>
    public async Task<TeamUpListPage> GetRoomListAsync(
        IReadOnlyList<TeamUpFilter>? filters = null, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object?> body = BaseBody();
        body["filters"] = SerializeFilters(filters);
        JsonElement root = await PostAsync("GetRoomList", body, cancellationToken).ConfigureAwait(false);
        return new TeamUpListPage(
            TeamUpRoomParser.ParseList(root),
            root.TryGetProperty("total", out JsonElement t) && t.TryGetInt32(out int total) ? total : 0);
    }

    /// <summary>按房名搜索。</summary>
    public async Task<IReadOnlyList<TeamUpRoom>> SearchRoomAsync(
        string keyword, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object?> body = BaseBody();
        body["room_info"] = new Dictionary<string, object?> { ["room_name"] = keyword ?? "" };
        JsonElement root = await PostAsync("SearchRoom", body, cancellationToken).ConfigureAwait(false);
        return TeamUpRoomParser.ParseList(root);
    }

    /// <summary>自己所在的小队。</summary>
    public async Task<TeamUpRoom?> GetSelfRoomAsync(CancellationToken cancellationToken = default)
    {
        JsonElement root = await PostAsync("GetSelfRoom", BaseBody(), cancellationToken).ConfigureAwait(false);
        if (!root.TryGetProperty("room", out JsonElement room)) return null;
        return TeamUpRoomParser.Parse(room);
    }

    /// <summary>用户信息与偏好（含封禁状态）。</summary>
    public async Task<JsonElement> GetUserInfoAsync(CancellationToken cancellationToken = default)
    {
        JsonElement root = await PostAsync("GetUserInfo", BaseBody(), cancellationToken).ConfigureAwait(false);
        return root.TryGetProperty("user", out JsonElement user) ? user : default;
    }

    /// <summary>用邀请码解析房间（只解析，不进房）。</summary>
    public async Task<TeamUpRoom?> GetCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object?> body = BaseBody();
        body["code"] = code ?? "";
        JsonElement root = await PostAsync("GetCode", body, cancellationToken).ConfigureAwait(false);
        return root.TryGetProperty("room", out JsonElement room) ? TeamUpRoomParser.Parse(room) : null;
    }

    /// <summary>给自己的房间生成邀请码。</summary>
    public async Task<string> GenerateCodeAsync(string roomId, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object?> body = BaseBody();
        body["room_id"] = roomId ?? "";
        JsonElement root = await PostAsync("GenerateCode", body, cancellationToken).ConfigureAwait(false);
        return TeamUpRoomParser.Str(root, "code");
    }

    /// <summary>改房名 / 段位区间 / 隐私。</summary>
    public async Task ModifyRoomAsync(
        string roomId, IReadOnlyDictionary<string, object?> fields, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object?> body = BaseBody();
        body["room_id"] = roomId ?? "";
        body["fields"] = fields;
        await PostAsync("ModifyRoom", body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>建房前校验房名与门槛。</summary>
    public async Task CheckRoomAsync(string roomName, CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["app_id"] = AppId,
            ["room_name"] = roomName ?? "",
            ["from_src"] = FromSrc,
        };
        await PostAsync("CheckRoom", body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 登记人才市场房间：Pallas 先通过 LCU 创建 party，再把 room_info（含房主 roleid、
    /// 用 roleid 加密 party_id 得到的 room_id）提交到 TeamUp/CreateRoom。
    /// </summary>
    public async Task<JsonElement> CreateRoomAsync(
        int area, IReadOnlyDictionary<string, object?> roomInfo, CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["room"] = new Dictionary<string, object?> { ["room_info"] = roomInfo },
            ["area"] = area > 0 ? area : Area,
            ["app_id"] = AppId,
            ["from_src"] = "wegame_client",
        };
        return await PostAsync("CreateRoom", body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>进房失败打点（对应前端 Report）。</summary>
    public async Task ReportJoinFailureAsync(
        string roomId, long roomOwner, int errorCode, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object?> body = BaseBody();
        body["room_id"] = roomId ?? "";
        body["room_owner"] = roomOwner;
        body["error_code"] = errorCode;
        await PostAsync("Report", body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>探活：能拿到房间列表就说明凭据仍然有效。</summary>
    public async Task<bool> TryPingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await GetRoomListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TeamUpApiException ex) when (ex.IsAuthExpired)
        {
            return false;
        }
    }

    private Dictionary<string, object?> BaseBody()
    {
        var body = new Dictionary<string, object?>
        {
            ["app_id"] = AppId,
            ["from_src"] = FromSrc,
        };
        if (Area > 0) body["area"] = Area;
        return body;
    }

    private static List<Dictionary<string, object?>> SerializeFilters(IReadOnlyList<TeamUpFilter>? filters)
    {
        var list = new List<Dictionary<string, object?>>();
        if (filters == null) return list;
        foreach (TeamUpFilter f in filters)
        {
            list.Add(new Dictionary<string, object?>
            {
                ["key"] = f.Key,
                ["operator"] = f.Operator,
                ["value"] = f.Value,
            });
        }
        return list;
    }

    private async Task<JsonElement> PostAsync(
        string method, Dictionary<string, object?> body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string json = JsonSerializer.Serialize(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + method)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Cookie", _cookie.ToHeader());
        request.Headers.TryAddWithoutValidation("trpc-caller", Caller);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("Referer", Referer);

        using HttpResponseMessage response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new TeamUpApiException(-1, $"接口返回不是 JSON（HTTP {(int)response.StatusCode}）");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            int code = 0;
            string message = "";
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("result", out JsonElement result) &&
                result.ValueKind == JsonValueKind.Object)
            {
                if (result.TryGetProperty("error_code", out JsonElement ec) && ec.TryGetInt32(out int parsed))
                    code = parsed;
                message = TeamUpRoomParser.Str(result, "error_message");
            }
            if (code != 0) throw new TeamUpApiException(code, message);
            return root.Clone();
        }
    }

    private static HttpClient CreateSharedClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }
}
