using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 外服换肤：复用内存换肤内核（<see cref="ISkinCoreService"/>），但把注入固定到内核中继，
/// 并独立管理外服安装目录、开关与状态。真正的皮肤读写仍然由内核完成，
/// 页面只负责选择英雄 / 皮肤并保证同一时刻只有一个换肤引擎在跑。
/// </summary>
public sealed class ForeignSkinService : IForeignSkinService, IDisposable
{
    private readonly ISkinCoreService _core;
    private readonly IApplicationSettingsStore _settings;
    private readonly Func<bool> _gameRunning;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private ForeignSkinTarget _target = ForeignSkinTarget.Empty;
    private string _status = "尚未检测到外服客户端，请选择 League of Legends 安装目录。";
    private SkinCoreMode? _previousMode;
    private bool _disposed;

    public ForeignSkinService(ISkinCoreService core, IApplicationSettingsStore settings, Func<bool>? gameRunning = null)
    {
        _core = core;
        _settings = settings;
        _gameRunning = gameRunning ?? CslolSkinService.IsGameRunning;
        RefreshTarget(_settings.Load().ForeignSkinGamePath);
    }

    public event Action? Changed;

    public bool Enabled
    {
        get
        {
            AssistantSettings current = _settings.Load();
            return current.SkinEngineMode == SkinEngineMode.Foreign && current.ForeignSkinEnabled && _core.Enabled;
        }
    }

    public ForeignSkinTarget Target { get { lock (_sync) return _target; } }

    public bool Available => Target.IsValid;

    public ForeignSkinAvailability Availability => Available
        ? ForeignSkinAvailability.Available
        : string.IsNullOrEmpty(_settings.Load().ForeignSkinGamePath)
            ? ForeignSkinAvailability.GamePathMissing
            : ForeignSkinAvailability.ExecutableMissing;

    public string GamePath => Target.GameDirectory;

    public bool KernelRelay => Channel != SkinInjectionChannel.Classic;

    public SkinInjectionChannel Channel => _settings.Load().ForeignSkinChannel;

    public bool VanguardActive => ForeignSkinGuard.VanguardActive();

    /// <summary>KernelCallbackTable 通道是否已经把 loader 注入进当前对局。</summary>
    private volatile bool _kernelTableLoaded;

    public string Status { get { lock (_sync) return _status; } }

    public bool SetGamePath(string path)
    {
        bool ok = RefreshTarget(path);
        _settings.Update(config =>
        {
            config.ForeignSkinGamePath = ok ? Target.GameDirectory : path.Trim();
        });
        SetStatus(ok
            ? $"已识别外服客户端（{Target.Version}）。"
            : string.IsNullOrWhiteSpace(path) ? "已清空安装目录，将自动检测。" : "目录内未找到 League of Legends.exe。");
        Notify();
        return ok;
    }

    public void SetChannel(SkinInjectionChannel channel)
    {
        if (Enabled) throw new SkinCoreException("foreign_skin_relay_locked");
        if (!Enum.IsDefined(channel)) throw new SkinCoreException("foreign_skin_channel_invalid");
        _settings.Update(config => config.ForeignSkinChannel = channel);
        _kernelTableLoaded = false;
        Notify();
    }

