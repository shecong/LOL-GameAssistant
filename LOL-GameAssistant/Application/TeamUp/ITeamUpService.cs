using LOL_GameAssistant.Domain.TeamUp;

namespace LOL_GameAssistant.Application.TeamUp;

/// <summary>进房结果。</summary>
public sealed record TeamUpJoinResult(bool Ok, string PartyId, string Message);

/// <summary>创建人才市场房间的参数（段位为 TeamUpRank 编码值，0 = 不限）。</summary>
public sealed record TeamUpCreateRoomRequest(string RoomName, int Mode, int MinRank, int MaxRank);

/// <summary>创建房间结果；成功时 Room 可能因服务端索引延迟为 null。</summary>
public sealed record TeamUpCreateRoomResult(bool Ok, TeamUpRoom? Room, string Message);

/// <summary>人才市场服务：连凭据、拉列表、解 room_id、进房。</summary>
public interface ITeamUpService
{
    bool IsConnected { get; }

    string CookieSource { get; }

    string LastStatus { get; }

    /// <summary>
    /// 连接。manualCookie 非空则优先使用；否则走「缓存 → 内存扫描」。
    /// 返回是否拿到了可用凭据。
    /// </summary>
    Task<bool> ConnectAsync(string? manualCookie, bool allowScan, int area, CancellationToken cancellationToken = default);

    /// <summary>拉房间列表；keyword 非空时走搜索接口。</summary>
    Task<IReadOnlyList<TeamUpRoom>> GetRoomsAsync(string? keyword, CancellationToken cancellationToken = default);

    /// <summary>进房：先用房主 roleid 解出 party_id，再交给 LCU。</summary>
    Task<TeamUpJoinResult> JoinAsync(TeamUpRoom room, CancellationToken cancellationToken = default);

    /// <summary>校验房名、用 LCU 创建大厅，再向人才市场登记房间。</summary>
    Task<TeamUpCreateRoomResult> CreateRoomAsync(TeamUpCreateRoomRequest request, CancellationToken cancellationToken = default);

    /// <summary>清掉本地凭据。</summary>
    void Disconnect();
}
