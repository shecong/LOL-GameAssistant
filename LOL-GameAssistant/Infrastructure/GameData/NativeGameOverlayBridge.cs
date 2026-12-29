using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Helper;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.GameData;

internal sealed record GameOverlayPixels(byte[] Bgrx, Size Size, Size GameSize);

/// <summary>只向英雄联盟 DX11 覆盖层发送展示数据；加载被拒绝后不重试或绕过保护。</summary>
public sealed class NativeGameOverlayBridge : IGameOverlayBridge
{
    internal const int PixelOffset = 65536, PixelCapacity = 32 * 1024 * 1024;
    internal const int AuxOffset = PixelOffset + PixelCapacity, BattlePixelOffset = AuxOffset + 65536;
    internal const int JunglePixelOffset = BattlePixelOffset + 1600 * 1000 * 4;
    internal const int MappingSize = JunglePixelOffset + 1600 * 1000 * 4;
    internal const int TitleOffset = 128, StatusOffset = 384, RecommendationsOffset = 2432, OfferedOffset = 35200;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private Session? _session;
    private Process? _loader, _activeGame;
    private long _nextLookup;
    private int _connecting, _attemptedPid;
    private bool _enabled, _disposed;
    private GameOverlayFrame? _lastFrame;
    private sealed record PanelPayload(GameOverlayPanel Panel, byte[]? Pixels, int Width, int Height);
    private readonly Dictionary<GameOverlayPanelKind, PanelPayload> _panels = new();
    private readonly System.Threading.Timer _heartbeat;
    private bool _panelsDirty, _frameDirty = true;
    private readonly HashSet<GameOverlayPanelKind> _dirtyPanels = [];
    // Double-buffer only the frequently updated battle bitmap. The spare never belongs
    // to a live payload, so copying it cannot race a heartbeat flushing the current one.
    private byte[]? _battleSpare;
    private int _battleVersion;
    private int _jungleVersion;

    public NativeGameOverlayBridge() : this(true)
    {
    }

    internal Func<ProcessStartInfo, Process?> StartProcess { private get; init; } = Process.Start;

    private readonly bool _connectToGame;
    private bool _heartbeatRunning;
    private long _heartbeatRetryAt;

    internal NativeGameOverlayBridge(bool connectToGame)
    {
        _connectToGame = connectToGame;
        _heartbeat = new(_ => Heartbeat(), null, Timeout.Infinite, Timeout.Infinite);
    }

    // Under _gate. Keep ticking until a contended final hide has actually reached the renderer.
    private void UpdateHeartbeat()
    {
        if (!_connectToGame || _disposed) return;
        bool needed = _enabled || _panels.Count != 0 ||
            (_session is { Failed: false } && (_frameDirty || _panelsDirty));
        if (_heartbeatRunning == needed) return;
        _heartbeatRunning = needed;
        _heartbeat.Change(needed ? 0 : Timeout.Infinite, needed ? 250 : Timeout.Infinite);
    }

    private void Heartbeat()
    {
        // 线程池定时器没有 WinForms 的异常处理。共享帧暂时不可用时退避，避免异常逃出回调。
        if (Environment.TickCount64 < Volatile.Read(ref _heartbeatRetryAt)) return;
        try { RefreshHeartbeat(); }
        catch (Exception error)
        {
            Volatile.Write(ref _heartbeatRetryAt, Environment.TickCount64 + 2000);
            Report("心跳失败", error.Message, error);
        }
    }

    private static void Report(string status, string detail, Exception? error = null)
    {
        try
        {
            RuntimeDiagnostics.Report("游戏覆盖层", status, detail);
            if (error != null) RuntimeDiagnostics.WriteException(error);
        }
        catch { /* 诊断回调本身不能中断定时器或吞掉已读取的扫描指令。 */ }
    }

    private static async Task ObserveConnectionAsync(Task connection)
    {
        try { await connection.ConfigureAwait(false); }
        catch (Exception error) { Report("连接回调失败", error.Message, error); }
    }

