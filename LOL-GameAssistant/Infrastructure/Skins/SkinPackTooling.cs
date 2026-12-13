using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 皮肤包生成与历史清理的共用实现：换肤页和下载中心都调这里，避免两套逻辑。
/// </summary>
public static class SkinPackTooling
{
    public static string CslolRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "Cslol");
    public static string LocalPacksDirectory => PackAudit.Selected(CslolRoot) ?? Path.Combine(CslolRoot, "local-packs");

    /// <summary>本地生成全部英雄的皮肤包（C# 管线，不再依赖 Python）。</summary>
    public static async Task<int> GenerateAsync(Action<string>? report = null, Action<int, int>? progress = null,
        CancellationToken token = default, Action<SkinPackGenerationProgress>? details = null, bool force = false, string? champion = null, string? game = null)
    {
        string gamePath = game ?? ResolveGamePath();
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
            return document.RootElement.TryGetProperty("CslolGamePath", out JsonElement value)
                ? value.GetString() ?? "" : "";
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>删除可再生的历史目录与实验备份，返回删除项数与释放字节数。</summary>
    public static (int Removed, long Freed) CleanupHistory(Action<string>? report = null, Action<int, int>? progress = null)
    {
        long freed = 0;
        int removed = 0;
        string[] stages = ["profiles", "cache", "overlay-cache", "game-index-mirrors"];
        int total = stages.Length + 1;
        int step = 0;
        foreach (string name in stages)
        {
            string path = Path.Combine(CslolRoot, name);
            if (!Directory.Exists(path)) continue;
            long size = DirectorySize(path);
            try
            {
                Directory.Delete(path, true);
                freed += size;
                removed++;
                report?.Invoke($"已删除 {name}（{size / 1048576d:F0} MB）");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                report?.Invoke($"删除 {name} 失败：{error.Message}");
            }
            step++;
            progress?.Invoke(step, total);
        }
        string packs = Path.Combine(CslolRoot, "local-packs");
        if (Directory.Exists(packs))
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(packs, "*.bak", SearchOption.AllDirectories))
                {
                    try { long size = new FileInfo(file).Length; File.Delete(file); freed += size; removed++; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                foreach (string directory in Directory.EnumerateDirectories(packs))
                {
                    if (!Path.GetFileName(directory).StartsWith("PROJECT-", StringComparison.OrdinalIgnoreCase)) continue;
                    long size = DirectorySize(directory);
                    try { Directory.Delete(directory, true); freed += size; removed++; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        progress?.Invoke(step + 1, total);
        return (removed, freed);
    }

    public static long DirectorySize(string path)
    {
        long size = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                try { size += new FileInfo(file).Length; } catch (IOException) { }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return size;
    }
}
