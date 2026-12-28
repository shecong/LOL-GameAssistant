using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Helper;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static LOL_GameAssistant.Infrastructure.GameData.GameOcrWorker;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>一次只处理一幅画面。识别进程失败时丢弃整个会话，下次请求重新启动。</summary>
internal static class GameOcrClient
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Lock Lifecycle = new();
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(2);
    private static readonly System.Threading.Timer IdleTimer = new(_ => ReleaseIdle());
    private static Session? _session;
    private static bool _stopped;
    private static long _lastUse;
    private static int _warming;

    internal static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warming, 1) == 0) _ = WarmUpAsync();
    }

    private static async Task WarmUpAsync()
    {
        try { await SendAsync(new(Operation.Warmup), null, default).ConfigureAwait(false); }
        catch (Exception ex)
        {
            try { RuntimeDiagnostics.Report("增幅 OCR", "预加载失败", ex.Message); }
            catch { /* Diagnostics are optional. */ }
        }
        finally { Volatile.Write(ref _warming, 0); }
    }

    internal static async Task<AugmentScanResult> ScanAsync(Bitmap image, Size game, GameOcrWorker.Label[] names, CancellationToken token)
    {
        var request = new Request(Operation.Augments, image.Width, image.Height, game.Width, game.Height, names);
        var reply = await SendAsync(request, image, token).ConfigureAwait(false);
        return reply.Scan!;
    }

    internal static async Task<GameChatLineWidths?> MeasureAsync(Bitmap image, string probe)
    {
        var request = new Request(Operation.ChatWidth, image.Width, image.Height, Probe: probe);
        var reply = await SendAsync(request, image, default).ConfigureAwait(false);
        return reply.Widths is { IsValid: true } widths ? widths : null;
    }

    private static async Task<Response> SendAsync(Request request, Bitmap? image, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            // Queueing behind warmup is part of the same deadline.
            await Gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => Exchange(request, image, timeout.Token), timeout.Token).ConfigureAwait(false);
            }
            finally { Gate.Release(); }
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new AugmentScanException("[OCR-07] 识别超时，已停止本次识别，请重试。", ex);
        }
    }

    private static Response Exchange(Request request, Bitmap? image, CancellationToken token)
    {
        Session? session = null;
        try
        {
            Validate(request);
            lock (Lifecycle)
            {
                if (_stopped) throw new OperationCanceledException("助手正在退出。");
                if (_session is { Exited: true }) DiscardLocked();
                session = _session ??= new Session();
            }
            // Closing the other end of the pipes interrupts a blocked read/write even if inference hangs.
            using (token.Register(static value => ((Session)value!).Interrupt(), session))
            {
                token.ThrowIfCancellationRequested();
                Write(session.Input, request);
                if (image != null) TransferBitmap(session.Input, image, sending: true);
                session.Input.Flush();
                Response response = Read<Response>(session.Output);
                token.ThrowIfCancellationRequested();
                if (response.Error != null)
                    throw new AugmentScanException(response.Error, new InvalidOperationException(response.Detail));
                if (request.Action == Operation.Augments &&
                    response.Scan is not { AugmentIds.Count: <= 4, Cards.Count: <= 4, Message: not null })
                    throw new InvalidDataException("增幅识别结果不完整。");
                return response;
            }
        }
        catch (Exception ex)
        {
            string? exitCode = session?.ExitCode;
            lock (Lifecycle)
                if (session != null && ReferenceEquals(_session, session)) DiscardLocked();
            token.ThrowIfCancellationRequested();
            string message = ex is AugmentScanException ? ex.Message
                : session == null ? "[OCR-06] 无法启动本机识别进程，请检查程序目录和运行权限。"
                : "[OCR-06] 识别进程已中断，请重新点击识别。";
            try
            {
                RuntimeDiagnostics.Report("增幅 OCR 引擎", message,
                    $"{request.Action} · {RuntimeInformation.ProcessArchitecture} · {AugmentOcrEngine.Backend} · 模型 {OcrModelFiles.Version}" +
                    $" · 退出码 {exitCode ?? "无"} · {ex.GetBaseException().Message}");
            }
            catch { /* A failed diagnostic cannot prevent session recovery. */ }
            throw new AugmentScanException(message, ex);
        }
        finally
        {
            lock (Lifecycle)
            {
                if (!_stopped && _session != null)
                {
                    _lastUse = Environment.TickCount64;
                    IdleTimer.Change(IdleLimit, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    private static void ReleaseIdle()
    {
        if (!Gate.Wait(0)) return;
        try
        {
            lock (Lifecycle)
                if (Environment.TickCount64 - _lastUse >= IdleLimit.TotalMilliseconds)
                {
                    _session?.CloseIdleInput();
                    DiscardLocked();
                }
        }
        finally { Gate.Release(); }
    }

    // Do not wait on Gate here. A scan may still be waiting for the child when the updater closes us.
    internal static void Shutdown()
    {
        lock (Lifecycle)
        {
            _stopped = true;
            IdleTimer.Dispose();
            DiscardLocked();
        }
    }

    private static void DiscardLocked()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
    }

    private sealed class Session : IDisposable
    {
        private readonly Process _process;
        internal BufferedStream Input { get; }
        internal BufferedStream Output { get; }
        internal bool Exited => _process.HasExited;
        internal string? ExitCode
        {
            get { try { return Exited ? $"0x{_process.ExitCode:X8}" : null; } catch { return null; } }
        }

        internal Session()
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("找不到助手路径。");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false)
            };
            if (System.Reflection.Assembly.GetEntryAssembly() != typeof(GameOcrClient).Assembly)
                throw new InvalidOperationException("请使用助手主程序启动识别进程。");
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, typeof(GameOcrClient).Assembly.GetName().Name + ".dll"));
            start.ArgumentList.Add(GameOcrWorker.Switch);
            _process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 OCR 进程。");
            try
            {
                Input = new BufferedStream(_process.StandardInput.BaseStream, 65536);
                Output = new BufferedStream(_process.StandardOutput.BaseStream, 65536);
            }
            catch { Dispose(); throw; }
        }

        internal void Interrupt()
        {
            try { if (!_process.HasExited) _process.Kill(); }
            catch { /* Already exited or disposed. */ }
        }

        internal void CloseIdleInput()
        {
            // No request is using the stream. EOF allows the child to release its model normally.
            try { Input.Dispose(); _process.WaitForExit(500); } catch { }
        }

        public void Dispose()
        {
            Interrupt();
            try { _process.WaitForExit(1000); } catch { }
            // A partial request must not be flushed back to a broken pipe.
            try { _process.StandardInput.BaseStream.Dispose(); } catch { }
            try { _process.StandardOutput.BaseStream.Dispose(); } catch { }
            try { _process.Dispose(); } catch { }
        }
    }
}
