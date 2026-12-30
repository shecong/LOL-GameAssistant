using System.Net.Http;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 客户端重启策略：只在 <c>None</c> / <c>Lobby</c> / <c>EndOfGame</c> 相位、游戏未运行、客户端确实在跑时才
/// <c>POST /riotclient/kill-and-restart-ux</c>。对齐 Rose 的 <c>pengu_loader.restart_client</c>：
/// 选人和对局中一律延后，游戏进程在跑时连 LCU 都不碰。
/// </summary>
internal static class ClientRestartPolicy
{
    internal static async Task<bool> RestartWhenSafeAsync(ILcuRequestSender lcu, Func<bool> gameRunning)
    {
        try
        {
            // 保留既有自动加载流程对旧版空阶段响应的处理。
            return await RequestAsync(lcu, gameRunning, IsClientRunning, CancellationToken.None,
                requireKnownPhase: false).ConfigureAwait(false) == ClientRestartResult.Requested;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static async Task<ClientRestartResult> RequestAsync(ILcuRequestSender lcu,
        Func<bool> gameRunning, Func<bool> clientRunning, CancellationToken token, bool requireKnownPhase = true)
    {
        token.ThrowIfCancellationRequested();
        if (gameRunning()) return ClientRestartResult.Busy;
        if (!clientRunning()) return ClientRestartResult.NotRunning;
        string? phase = await lcu.GetStringAsync("/lol-gameflow/v1/gameflow-phase", token).ConfigureAwait(false);
        string value = (phase ?? "").Trim().Trim('"');
        if (requireKnownPhase && value is "" or "null" or "Closed") return ClientRestartResult.PhaseUnavailable;
        if (value.Length > 0 && value is not ("None" or "Lobby" or "EndOfGame")) return ClientRestartResult.Busy;

        // 查询期间可能进入游戏或关闭了设置页。只发一次请求，断连时不能重试。
        token.ThrowIfCancellationRequested();
        if (gameRunning()) return ClientRestartResult.Busy;
        if (!clientRunning()) return ClientRestartResult.NotRunning;
        return await lcu.PostAsync("/riotclient/kill-and-restart-ux", "{}", token).ConfigureAwait(false)
            ? ClientRestartResult.Requested : ClientRestartResult.Unconfirmed;
    }

    internal static bool IsClientRunning()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("LeagueClientUx");
            try { return processes.Length != 0; } finally { foreach (var process in processes) process.Dispose(); }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
