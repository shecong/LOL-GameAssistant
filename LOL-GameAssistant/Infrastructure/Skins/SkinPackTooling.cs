using LOL_GameAssistant.Application.Skins;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 皮肤包生成与历史清理的共用实现：换肤页和下载中心都调这里，避免两套逻辑。
/// </summary>
public static class SkinPackTooling
{
    public static string CslolRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "Cslol");
    public static string LocalPacksDirectory
    {
        get
        {
            try { return PackAudit.Selected(CslolRoot) ?? Path.Combine(CslolRoot, "local-packs"); }
            catch (Exception error) when (CslolSkinService.IsResourceError(error)) { return Path.Combine(CslolRoot, "verified-packs"); }
        }
    }

    /// <summary>本地生成全部英雄的皮肤包（C# 管线，不再依赖 Python）。</summary>
    public static async Task<int> GenerateAsync(Action<string>? report = null, Action<int, int>? progress = null,
        CancellationToken token = default, Action<SkinPackGenerationProgress>? details = null, bool force = false, string? champion = null, string? game = null)
    {
        string gamePath = game is null ? ResolveGamePath() : FileSkinGamePath.Resolve(game, null) ?? "";
        if (gamePath.Length == 0) throw new InvalidOperationException("还没有设置游戏目录（高级功能 → 游戏外换肤）");
        SkinPackBuilder.Outcome outcome = await SkinPackBuilder.BuildAsync(gamePath, report, progress, 0, token, details, champion, force)
            .ConfigureAwait(false);
        return outcome.Failed == 0 ? 0 : 1;
    }

    /// <summary>从助手设置里读游戏目录。</summary>
    public static string ResolveGamePath()
    {
        string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "settings.json");
        try
        {
            if (!File.Exists(settings)) return "";
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(settings));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return "";
            string? configured = null, client = null;
            foreach (var item in document.RootElement.EnumerateObject())
            {
                if (item.Value.ValueKind != JsonValueKind.String) continue;
                if (item.Name.Equals("CslolGamePath", StringComparison.OrdinalIgnoreCase)) configured = item.Value.GetString();
                if (item.Name.Equals("GameClientPath", StringComparison.OrdinalIgnoreCase)) client = item.Value.GetString();
            }
            return FileSkinGamePath.Resolve(configured, client) ?? "";
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>删除可再生的历史目录与实验备份，返回删除项数与释放字节数。</summary>
    public static (int Removed, long Freed) CleanupHistory(Action<string>? report = null, Action<int, int>? progress = null)
    {
        var result = CleanupHistoryDetailed(null, progress, report);
        if (!result.Succeeded) report?.Invoke(result.Message);
        return (result.Removed, result.Freed);
    }

    internal readonly record struct CleanupResult(int Removed, long Freed, bool Succeeded, string Message);

    internal static CleanupResult CleanupHistoryDetailed(ICslolSkinService? files, Action<int, int>? progress = null,
        Action<string>? report = null)
    {
        if (files?.IsRunning == true || CslolSkinService.IsGameRunning())
            return new(0, 0, false, "已跳过清理，请先退出对局并停止游戏外换肤。");
        FileStream lease;
        try
        {
            OptionalCslolSkinService.EnsureRegularPath(Path.Combine(CslolRoot, "verified-packs", "build.lock"));
            lease = CslolSkinService.OpenLibraryLease(CslolRoot, exclusive: true);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            return new(0, 0, false, "已跳过清理，换肤资源正在使用或维护中。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(0, 0, false, "无法锁定清理目录：" + error.Message);
        }
        using (lease) return CleanUnusedFiles(report, progress);
    }

    private static CleanupResult CleanUnusedFiles(Action<string>? report, Action<int, int>? progress)
    {
        int removed = 0, failed = 0;
        long freed = 0;
        string? firstError = null;
        void Failed(string path, Exception error)
        {
            failed++;
            string message = $"{Path.GetFileName(path)}：{error.Message}";
            firstError ??= message;
            report?.Invoke(message);
        }

        void Remove(string path, bool directory)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("已跳过链接");
                long size = directory ? DirectorySize(path) : new FileInfo(path).Length;
                if (directory) Directory.Delete(path, true);
                else File.Delete(path);
                freed += size;
                removed++;
                report?.Invoke($"已删除 {Path.GetFileName(path)}（{size / 1048576d:F0} MB）");
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Failed(path, error); }
        }

        string[] stages = ["profiles", "cache", "overlay-cache", "game-index-mirrors"];
        int total = stages.Length + 1;
        for (int i = 0; i < stages.Length; i++)
        {
            Remove(Path.Combine(CslolRoot, stages[i]), true);
            progress?.Invoke(i + 1, total);
        }
        string packs = Path.Combine(CslolRoot, "local-packs");
        try
        {
            if ((File.GetAttributes(packs) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("已跳过链接");
            foreach (string file in Directory.EnumerateFiles(packs, "*.bak", Tree)) Remove(file, false);
            foreach (string directory in Directory.EnumerateDirectories(packs, "PROJECT-*")) Remove(directory, true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Failed(packs, error); }
        progress?.Invoke(total, total);
        string summary = $"已清理 {removed} 项，释放 {freed / 1048576d:F0} MB";
        if (failed > 0) return new(removed, freed, false, $"{summary}，{failed} 项未清理。{firstError}");
        return new(removed, freed, true, removed == 0 ? "没有需要清理的历史文件。" : summary);
    }

    private static readonly EnumerationOptions Tree = new()
        { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

    public static long DirectorySize(string path)
    {
        long size = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(path, "*", Tree))
                try { size += new FileInfo(file).Length; } catch (IOException) { }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return size;
    }
}
