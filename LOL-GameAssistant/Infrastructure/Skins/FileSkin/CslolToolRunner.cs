using System.Diagnostics;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.Skins;

// 启动检查期间取消且停止失败时，调用方必须接管仍可能在运行的进程。
internal sealed class OverlayStopException(ICslolOverlaySession session, Exception error)
    : IOException("换肤进程尚未停止，请重试停止。" + error.Message, error)
{
    internal ICslolOverlaySession Session { get; } = session;
}

public sealed class CslolToolRunner(string executable) : ICslolToolRunner
{
    private Process Create(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return new() { StartInfo = start };
    }

    public async Task<CslolToolResult> RunAsync(IReadOnlyList<string> arguments, Action<string> status, CancellationToken token)
    {
        using var process = Create(arguments);
        if (!process.Start()) return new(false, "无法启动 mod-tools");
        var output = ReadAsync(process.StandardOutput, status);
        var error = ReadAsync(process.StandardError, status);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            Kill(process); await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(output, error).ConfigureAwait(false);
            token.ThrowIfCancellationRequested(); return new(false, "mod-tools 运行超时");
        }
        var messages = await Task.WhenAll(output, error).ConfigureAwait(false);
        return new(process.ExitCode == 0, string.Join('\n', messages));
    }

    public async Task<ICslolOverlaySession> StartOverlayAsync(IReadOnlyList<string> arguments, Action<string> status, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var process = Create(arguments);
        OverlaySession? session = null;
        // runoverlay uses stdin as its lifetime channel. Inheriting a GUI/closed
        // input handle makes it exit immediately after printing "Waiting".
        process.StartInfo.RedirectStandardInput = true;
        try
        {
            if (!process.Start()) throw new IOException("无法启动文件换肤进程");
            session = new OverlaySession(process, status);
            for (int stable = 0; stable < 10; stable++)
            {
                await Task.Delay(25, token).ConfigureAwait(false);
                if (!session.IsRunning) throw new IOException("文件换肤进程启动后退出：" + await session.Output.ConfigureAwait(false));
            }
            return session;
        }
        catch
        {
            if (session == null) process.Dispose();
            else
            {
                try { session.Dispose(); }
                catch (Exception error) { throw new OverlayStopException(session, error); }
            }
            throw;
        }
    }

    private static async Task<string> ReadAsync(StreamReader stream, Action<string> status,
        Action<string>? reportOverlay = null)
    {
        const string readFailure = "Failed to open game wad file";
        bool failedToRead = false;
        var buffer = new StringBuilder();
        while (await stream.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (!failedToRead && line.Contains(readFailure, StringComparison.OrdinalIgnoreCase))
            {
                failedToRead = true;
                (reportOverlay ?? status)("工具报告游戏资源读取失败。");
            }
            buffer.AppendLine(line); if (buffer.Length > 8192) buffer.Remove(0, buffer.Length - 8192);
            if (line.Contains(readFailure, StringComparison.OrdinalIgnoreCase)) continue;
            if (reportOverlay != null && (line.Contains("access denied", StringComparison.OrdinalIgnoreCase)
                || line.Contains("access is denied", StringComparison.OrdinalIgnoreCase)
                || line.Contains("permission denied", StringComparison.OrdinalIgnoreCase)))
                reportOverlay("换肤进程报告访问被拒绝，请联系网吧管理员核对权限。");
            else if (reportOverlay != null && (line.Contains("[error]", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("error:", StringComparison.OrdinalIgnoreCase)))
                reportOverlay("换肤进程报告运行错误，未确认局内效果。");
            else if (line.Contains("indexing", StringComparison.OrdinalIgnoreCase)) status("正在读取游戏索引…");
            else if (line.Contains("waiting", StringComparison.OrdinalIgnoreCase))
                (reportOverlay ?? status)("文件换肤正在等待游戏状态…");
        }
        // 工具可能在读取失败后继续输出并返回 0。保留标记，不能让后续进度挤掉这条错误。
        string tail = buffer.ToString();
        return failedToRead && !tail.Contains(readFailure, StringComparison.OrdinalIgnoreCase)
            ? readFailure + Environment.NewLine + tail : tail;
    }

    private static void Kill(Process process)
    { if (!process.HasExited) process.Kill(entireProcessTree: true); }

    private sealed class OverlaySession : ICslolOverlaySession, ICslolOverlayLifetime
    {
        private readonly Process _process;
        private readonly long _started = Environment.TickCount64;
        private int _stopRequested;
        private int _disposed;
        private string _lastReport = "尚未收到可识别的运行状态";
        public string LastReport => Volatile.Read(ref _lastReport);

        public OverlaySession(Process process, Action<string> status)
        {
            _process = process; Pid = process.Id;
            Exited = process.WaitForExitAsync();
            Output = MonitorAsync(status);
        }

        public Task<string> Output { get; }
        public Task Exited { get; }

        private async Task<string> MonitorAsync(Action<string> status)
        {
            // 只保留分类后的状态，不向诊断日志转发工具的原始输出。
            void Report(string message)
            {
                Volatile.Write(ref _lastReport, message);
                status($"PID {Pid} · {message}");
            }
            var reads = Task.WhenAll(ReadAsync(_process.StandardOutput, status, Report),
                ReadAsync(_process.StandardError, status, Report));
            await Exited.ConfigureAwait(false);
            string state = Volatile.Read(ref _stopRequested) == 0 ? "已退出" : "已停止";
            status($"文件换肤进程{state}（PID {Pid}，退出码 {_process.ExitCode}，运行 {Environment.TickCount64 - _started} ms）");
            var lines = await reads.ConfigureAwait(false);
            return string.Join('\n', lines);
        }

        public bool IsRunning => Volatile.Read(ref _disposed) == 0 && !_process.HasExited;
        public int Pid { get; }

        public void Dispose()
        {
            lock (_process)
            {
                if (_disposed != 0) return;
                Volatile.Write(ref _stopRequested, 1);
                Kill(_process);
                if (!_process.WaitForExit(5000)) throw new IOException("文件换肤进程尚未退出，不能切换引擎");
                Volatile.Write(ref _disposed, 1);
                _ = Output.ContinueWith(_ => _process.Dispose(), TaskScheduler.Default);
            }
        }
    }
}