    private void RefreshHeartbeat()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var kind in _panels.Where(p => p.Value.Panel.Deadline > 0 && p.Value.Panel.Deadline <= Environment.TickCount64).Select(p => p.Key).ToArray())
            { _panels.Remove(kind); _panelsDirty = true; }
            // connectToGame:false 只发布帧、不找游戏进程；这里漏判会让直连心跳把注入的会话换掉。
            if (_connectToGame && (_enabled || _panels.Count > 0) && Environment.TickCount64 >= _nextLookup && Interlocked.CompareExchange(ref _connecting, 1, 0) == 0)
            { _nextLookup = Environment.TickCount64 + 2000; _ = ObserveConnectionAsync(Task.Run(ConnectAsync)); }
            Flush();
            UpdateHeartbeat();
        }
    }

    public void PublishPanel(GameOverlayPanel panel)
    {
        byte[]? pixels = null;
        int width = panel.Image?.Width ?? 0, height = panel.Image?.Height ?? 0;
        if (panel.Image is { } image)
        {
            if (image.Width > 1600 || image.Height > 1000) throw new ArgumentOutOfRangeException(nameof(panel));
            byte[]? spare = panel.Kind == GameOverlayPanelKind.Battle
                ? Interlocked.Exchange(ref _battleSpare, null) : null;
            if (image is Bitmap { PixelFormat: PixelFormat.Format32bppArgb } bitmap)
            {
                pixels = ReadPixels(bitmap, spare);
            }
            else
            {
                using var converted = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(converted)) graphics.DrawImageUnscaled(image, 0, 0);
                pixels = ReadPixels(converted, spare);
            }
            panel = panel with { Image = null };
        }
        lock (_gate)
        {
            if (_disposed) return;
            if (pixels == null && _panels.TryGetValue(panel.Kind, out var existing) &&
                existing.Panel with { Items = null, ItemStyles = null } == panel with { Items = null, ItemStyles = null } &&
                (existing.Panel.Items ?? []).SequenceEqual(panel.Items ?? []) &&
                (existing.Panel.ItemStyles ?? []).SequenceEqual(panel.ItemStyles ?? [])) return;
            if (panel.Kind == GameOverlayPanelKind.Battle && _panels.TryGetValue(panel.Kind, out var old))
                Interlocked.Exchange(ref _battleSpare, old.Pixels);
            _panels[panel.Kind] = new(panel, pixels, width, height); _panelsDirty = true; _dirtyPanels.Add(panel.Kind);
            if (panel.Kind == GameOverlayPanelKind.Battle) ++_battleVersion;
            if (panel.Kind == GameOverlayPanelKind.JungleRoute) ++_jungleVersion;
            Flush();
            UpdateHeartbeat();
        }
    }

    private static byte[] ReadPixels(Bitmap bitmap, byte[]? spare)
    {
        int rowBytes = bitmap.Width * 4;
        int length = rowBytes * bitmap.Height;
        var pixels = spare?.Length == length ? spare : new byte[length];
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride == rowBytes) Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            else
            {
                for (int row = 0; row < bitmap.Height; row++)
                    Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * rowBytes, rowBytes);
            }
            return pixels;
        }
        finally { bitmap.UnlockBits(data); }
    }

    public void HidePanel(GameOverlayPanelKind kind)
    {
        lock (_gate)
        {
            if (_disposed || !_panels.Remove(kind)) return;
            if (kind == GameOverlayPanelKind.Battle) Interlocked.Exchange(ref _battleSpare, null);
            _panelsDirty = true;
            _dirtyPanels.Remove(kind);
            Flush();
            UpdateHeartbeat();
        }
    }

    public GameOverlayPanelCommand? ReadPanelCommand(GameOverlayPanelKind kind)
    {
        lock (_gate)
        {
            if (_disposed || kind != GameOverlayPanelKind.SkinPicker || _session is not { Failed: false } session || !TryAcquire(session.Mutex)) return null;
            try
            {
                int action = session.View.ReadInt32(AuxOffset + 64);
                if (action == 0) return null;
                var result = new GameOverlayPanelCommand(action, session.View.ReadInt32(AuxOffset + 68), session.View.ReadInt32(AuxOffset + 72));
                session.View.Write(AuxOffset + 64, 0); return result;
            }
            finally { session.Mutex.ReleaseMutex(); }
        }
    }

    public int ReadCameraWheel()
    {
        lock (_gate)
        {
            if (_disposed || _session is not { Failed: false } session || !TryAcquire(session.Mutex)) return 0;
            try
            {
                int delta = session.View.ReadInt32(AuxOffset + 96);
                session.View.Write(AuxOffset + 96, 0);
                return delta;
            }
            finally { session.Mutex.ReleaseMutex(); }
        }
    }

    public bool ReadCameraReset()
    {
        lock (_gate)
        {
            if (_disposed || _session is not { Failed: false } session || !TryAcquire(session.Mutex)) return false;
            try
            {
                bool reset = session.View.ReadInt32(AuxOffset + 100) != 0;
                session.View.Write(AuxOffset + 100, 0);
                if (reset) session.View.Write(AuxOffset + 96, 0);
                return reset;
            }
            finally { session.Mutex.ReleaseMutex(); }
        }
    }

    private void Flush()
    {
        if (_session is not { Failed: false } session || !TryAcquire(session.Mutex)) return;
        try
        {
            bool changed = _frameDirty || _panelsDirty;
            if (_frameDirty) { WriteFrame(session.View, _lastFrame ?? new("", "", "", "", 0, false, false), _enabled || _panels.Count > 0); _frameDirty = false; }
            else { session.View.Write(8, _enabled || _panels.Count > 0 ? 1 : 0); session.View.Write(24, GameOverlayClock.Now); }
            session.View.Write(80, _enabled ? 1 : 0);
            if (_panelsDirty) { WritePanels(session.View); _panelsDirty = false; _dirtyPanels.Clear(); }
            if (changed) session.View.Write(96, unchecked(session.View.ReadInt32(96) + 1));
        }
        finally { session.Mutex.ReleaseMutex(); }
    }

    private void WritePanels(MemoryMappedViewAccessor view)
    {
        long managedNow = Environment.TickCount64, nativeNow = GameOverlayClock.Now;
        int flags = 0;
        foreach (var (kind, payload) in _panels)
        {
            flags |= (int)kind;
            if (!_dirtyPanels.Contains(kind)) continue;
            var p = payload.Panel;
            switch (kind)
            {
                case GameOverlayPanelKind.Battle:
                    view.Write(AuxOffset + 4, _battleVersion); view.Write(AuxOffset + 8, payload.Width); view.Write(AuxOffset + 12, payload.Height);
                    if (payload.Pixels is { } pixels) view.WriteArray(BattlePixelOffset, pixels, 0, pixels.Length);
                    break;

                case GameOverlayPanelKind.JungleRoute:
                    view.Write(AuxOffset + 104, _jungleVersion); view.Write(AuxOffset + 108, payload.Width); view.Write(AuxOffset + 112, payload.Height);
                    if (payload.Pixels is { } junglePixels) view.WriteArray(JunglePixelOffset, junglePixels, 0, junglePixels.Length);
                    break;

                case GameOverlayPanelKind.Coaching:
                    view.Write(AuxOffset + 16, GameOverlayClock.Deadline(p.Deadline, managedNow, nativeNow)); view.Write(AuxOffset + 32, p.Position);
                    view.Write(AuxOffset + 36, p.OffsetX); view.Write(AuxOffset + 40, p.OffsetY);
                    WriteText(view, AuxOffset + 128, 256, p.Title); WriteText(view, AuxOffset + 384, 2048, p.Body); WriteText(view, AuxOffset + 2432, 1024, p.Detail);
                    break;

                case GameOverlayPanelKind.SkinNotice:
                    view.Write(AuxOffset + 24, GameOverlayClock.Deadline(p.Deadline, managedNow, nativeNow)); WriteText(view, AuxOffset + 3456, 1024, p.Body); break;
                case GameOverlayPanelKind.SkinPicker:
                    view.Write(AuxOffset + 57984, Math.Min(32, p.Submenu?.Items.Count ?? 0));
                    view.Write(AuxOffset + 57988, p.Submenu?.Selected ?? -1);
                    view.Write(AuxOffset + 57992, p.Submenu?.Parent ?? -1);
                    view.Write(AuxOffset + 57996, p.Submenu?.Page ?? 0);
                    view.Write(AuxOffset + 58000, p.Submenu?.PageCount ?? 1);
                    WriteText(view, AuxOffset + 58004, 256, p.Submenu?.Title ?? "");
                    for (int i = 0; i < Math.Min(32, p.Submenu?.Items.Count ?? 0); i++)
                        WriteText(view, AuxOffset + 58260 + i * 192, 192, p.Submenu!.Items[i]);
                    view.Write(AuxOffset + 44, p.Ready ? 1 : 0); view.Write(AuxOffset + 48, p.CanRefresh ? 1 : 0);
                    view.Write(AuxOffset + 52, p.Selected); view.Write(AuxOffset + 56, Math.Min(256, p.Items?.Count ?? 0)); view.Write(AuxOffset + 60, p.Version);
                    view.Write(AuxOffset + 76, Math.Clamp(p.Category, 0, 2));
                    view.Write(AuxOffset + 80, Math.Max(0, p.Page)); view.Write(AuxOffset + 84, Math.Max(1, p.PageCount));
                    view.Write(AuxOffset + 88, p.CameraEnabled ? 1 : 0); view.Write(AuxOffset + 92, p.CameraReady ? 1 : 0);
                    WriteText(view, AuxOffset + 4480, 256, p.Title); WriteText(view, AuxOffset + 4736, 2048, p.Body);
                    for (int i = 0; i < 256; i++)
                    {
                        uint prefixBytes = 0, color = 0;
                        if (i < (p.Items?.Count ?? 0))
                        {
                            WriteText(view, AuxOffset + 6784 + i * 192, 192, p.Items![i]);
                            if (i < (p.ItemStyles?.Count ?? 0) && p.Items[i].StartsWith(p.ItemStyles![i].Prefix, StringComparison.Ordinal))
                            {
                                var style = p.ItemStyles[i]; int length = Encoding.UTF8.GetByteCount(style.Prefix);
                                if (length > 0 && length < 192)
                                {
                                    prefixBytes = (uint)length;
                                    color = (uint)(style.Color.R | style.Color.G << 8 | style.Color.B << 16 | 255 << 24);
                                }
                            }
                        }
                        view.Write(AuxOffset + 55936 + i * 4, prefixBytes);
                        view.Write(AuxOffset + 56960 + i * 4, color);
                    }
                    break;
            }
        }
        view.Write(AuxOffset, flags);
    }

    public int Publish(GameOverlayFrame frame)
    {
        lock (_gate)
        {
            if (_disposed) return 0;
            if (!_enabled) _frameDirty = true;
            _enabled = true;
            UpdateHeartbeat();
            if (_lastFrame != frame) _frameDirty = true;
            _lastFrame = frame;
            if (_session is not { } session) return 0;
            if (session.Failed) return 0;
            bool acquired = TryAcquire(session.Mutex);
            if (!acquired) return 0;
            try
            {
                Flush();
                int command = session.View.ReadInt32(32);
                session.View.Write(32, 0);
                int status = session.View.ReadInt32(12);
                if (status == 2) Report("已渲染", "推荐已绘制到游戏 DX11 帧；鼠标移入面板即可操作");
                else if (status < 0) Report("失败", $"原生渲染状态 {status}，未激活桌面窗口");
                return command;
            }
            finally { session.Mutex.ReleaseMutex(); }
        }
    }

    private async Task ConnectAsync()
    {
        Session? connectingSession = null;
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (_activeGame != null)
                {
                    try { if (!_activeGame.HasExited) return; }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    _activeGame.Dispose();
                    _activeGame = null;
                    _attemptedPid = 0;
                }
            }
            using var game = FindGame();
            if (game == null) return;
            int pid = game.Id;
            lock (_gate)
            {
                if (_disposed || (!_enabled && _panels.Count == 0) || _attemptedPid == pid) return;
                _attemptedPid = pid;
            }
            string directory = Path.Combine(AppContext.BaseDirectory, "Tools", "GameOverlay");
            string host = Path.Combine(directory, "sc-game-overlay-host.exe");
            string dll = Path.Combine(directory, "sc-game-overlay.dll");
            if (!File.Exists(host) || !File.Exists(dll))
            {
                Report("未安装", "缺少 Tools/GameOverlay 原生模块，请运行 native/GameOverlay/build.ps1 后重新构建");
                return;
            }
            directory = GameOverlayRuntimeFiles.Prepare(directory);
            host = Path.Combine(directory, "sc-game-overlay-host.exe");
            ulong nonce = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;
            string name = $"Local\\SC.MayhemOverlay.v2.{pid}.{Environment.ProcessId}.{nonce:x16}";
            var session = connectingSession = new Session(name, pid);
            lock (_gate)
            {
                if (_disposed || (!_enabled && _panels.Count == 0)) { session.Dispose(); return; }
                _session?.Dispose();
                _session = session;
                try { _activeGame = Process.GetProcessById(pid); }
                catch (ArgumentException) { /* Game exited during connection. */ }
                _frameDirty = true; _panelsDirty = true; _dirtyPanels.UnionWith(_panels.Keys); Flush();
            }
            var start = new ProcessStartInfo(host)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = directory,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(nonce.ToString("x16"));
            using var process = StartLoader(start);
            if (process == null) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                throw;
            }
            string detail = (await output.ConfigureAwait(false) + " " + await errors.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0)
            {
                lock (_gate) { if (_session == session) { session.Failed = true; session.View.Write(8, 0); } }
                Report("加载失败", $"退出码 {process.ExitCode}：{detail}；本局不再自动加载");
            }
            else Report("已接入", "等待游戏提交 DX11 帧");
        }
        catch (OperationCanceledException)
        {
            MarkFailed(connectingSession);
            if (!_lifetime.IsCancellationRequested) Report("加载超时", "加载器未在 12 秒内完成，本局不再自动加载");
        }
        catch (Exception ex) { MarkFailed(connectingSession); Report("加载失败", ex.Message); }
        finally { lock (_gate) { _loader = null; } Interlocked.Exchange(ref _connecting, 0); }
    }

    private void MarkFailed(Session? session)
    {
        lock (_gate)
        {
            if (session != null && _session == session) { session.Failed = true; session.View.Write(8, 0); }
        }
    }

    internal Process? StartLoader(ProcessStartInfo start)
    {
        lock (_gate) { if (_disposed) return null; }
        // Startup can wait on disk/antivirus. Do not hold the gate used by UI polling.
        var process = StartProcess(start) ?? throw new InvalidOperationException("无法启动游戏覆盖层加载器");
        lock (_gate)
        {
            if (!_disposed) { _loader = process; return process; }
        }
        // Disposal may have happened while Process.Start was still running.
        try { if (!process.HasExited) process.Kill(); }
        finally { process.Dispose(); }
        return null;
    }

    private static Process? FindGame()
    {
        Process? selected = null;
        foreach (var process in Process.GetProcessesByName("League of Legends"))
        {
            try
            {
                if (selected == null && !process.HasExited && process.MainWindowHandle != IntPtr.Zero)
                { selected = process; continue; }
            }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
        return selected;
    }

    internal static void WriteFrame(MemoryMappedViewAccessor view, GameOverlayFrame frame, bool enabled)
    {
        view.Write(8, enabled ? 1 : 0);
        view.Write(24, GameOverlayClock.Now);
        view.Write(36, Math.Clamp(frame.Rarity, 0, 2));
        view.Write(40, frame.Collapsed ? 1 : 0);
        view.Write(44, frame.Scanning ? 1 : 0);
        view.Write(80, enabled ? 1 : 0);
        WriteText(view, TitleOffset, 256, frame.Title);
        WriteText(view, StatusOffset, 2048, frame.Status);
        WriteText(view, RecommendationsOffset, 32768, frame.Recommendations);
        WriteText(view, OfferedOffset, 16384, frame.Offered);
    }

    internal static void WriteText(MemoryMappedViewAccessor view, int offset, int capacity, string value)
    {
        var bytes = new byte[capacity];
        // Encoder.Convert stops at a complete UTF-8 character; never split Chinese text.
        Encoding.UTF8.GetEncoder().Convert(value.AsSpan(), bytes.AsSpan(0, capacity - 1), true, out _, out _, out _);
        view.WriteArray(offset, bytes, 0, bytes.Length);
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    public void Disable()
    {
        lock (_gate)
        {
            if (!_enabled || _disposed) return;
            _frameDirty = true;
            _enabled = false;
            Flush();
            UpdateHeartbeat();
        }
    }

    public async Task<GameOverlayCapture?> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var frame = await CapturePixelsAsync(cancellationToken).ConfigureAwait(false);
        return frame == null ? null : new GameOverlayCapture(
            CreateCaptureBitmap(frame.Bgrx, frame.Size.Width, frame.Size.Height), frame.GameSize);
    }

    // OCR 直接使用托管像素，避免在助手内创建整帧 GDI+ 位图及跨格式锁定的临时副本。
    internal async Task<GameOverlayPixels?> CapturePixelsAsync(CancellationToken cancellationToken)
    {
        await _captureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Session session;
            int request;
            lock (_gate)
            {
                if (_disposed || !_enabled || _session == null || _session.View.ReadInt32(12) != 2) return null;
                session = _session;
                request = session.View.ReadInt32(48) + 1;
                if (request <= 0) request = 1;
                session.View.Write(48, request);
            }
            long deadline = Environment.TickCount64 + 2500;
            while (Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[]? pixels = null; int width = 0, height = 0; Size gameSize = default;
                lock (_gate)
                {
                    if (_disposed || !_enabled || _session != session) return null;
                    if (session.View.ReadInt32(52) == request)
                    {
                        Thread.MemoryBarrier();
                        int error = session.View.ReadInt32(72);
                        if (error < 0) throw new InvalidOperationException($"游戏帧取图失败：0x{error:x8}");
                        width = session.View.ReadInt32(56); height = session.View.ReadInt32(60);
                        gameSize = new Size(session.View.ReadInt32(64), session.View.ReadInt32(68));
                        if (gameSize.Width is < 1 or > 16384 || gameSize.Height is < 1 or > 16384 ||
                            width is < 1 or > 8192 || height is < 1 or > 8192 ||
                            width > gameSize.Width || height > gameSize.Height || (long)width * height * 4 > PixelCapacity)
                            throw new InvalidOperationException("游戏帧尺寸无效");
                        pixels = new byte[width * height * 4];
                        if (session.View.ReadArray(PixelOffset, pixels, 0, pixels.Length) != pixels.Length)
                            throw new InvalidOperationException("游戏帧数据不完整");
                    }
                }
                if (pixels != null)
                {
                    return new GameOverlayPixels(pixels, new Size(width, height), gameSize);
                }
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
            throw new TimeoutException("游戏帧取图超时，请保持游戏在前台");
        }
        finally { _captureGate.Release(); }
    }

    // Swap-chain BGRX frames can contain zero in the unused alpha byte. Treat
    // them as opaque RGB; otherwise OCR's DrawImage resize erases all the text.
    internal static Bitmap CreateCaptureBitmap(byte[] pixels, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        try
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try { for (int row = 0; row < height; row++) Marshal.Copy(pixels, row * width * 4, data.Scan0 + row * data.Stride, width * 4); }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; _enabled = false;
            _heartbeat.Dispose();
            _battleSpare = null;
            _lifetime.Cancel();
            try { if (_loader is { HasExited: false }) _loader.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex) { Report("停止加载器失败", ex.Message, ex); }
            _panels.Clear(); _lastFrame = null;
            _activeGame?.Dispose(); _activeGame = null;
            _session?.Dispose(); _session = null;
        }
    }

    private sealed class Session : IDisposable
    {
        private readonly MemoryMappedFile _mapping;
        public MemoryMappedViewAccessor View { get; }
        public Mutex Mutex { get; }
        public bool Failed { get; set; }

        public Session(string name, int pid)
        {
            Mutex = new Mutex(false, name + ".Lock");
            MemoryMappedFile? mapping = null;
            MemoryMappedViewAccessor? view = null;
            try
            {
                mapping = MemoryMappedFile.CreateNew(name, MappingSize, MemoryMappedFileAccess.ReadWrite);
                view = mapping.CreateViewAccessor();
                view.Write(0, 0x53434f56u); view.Write(4, 2u);
                view.Write(16, Environment.ProcessId); view.Write(20, pid);
                _mapping = mapping; View = view;
            }
            catch { view?.Dispose(); mapping?.Dispose(); Mutex.Dispose(); throw; }
        }

        public void Dispose()
        { View.Write(8, 0); View.Dispose(); _mapping.Dispose(); Mutex.Dispose(); }
    }
}
