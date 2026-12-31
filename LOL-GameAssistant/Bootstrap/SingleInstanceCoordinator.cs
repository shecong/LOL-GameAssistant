using System.Diagnostics;
using System.IO.Pipes;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant;

/// <summary>让后启动的实例请求当前实例退出，再接管唯一的管道服务端。</summary>
internal sealed class SingleInstanceCoordinator : IDisposable
{
    private static readonly string PipeName = $"{RuntimeIdentity.PipeToken}-{Process.GetCurrentProcess().SessionId}";
    private readonly NamedPipeServerStream _server;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>初始化 SingleInstanceCoordinator 的实例状态，并保存传入的依赖或数据。</summary>
    private SingleInstanceCoordinator(NamedPipeServerStream server, Action onReplace)
    {
        _server = server;
        _ = ListenAsync(onReplace, _lifetime.Token);
    }

    /// <summary>取得单实例运行资格，必要时通知已有实例退出。</summary>
    public static SingleInstanceCoordinator? StartOrReplace(Action onReplace, bool requestReplacement = true) =>
        StartOrReplace(PipeName, onReplace, requestReplacement);

    internal static SingleInstanceCoordinator? StartOrReplace(string pipeName, Action onReplace, bool requestReplacement)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(15))
        {
            try
            {
                var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                return new SingleInstanceCoordinator(server, onReplace);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (!requestReplacement) return null;

            // Another instance still owns the server. Ask it to exit, including
            // when its main window is hidden in the system tray.
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);
                client.Connect(150);
                client.WriteByte(1);
                client.Flush();
            }
            catch (IOException) { }
            catch (TimeoutException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(100);
        }
        return null;
    }

    /// <summary>等待其他实例发来的替换通知，并响应生命周期取消。</summary>
    private async Task ListenAsync(Action onReplace, CancellationToken lifetime)
    {
        byte[] request = new byte[1];
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                await _server.WaitForConnectionAsync(lifetime).ConfigureAwait(false);
                using var read = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                read.CancelAfter(TimeSpan.FromSeconds(2));
                if (await _server.ReadAsync(request, read.Token).ConfigureAwait(false) == 1 &&
                    request[0] == 1 && !UpdateInstaller.IsHandingOff)
                    onReplace();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { /* 连接未发送请求，释放后继续监听。 */ }
            catch (IOException) { /* 发送方提前退出。 */ }
            catch (ObjectDisposedException) { return; }

            // EOF、无效请求或退出被取消，都不能使后续实例永久连不上。
            try { _server.Disconnect(); }
            catch (ObjectDisposedException) { return; }
            catch (InvalidOperationException) { /* 连接尚未建立。 */ }
            catch (IOException ex)
            {
                if (lifetime.IsCancellationRequested) return;
                RuntimeDiagnostics.WriteException(ex);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    /// <summary>释放当前对象持有的资源，结束相关事件订阅或后台任务。</summary>
    public void Dispose()
    {
        _lifetime.Cancel();
        _server.Dispose();
        _lifetime.Dispose();
    }
}
