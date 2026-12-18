using System.Globalization;
using System.Text.Json;
using LOL_GameAssistant.Application.TeamUp;
using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Infrastructure.WeGame;
using LOL_GameAssistant.LoLApi;

namespace LOL_GameAssistant.Infrastructure.TeamUp;

/// <summary>人才市场默认实现：HTTP 取列表 + 本地解密 + LCU 进房。</summary>
public sealed class TeamUpService : ITeamUpService
{
    private readonly WeGameCookieProvider _provider;
    private int _area = 1;

    public TeamUpService(Func<WeGameCookie?, CancellationToken, Task<bool>>? validator = null)
    {
        _provider = new WeGameCookieProvider(validator ?? ValidateCookieAsync);
    }

    public bool IsConnected => _provider.Cookie != null;

    public string CookieSource => _provider.SourceText;

    public string LastStatus { get; private set; } = "未连接";

    public async Task<bool> ConnectAsync(
        string? manualCookie, bool allowScan, int area, CancellationToken cancellationToken = default)
    {
        _area = area <= 0 ? 1 : area;

        if (!string.IsNullOrWhiteSpace(manualCookie))
        {
            if (!_provider.AcceptManual(manualCookie))
            {
                LastStatus = "粘贴的内容不完整：需要 tgp_id 与 146 位 tgp_biz_ticket";
                return false;
            }
            bool ok = await _provider.RevalidateAsync(cancellationToken).ConfigureAwait(false);
            LastStatus = ok
                ? $"已连接（手动粘贴，大区 {_area}，{_provider.FreshnessText}）"
                : "粘贴的凭据已失效，请重新从 WeGame 页面复制";
            return ok;
        }

        WeGameCookie? cookie = await _provider.AcquireAsync(allowScan, cancellationToken).ConfigureAwait(false);
        if (cookie is null)
        {
            LastStatus = allowScan
                ? "没有可用凭据：先在 WeGame 打开一次人才市场，或直接粘贴 cookie"
                : "没有可用凭据，请粘贴 cookie";
            return false;
        }

        LastStatus = $"已连接（{_provider.SourceText}，大区 {_area}，{_provider.FreshnessText}）";
        return true;
    }

    public async Task<IReadOnlyList<TeamUpRoom>> GetRoomsAsync(
        string? keyword, CancellationToken cancellationToken = default)
    {
        WeGameCookie? cookie = _provider.Cookie;
        if (cookie is null || !cookie.IsUsable)
        {
            LastStatus = "未连接";
            return [];
        }

        TeamUpApiClient client = TeamUpApiClient.Create(cookie, _area);
        try
        {
            IReadOnlyList<TeamUpRoom> rooms = string.IsNullOrWhiteSpace(keyword)
                ? (await client.GetRoomListAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Rooms
                : await client.SearchRoomAsync(keyword.Trim(), cancellationToken).ConfigureAwait(false);

            LastStatus = $"已刷新：{rooms.Count} 个房间（{DateTime.Now:HH:mm:ss}，{_provider.FreshnessText}）";
            return rooms;
        }
        catch (TeamUpApiException ex) when (ex.IsAuthExpired)
        {
            LastStatus = "凭据已过期，请重新获取";
            _provider.Clear();
            return [];
        }
        catch (TeamUpApiException ex)
        {
            LastStatus = ex.Message;
            return [];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            LastStatus = "网络异常：" + ex.Message;
            return [];
        }
    }

    public async Task<TeamUpJoinResult> JoinAsync(TeamUpRoom room, CancellationToken cancellationToken = default)
    {
        if (room is null) return new TeamUpJoinResult(false, "", "房间为空");

        if (!TeamUpCrypto.TryDecryptPartyId(room.RoomId, room.HostRoleId, out string partyId, out string usedKey))
        {
            LastStatus = $"解不开 room_id（host roleid={room.HostRoleId}）";
            return new TeamUpJoinResult(false, "", LastStatus);
        }

        try
        {
            await Game_Api.JoinPartyAsync(partyId, cancellationToken).ConfigureAwait(false);
            LastStatus = $"已进房：{room.Title}";
            return new TeamUpJoinResult(true, partyId, $"已加入「{room.Title}」");
        }
        catch (Exception ex)
        {
            LastStatus = "进房失败：" + ex.Message;
            return new TeamUpJoinResult(false, partyId,
                $"进房失败（party_id={partyId}，key={usedKey}）：{ex.Message}");
        }
    }

    public async Task<TeamUpCreateRoomResult> CreateRoomAsync(
        TeamUpCreateRoomRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RoomName))
            return FailCreate("请输入房间名称");
        string roomName = request.RoomName.Trim();
        if (roomName.Length > 30) roomName = roomName[..30];
        if (request.Mode <= 0) return FailCreate("请选择游戏模式");