    public async Task SetEnabledAsync(bool enabled, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (enabled) await EnableCoreAsync(token).ConfigureAwait(false);
            else await DisableCoreAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); Notify(); }
    }

    private async Task EnableCoreAsync(CancellationToken token)
    {
        if (!RefreshTarget(_settings.Load().ForeignSkinGamePath))
            throw new SkinCoreException("foreign_skin_game_missing");

        AssistantSettings current = _settings.Load();
        if (current.SkinEngineMode != SkinEngineMode.Foreign && _gameRunning())
            throw new SkinCoreException("foreign_skin_game_running");

        // 通道选择：Classic 直接用窗口钩子；两种内核通道都要求驱动先就位，
        // 不可用时回退 Classic，避免整个外服模块卡在 kernel_driver_unavailable。
        SkinInjectionChannel channel = current.ForeignSkinChannel;
        string? channelProblem = null;
        string? injectProblem = null;
        if (channel != SkinInjectionChannel.Classic)
        {
            UseKernelRelay();
            try { await _core.GetDriverStatusAsync(token).ConfigureAwait(false); }
            catch (SkinCoreException error) when (ForeignSkinRelayPolicy.ShouldFallBack(error.Code))
            {
                channelProblem = error.Code;
                channel = SkinInjectionChannel.Classic;
                ApplyMode(SkinCoreMode.Classic);
                _settings.Update(config => config.ForeignSkinChannel = SkinInjectionChannel.Classic);
            }
        }
        if (channel == SkinInjectionChannel.KernelCallbackTable)
        {
            injectProblem = await InjectLoaderAsync(token).ConfigureAwait(false);
            if (injectProblem is not null)
            {
                // 驱动可用但注入失败（例如还没进对局）：保留 KCT 通道，进入对局后读取皮肤时会重试。
                SetStatus(injectProblem == "game_window_not_found"
                    ? "内核回调表通道已就绪，进入对局后会自动注入。"
                    : $"内核回调表注入失败（{injectProblem}），将在读取皮肤时重试。");
            }
        }
        else if (channel == SkinInjectionChannel.Classic && _core is ISkinCoreModeSelector classicSelector &&
                 classicSelector.Mode != SkinCoreMode.Classic)
        {
            ApplyMode(SkinCoreMode.Classic);
        }

        _settings.Update(config =>
        {
            config.SkinEngineMode = SkinEngineMode.Foreign;
            config.ForeignSkinEnabled = true;
            // 自动检测出来的目录要落盘，否则页面显示空、每次启用都要重新扫盘。
            if (string.IsNullOrWhiteSpace(config.ForeignSkinGamePath)) config.ForeignSkinGamePath = Target.GameDirectory;
            // 外服模块独占内核，内存换肤的附属能力必须关闭。
            config.SkinCoreEnabled = false;
            config.UnlimitedZoomEnabled = false;
            config.RankBorderAutoApplyEnabled = false;
        });
        _core.SetEnabled(true);
        if (channelProblem is not null)
            SetStatus($"外服换肤已启用，但所选内核通道不可用（{channelProblem}），已回退用户态注入。安装并签名 SkinCoreRelay 驱动后可重新选择。");
        else if (injectProblem is null)
            SetStatus($"外服换肤已启用，注入通道：{DescribeChannel(channel)}。");
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static string DescribeChannel(SkinInjectionChannel channel) => channel switch
    {
        SkinInjectionChannel.KernelRelay => "内核中继",
        SkinInjectionChannel.KernelCallbackTable => "内核回调表（KCT）",
        _ => "用户态窗口钩子"
    };

    /// <summary>
    /// 用 hybrid host 的 kct-inject 命令把 KctLoader.dll 映射进游戏。
    /// 返回 null 表示成功，否则返回错误码。
    /// </summary>
    private async Task<string?> InjectLoaderAsync(CancellationToken token)
    {
        if (_kernelTableLoaded) return null;
        string directory = Path.Combine(AppContext.BaseDirectory, "Tools", "SkinCoreHybrid");
        string host = Path.Combine(directory, "league-skin-hybrid-host.exe");
        string loader = Path.Combine(directory, "KctLoader.dll");
        if (!File.Exists(host) || !File.Exists(loader)) return "kct_loader_missing";
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(host)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = directory
            };
            info.ArgumentList.Add("kct-inject");
            info.ArgumentList.Add(loader);
            using var process = System.Diagnostics.Process.Start(info);
            if (process is null) return "host_start_failed";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode == 0 && output.Contains("\"ok\":true", StringComparison.Ordinal))
            {
                _kernelTableLoaded = true;
                return null;
            }
            return ParseHostError(output) ?? "kct_inject_failed";
        }
        catch (OperationCanceledException) { return "host_response_timeout"; }
        catch (Exception) { return "host_start_failed"; }
    }

    private static string? ParseHostError(string output)
    {
        const string marker = "\"error\":\"";
        int start = output.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        int end = output.IndexOf('"', start);
        return end > start ? output[start..end] : null;
    }

    private async Task DisableCoreAsync(CancellationToken token)
    {
        await _core.SuspendAsync(token).ConfigureAwait(false);
        _settings.Update(config =>
        {
            config.ForeignSkinEnabled = false;
            if (config.SkinEngineMode == SkinEngineMode.Foreign) config.SkinEngineMode = SkinEngineMode.None;
        });
        RestorePreviousMode();
        _kernelTableLoaded = false;
        SetStatus("外服换肤已关闭。已加载的游戏内模块需要退出对局后才会释放。");
    }

    private void UseKernelRelay()
    {
        SkinCoreMode current = _core is ISkinCoreModeSelector selector ? selector.Mode : SkinCoreMode.Classic;
        if (current == SkinCoreMode.KernelRelay) return;
        _previousMode ??= current;
        ApplyMode(SkinCoreMode.KernelRelay);
    }

    private void RestorePreviousMode()
    {
        if (_previousMode is not { } previous) return;
        SkinCoreMode current = _core is ISkinCoreModeSelector selector ? selector.Mode : SkinCoreMode.Classic;
        if (current == previous) { _previousMode = null; return; }
        try
        {
            ApplyMode(previous);
            _previousMode = null;
        }
        catch (SkinCoreException) { /* 内核忙时保留原值，下次启停再恢复。 */ }
    }

    private void ApplyMode(SkinCoreMode mode)
    {
        switch (_core)
        {
            case NativeSkinCoreService native:
                native.SetMode(mode);
                break;
            case ISkinCoreModeSelector selector:
                selector.SetMode(mode);
                break;
            default:
                throw new SkinCoreException("core_mode_not_supported");
        }
    }

    private bool RefreshTarget(string? path)
    {
        // 留空表示自动检测；手动指定的目录只做严格校验，避免用户选错后被其它安装顶替。
        string? detected = string.IsNullOrWhiteSpace(path)
            ? ForeignSkinLocator.Detect()
            : ForeignSkinLocator.NormalizeGameDirectory(path);
        ForeignSkinTarget next = detected is null ? ForeignSkinTarget.Empty : ForeignSkinLocator.Describe(detected);
        lock (_sync) _target = next;
        return next.IsValid;
    }

    public async Task<SkinCoreReply> GetCatalogAsync(CancellationToken token = default)
    {
        // KCT 只在进入对局后才可能成功；每次读取皮肤前补一次注入尝试。
        if (Channel == SkinInjectionChannel.KernelCallbackTable && !_kernelTableLoaded)
        {
            string? problem = await InjectLoaderAsync(token).ConfigureAwait(false);
            if (problem is not null && problem != "game_window_not_found")
                SetStatus($"内核回调表注入失败（{problem}），请确认驱动已签名安装并以管理员运行。");
            Notify();
        }
        return await _core.GetCatalogAsync(token).ConfigureAwait(false);
    }

    public Task<SkinCoreReply> ApplyAsync(string session, string entryId, CancellationToken token = default) =>
        _core.ApplyAsync(session, entryId, token);

    public Task<SkinCoreReply> RestoreAsync(string session, CancellationToken token = default) =>
        _core.RestoreAsync(session, token);

    public void InvalidateSession() => _core.InvalidateSession();

    private void SetStatus(string status) { lock (_sync) _status = status; }

    private void Notify()
    {
        if (Changed is not { } handler) return;
        foreach (Action listener in handler.GetInvocationList())
            try { listener(); } catch { /* 界面必须容忍失效订阅。 */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Dispose();
    }
}
