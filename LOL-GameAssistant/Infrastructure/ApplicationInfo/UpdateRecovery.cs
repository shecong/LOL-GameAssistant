using System.Text;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

/// <summary>与 Updater.exe 共用更新事务约定。只读检查，恢复和备份处理均由更新器负责。</summary>
internal static class UpdateRecovery
{
    internal const string Marker = "active-job.txt";

    internal static void EnsureIdle(string installDirectory) => CheckStartup(installDirectory, null);

    internal static void CheckStartup(string installDirectory, string? confirmationToken)
    {
        string root = Path.Combine(installDirectory, ".update");
        if (!Exists(root))
        {
            if (confirmationToken != null) throw new IOException("缺少待确认的更新任务。");
            return;
        }
        UpdatePackageService.RejectReparsePoints(root);
        string? active = ReadControl(Path.Combine(root, Marker));
        if (active != confirmationToken)
            throw new IOException(active == null ? "待确认的更新标记已失效。" : "当前目录存在进行中或未恢复的更新。");

        // 即使断电导致标记丢失，也不能从只替换了一部分文件的目录启动或继续安装。
        bool confirming = false;
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(directory);
            if (!Guid.TryParseExact(name, "N", out _)) continue;
            UpdatePackageService.RejectReparsePoints(directory);
            string? state = ReadControl(Path.Combine(directory, "state.txt"));
            if (name == confirmationToken && state == "starting")
            {
                confirming = true;
                continue;
            }
            if (state is "ready" or "backing_up" or "completed" or "rolledback" or "failed") continue;
            if (state == null && !HasJournal(directory)) continue;
            throw new IOException($"更新任务 {name} 尚未完成或状态异常。");
        }
        if (confirmationToken != null && !confirming)
            throw new IOException("更新任务尚未进入启动确认阶段。");
    }

    // 日志和校验文件只剩任意一份，也不能将任务视为从未开始过。
    internal static bool HasJournal(string directory) =>
        Exists(Path.Combine(directory, "rollback.tsv")) || Exists(Path.Combine(directory, "rollback.sha256"));

    // File.Exists 会将无权访问也解释成“不存在”，这里仅允许真正缺失的路径。
    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static string? ReadControl(string path)
    {
        if (!Exists(path)) return null;
        UpdatePackageService.RejectReparsePoints(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is < 1 or > 64) throw new IOException("更新标记或状态文件已损坏。");
        Span<byte> data = stackalloc byte[(int)stream.Length];
        stream.ReadExactly(data);
        return Encoding.ASCII.GetString(data);
    }

    internal static FileStream Lock(string root)
    {
        string path = Path.Combine(root, "install.lock");
        UpdatePackageService.RejectReparsePoints(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    // 只在启动被拒绝时使用。遗留的空锁文件不代表还有更新器在运行。
    internal static bool IsLocked(string installDirectory)
    {
        try
        {
            string path = Path.Combine(installDirectory, ".update", "install.lock");
            UpdatePackageService.RejectReparsePoints(path);
            using var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) { return true; } // ERROR_SHARING_VIOLATION
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }
}
