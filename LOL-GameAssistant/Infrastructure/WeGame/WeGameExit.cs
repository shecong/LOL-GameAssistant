using System.ComponentModel;
using System.Diagnostics;

namespace LOL_GameAssistant.Infrastructure.WeGame;

internal static class WeGameExit
{
    internal static Task<bool> CloseAsync() => Task.Run(Close);

    private static bool Close()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName("WeGame");
        }
        catch (Win32Exception)
        {
            return false;
        }

        using Process current = Process.GetCurrentProcess();
        int sessionId = current.SessionId;
        bool closed = true;
        foreach (Process process in processes)
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != sessionId || process.HasExited) continue;
                    if (process.CloseMainWindow() && process.WaitForExit(2000)) continue;
                    if (process.HasExited) continue;

                    // 关闭按钮可能只收进托盘。只退出 WeGame 主进程，不结束进程树。
                    process.Kill();
                    if (!process.WaitForExit(1000)) closed = false;
                }
                catch (InvalidOperationException)
                {
                    // 进程可能在请求关闭前已经退出。
                }
                catch (Win32Exception)
                {
                    closed = false;
                }
            }
        }
        return closed;
    }
}

