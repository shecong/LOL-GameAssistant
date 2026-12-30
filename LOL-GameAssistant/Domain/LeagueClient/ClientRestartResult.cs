namespace LOL_GameAssistant.Domain.LeagueClient;

/// <summary>客户端接受重启请求后会短暂断开，不能据此判断重启已经完成。</summary>
internal enum ClientRestartResult
{
    Unconfirmed,
    Requested,
    NotRunning,
    PhaseUnavailable,
    Busy
}