        WeGameCookie? cookie = _provider.Cookie;
        if (cookie is null || !cookie.IsUsable) return FailCreate("未连接");
        TeamUpApiClient client = TeamUpApiClient.Create(cookie, _area);
        try
        {
            TeamUpRoom? self = await client.GetSelfRoomAsync(cancellationToken).ConfigureAwait(false);
            if (self is not null) return FailCreate("当前已在招募小队中，请先退出后再创建");

            await client.CheckRoomAsync(roomName, cancellationToken).ConfigureAwait(false);

            // Pallas 的顺序：先 LCU 建房（产生 party_id），再 TeamUp/CreateRoom 登记。
            string lobbyJson = await Game_Api.CreateTeamUpLobbyAsync(request.Mode, cancellationToken).ConfigureAwait(false);
            string partyId = ExtractPartyId(lobbyJson);
            if (!Guid.TryParse(partyId, out _))
                return FailCreate("游戏大厅已创建，但未返回有效的队伍 partyId");

            long hostId = await Game_Api.GetCurrentSummonerIdAsync(cancellationToken).ConfigureAwait(false);
            if (hostId <= 0) return FailCreate("未获取到当前召唤师 ID，请确认已登录英雄联盟客户端");

            var roomInfo = new Dictionary<string, object?>
            {
                ["mode"] = request.Mode,
                ["room_name"] = roomName,
                ["max_val"] = request.MaxRank,
                ["min_val"] = request.MinRank,
                ["owner"] = hostId.ToString(CultureInfo.InvariantCulture),
                ["room_id"] = TeamUpCrypto.EncryptPartyId(partyId, hostId),
            };
            JsonElement root = await client.CreateRoomAsync(_area, roomInfo, cancellationToken).ConfigureAwait(false);
            TeamUpRoom? created = root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("room", out JsonElement roomElement)
                ? TeamUpRoomParser.Parse(roomElement) : null;

            // 服务端建好后列表/自房索引有约 3 秒延迟，和 WeGame 前端一样轮询 GetSelfRoom。
            for (int attempt = 0; created is null && attempt < 6; attempt++)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                try
                {
                    created = await client.GetSelfRoomAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (TeamUpApiException)
                {
                    break;
                }
            }

            LastStatus = created is not null
                ? $"已创建房间「{created.Title}」"
                : $"已创建房间「{roomName}」，列表稍后刷新";
            return new TeamUpCreateRoomResult(true, created, LastStatus);
        }
        catch (TeamUpApiException ex) when (ex.IsAuthExpired)
        {
            _provider.Clear();
            LastStatus = "凭据已过期，请重新获取";
            return new TeamUpCreateRoomResult(false, null, LastStatus);
        }
        catch (TeamUpApiException ex)
        {
            LastStatus = ex.Message;
            return new TeamUpCreateRoomResult(false, null, LastStatus);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or ArgumentException or JsonException)
        {
            LastStatus = ex is TaskCanceledException
                ? "创建房间超时，请检查游戏客户端状态后重试"
                : "创建房间失败：" + ex.Message;
            return new TeamUpCreateRoomResult(false, null, LastStatus);
        }
    }

    private TeamUpCreateRoomResult FailCreate(string message)
    {
        LastStatus = message;
        return new TeamUpCreateRoomResult(false, null, message);
    }

    private static string ExtractPartyId(string lobbyJson)
    {
        if (string.IsNullOrWhiteSpace(lobbyJson)) return "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(lobbyJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("partyId", out JsonElement party) &&
                   party.ValueKind == JsonValueKind.String
                ? party.GetString() ?? ""
                : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    public void Disconnect()
    {
        _provider.Clear();
        LastStatus = "未连接";
    }

    private async Task<bool> ValidateCookieAsync(WeGameCookie? cookie, CancellationToken cancellationToken)
    {
        if (cookie is null || !cookie.IsUsable) return false;
        try
        {
            TeamUpApiClient client = TeamUpApiClient.Create(cookie, _area);
            return await client.TryPingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
