using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Application.Skins;

/// <summary>Skin pages share engine ownership, never catalog or selection state.</summary>
public sealed class SkinEngineCoordinator(ISkinCoreService memory, ICslolSkinService files,
    IApplicationSettingsStore settings, Func<bool> gameRunning, IForeignSkinService? foreign = null,
    Action? stopPatch = null, Func<bool>? inGameSkinSupported = null) : ISkinEngineCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<bool> _inGameSkinSupported = inGameSkinSupported ?? (() => WindowsInGameSkinSupport.IsSupported);

    public event Action? Changed;

    public bool IsEnabled(SkinEngineMode mode) => mode switch
    {
        SkinEngineMode.Memory => settings.Load().SkinEngineMode == SkinEngineMode.Memory && memory.Enabled,
        // 文件引擎的启停进程由 CSLOL 自己持有，这里只以保存的模式为准（保持原有语义）。
        SkinEngineMode.File => settings.Load().SkinEngineMode == SkinEngineMode.File,
        // 落盘引擎没有常驻进程：开关状态就是保存的模式。
        SkinEngineMode.Patch => settings.Load().SkinEngineMode == SkinEngineMode.Patch,
        // 外服换肤同样走落盘引擎：开关状态由服务自己维护（模式 + 目录 + 标志）。
        SkinEngineMode.Foreign => foreign?.Enabled == true,
        _ => false
    };

    public async Task SelectAsync(SkinEngineMode mode, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await SelectCoreAsync(mode, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); Notify(); }
    }

    public async Task SetEnabledAsync(SkinEngineMode mode, bool enabled, CancellationToken token = default)
    {
        if (mode == SkinEngineMode.None || !Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        // Windows 10 及以下游戏内换肤没有效果：任何入口都不能开启内存换肤，提示改用游戏外换肤。
        if (enabled && mode == SkinEngineMode.Memory && !_inGameSkinSupported())
            throw new InvalidOperationException(WindowsInGameSkinSupport.UnsupportedMessage);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                if (mode == SkinEngineMode.Foreign && foreign?.Enabled == true) return;
                await SelectCoreAsync(mode, token).ConfigureAwait(false);
                if (mode == SkinEngineMode.Memory)
                {
                    memory.SetEnabled(true);
                    settings.Update(config => config.SkinCoreEnabled = true);
                }
                else if (mode == SkinEngineMode.Foreign)
                {
                    if (foreign is null) throw new InvalidOperationException("外服换肤组件未初始化");
                    try { await foreign.SetEnabledAsync(true, token).ConfigureAwait(false); }
                    catch
                    {
                        // 旧进程已经停止，失败时不能只改回旧模式并假装它还在运行。
                        SaveMode(SkinEngineMode.None);
                        throw;
                    }
                }
            }
            else
            {
                // Turning an inactive page off must never disable the active page.
                if (settings.Load().SkinEngineMode != mode) return;
                // Stopping CSLOL only stops our overlay process; allow recovery even when the game has no window.
                if (mode == SkinEngineMode.File) await StopFilesAsync().ConfigureAwait(false);
                if (mode == SkinEngineMode.Patch) stopPatch?.Invoke();
                if (mode == SkinEngineMode.Foreign && foreign is not null)
                    await foreign.SetEnabledAsync(false, token).ConfigureAwait(false);
                await memory.SuspendAsync(token).ConfigureAwait(false);
                SaveMode(SkinEngineMode.None);
            }
        }
        finally { _gate.Release(); Notify(); }
    }

    private async Task SelectCoreAsync(SkinEngineMode mode, CancellationToken token)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == SkinEngineMode.Foreign && foreign is null) throw new InvalidOperationException("外服换肤组件未初始化");
        var current = settings.Load().SkinEngineMode;
        bool needsRestore = foreign is IForeignSkinState { NeedsRestore: true };
        bool otherEnginesOff = (mode == SkinEngineMode.Memory || !memory.Enabled)
            && (mode == SkinEngineMode.File || !files.IsRunning)
            && (mode == SkinEngineMode.Foreign || (foreign?.Enabled != true && !needsRestore));
        if (mode == SkinEngineMode.Foreign && foreign?.Available != true)
            throw new InvalidOperationException("请先选择可用的 Riot 外服安装目录。");
        if (current == mode && otherEnginesOff) return;
        // The native feature can be toggled during a match when the file engine is off.
        bool nativeFromOff = mode == SkinEngineMode.Memory && current == SkinEngineMode.None && otherEnginesOff;
        if (gameRunning() && !nativeFromOff) throw new InvalidOperationException("请先退出对局，再切换换肤模式");
        if (mode == SkinEngineMode.File && !files.IsAvailable) throw new InvalidOperationException("游戏外换肤组件或资源缺失");
        if (mode != SkinEngineMode.Foreign && (current == SkinEngineMode.Foreign || needsRestore))
        {
            if (foreign is null) throw new InvalidOperationException("外服换肤组件未初始化，无法确认还原状态。");
            await foreign.SetEnabledAsync(false, token).ConfigureAwait(false);
            if (foreign is IForeignSkinState { NeedsRestore: true })
                throw new InvalidOperationException("外服文件仍待还原，暂不能切换换肤模式。");
        }
        if (mode != SkinEngineMode.File) await StopFilesAsync().ConfigureAwait(false);
        await memory.SuspendAsync(token).ConfigureAwait(false);
        SaveMode(mode);
    }

    private async Task StopFilesAsync()
    {
        var stopped = await files.StopAsync().ConfigureAwait(false);
        if (!stopped.Ok || files.IsRunning) throw new InvalidOperationException("游戏外换肤尚未停止：" + stopped.Message);
    }

    private void SaveMode(SkinEngineMode mode)
    {
        settings.Update(config =>
        {
            config.SkinEngineMode = mode;
            config.SkinCoreEnabled = false;
            config.UnlimitedZoomEnabled = false;
            config.RankBorderAutoApplyEnabled = false;
            if (mode != SkinEngineMode.Foreign) config.ForeignSkinEnabled = false;
        });
    }

    private void Notify()
    {
        if (Changed == null) return;
        foreach (Action listener in Changed.GetInvocationList()) { try { listener(); } catch { /* A disposed view must not interrupt engine cleanup. */ } }
    }
}

public interface ISkinEngineCoordinator
{
    event Action? Changed;

    bool IsEnabled(SkinEngineMode mode);

    Task SetEnabledAsync(SkinEngineMode mode, bool enabled, CancellationToken token = default);

    Task SelectAsync(SkinEngineMode mode, CancellationToken token = default);
}
