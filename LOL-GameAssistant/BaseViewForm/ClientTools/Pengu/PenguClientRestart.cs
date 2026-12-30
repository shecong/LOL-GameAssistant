using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal static class PenguClientRestart
{
    // 设置页和下载中心可同时打开。LCU 刚接受请求时，旧客户端可能仍短暂可见。
    private static int _requesting;
    private static long _retryAfter;

    internal static AntdUI.Button CreateButton(Action<string, bool> report,
        Func<CancellationToken, Task<ClientRestartResult>>? request = null)
    {
        request ??= AppCompositionRoot.RequestPenguRestartAsync;
        var button = new AntdUI.Button
        {
            Name = "penguRestartClient", Text = "快速重启客户端", IconSvg = "ReloadOutlined",
            AutoSize = true, Height = 32, Margin = new Padding(4), Padding = new Padding(9, 2, 9, 2)
        };
        var lifetime = new UiRequestScope();
        button.Disposed += (_, _) => lifetime.Dispose();
        button.Click += async (_, _) =>
        {
            if (!button.Enabled || button.Loading || lifetime.Token.IsCancellationRequested) return;
            if (Environment.TickCount64 < Interlocked.Read(ref _retryAfter) ||
                Interlocked.CompareExchange(ref _requesting, 1, 0) != 0)
            {
                report(UiLanguage.T("正在处理重启请求，请稍候。"), false);
                return;
            }

            ClientRestartResult result = ClientRestartResult.Unconfirmed;
            try
            {
                button.Loading = true;
                button.Enabled = false;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                result = await Task.Run(() => request(timeout.Token), timeout.Token);
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                RuntimeDiagnostics.Report("Pengu", "快速重启未确认", error.GetType().Name);
            }
            finally
            {
                if (result is ClientRestartResult.Requested or ClientRestartResult.Unconfirmed)
                    Interlocked.Exchange(ref _retryAfter, Environment.TickCount64 + 5000);
                Interlocked.Exchange(ref _requesting, 0);
                if (!button.IsDisposed)
                {
                    button.Loading = false;
                    button.Enabled = true;
                }
            }
            if (button.IsDisposed) return;
            string message = result switch
            {
                ClientRestartResult.Requested => "已发送快速重启请求，请等待 LOL 客户端重新连接。",
                ClientRestartResult.NotRunning => "LOL 客户端未启动，请先打开客户端。",
                ClientRestartResult.PhaseUnavailable => "暂时无法确认客户端状态，请连接后重试。",
                ClientRestartResult.Busy => "当前阶段不能重启，请结束匹配或对局后再试。",
                _ => "未收到重启确认，请先查看 LOL 客户端是否已重新启动。"
            };
            report(UiLanguage.T(message), result == ClientRestartResult.Requested);
        };
        return button;
    }
}
