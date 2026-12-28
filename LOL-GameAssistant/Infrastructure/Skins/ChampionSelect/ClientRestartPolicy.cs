using System.Net.Http;
using LOL_GameAssistant.Application.LeagueClient;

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
            if (gameRunning()) return false;
            if (!IsClientRunning()) return false;
            string? phase = await lcu.GetStringAsync("/lol-gameflow/v1/gameflow-phase").ConfigureAwait(false);
            string value = (phase ?? "").Trim().Trim('"');
            if (value.Length > 0 && value is not ("None" or "Lobby" or "EndOfGame")) return false;
            return await lcu.PostAsync("/riotclient/kill-and-restart-ux", "{}").ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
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
