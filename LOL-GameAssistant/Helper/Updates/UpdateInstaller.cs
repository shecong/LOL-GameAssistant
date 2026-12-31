using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using System.Diagnostics;
using System.Text;

namespace LOL_GameAssistant.Helper;

internal static class UpdateInstaller
{
    private static volatile bool _handingOff;
    internal static bool IsHandingOff => _handingOff;

    public static async Task LaunchAsync(PreparedUpdate update)
    {
        using var operation = UpdatePackageService.BeginOperation();
        string installRoot = LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot;
        string root = Path.Combine(installRoot, ".update");
        if (!Guid.TryParseExact(update.Token, "N", out _) ||
            !string.Equals(Path.GetFullPath(update.Directory), Path.Combine(root, update.Token), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(update.JobPath), Path.Combine(root, update.Token, "job.ini"), StringComparison.OrdinalIgnoreCase))
            throw new IOException("更新任务不属于当前安装目录。");

        string runner = Path.Combine(update.Directory, "runner", "Updater.exe");
        UpdatePackageService.RejectReparsePoints(runner);
        UpdatePackageService.RejectReparsePoints(update.JobPath);
        string active = Path.Combine(root, UpdateRecovery.Marker);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset,
            "Local\\LOLGameAssistant.Update.Ready." + update.Token, out bool created);
        if (!created) throw new IOException("此更新任务已在交接中。");

        Process? process = null;
        bool published = false;
        _handingOff = true;
        try
        {
            // 只在发布标记时持有目录锁。启动 runner 前必须释放，交接后由它接管锁。
            using (UpdateRecovery.Lock(root))
            {
                UpdateRecovery.EnsureIdle(installRoot);
                if (UpdateRecovery.ReadControl(Path.Combine(update.Directory, "state.txt")) != null)
                    throw new IOException("此更新任务已经执行，请重新下载。");
                PublishMarker(active, update.Token);
                published = true;
            }

            var start = new ProcessStartInfo(runner)
            {
                UseShellExecute = false,
                WorkingDirectory = update.Directory
            };
            start.ArgumentList.Add("--job");
            start.ArgumentList.Add(update.JobPath);
            process = Process.Start(start) ?? throw new IOException("无法启动更新器。");
            bool accepted = await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(15)));
            if (!accepted || process.HasExited) throw new IOException("更新器未就绪，当前程序将继续运行。请查看更新日志。");
        }
        catch
        {
            // 主进程尚未退出，更新器还不能替换文件。只处理本次持有的 runner 和标记。
            if (process is { HasExited: false })
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
            }
            if (published)
            {
                using var lease = UpdateRecovery.Lock(root);
                if (UpdateRecovery.ReadControl(active) == update.Token &&
                    UpdateRecovery.ReadControl(Path.Combine(update.Directory, "state.txt")) == null &&
                    !UpdateRecovery.HasJournal(update.Directory))
                    File.Delete(active);
            }
            throw;
        }
        finally
        {
            _handingOff = false;
            process?.Dispose();
        }
    }

    private static void PublishMarker(string active, string token)
    {
        string temporary = active + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.ASCII.GetBytes(token));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, active, overwrite: false);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.WriteException(ex); }
            throw;
        }
    }

    internal static bool TryBeginStartup(out EventWaitHandle? confirmation, out string error) =>
        TryBeginStartup(LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot, Environment.GetCommandLineArgs(), out confirmation, out error);

    internal static bool TryBeginStartup(string installDirectory, string[] args, out EventWaitHandle? confirmation, out string error)
    {
        confirmation = null;
        error = "";
        try
        {
            int index = Array.IndexOf(args, "--update-confirm");
            string? token = index < 0 ? null : args.ElementAtOrDefault(index + 1);
            if (index >= 0 && !Guid.TryParseExact(token, "N", out _))
                throw new IOException("更新启动参数不完整。");
            UpdateRecovery.CheckStartup(installDirectory, token);
            if (token != null && !EventWaitHandle.TryOpenExisting("Local\\LOLGameAssistant.Update.Confirm." + token, out confirmation))
                throw new IOException("未找到等待启动确认的更新器。");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            error = ex.Message + "\n请等待正在进行的更新完成。若更新已中断，请关闭助手并运行当前目录下的 Updater.exe 恢复。";
            return false;
        }
    }
}
