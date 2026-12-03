using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Infrastructure.WeGame;

namespace LOL_GameAssistant.Application.TeamUp;

/// <summary>进房结果。</summary>
public sealed record TeamUpJoinResult(bool Ok, string PartyId, string Message);

/// <summary>人才市场服务：连凭据、拉列表、解 room_id、进房。</summary>
public interface ITeamUpService
{
    WeGameCookie? Cookie { get; }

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

    /// <summary>清掉本地凭据。</summary>
    void Disconnect();
}
