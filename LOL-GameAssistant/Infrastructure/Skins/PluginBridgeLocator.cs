using LOL_GameAssistant.Infrastructure.Pengu;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 定位客户端插件（视觉插件）的状态目录：<c>runtime.json</c> / <c>skin-intent.json</c> / <c>modes.json</c> 都在这里。
///
/// 不能只信 <c>session.json</c>：Loader 可能由别处激活、切换区域时会话会被清掉，此时
/// <see cref="PenguRegionalLoaders.ActivePluginsDirectory"/> 返回 null，意图文件就永远读不到
/// （实测外服插件每 10 秒写一次 runtime.json，助手却一直在看全局目录）。
/// 这里按“runtime.json 最新”在候选目录里选，找不到再退回主候选。
/// </summary>
internal static class PluginBridgeLocator
{
    internal const string PluginFolder = "lol-game-assistant-visuals";
    internal const string RuntimeFile = "runtime.json";

    internal static string? Resolve(Func<string?> primary)
    {
        string? best = null;
        DateTime bestAt = DateTime.MinValue;
        foreach (string? candidate in Candidates(primary))
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            string file = Path.Combine(candidate, PluginFolder, RuntimeFile);
            DateTime at;
            try
            {
                if (!File.Exists(file)) continue;
                at = File.GetLastWriteTimeUtc(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (at <= bestAt) continue;
            best = candidate;
            bestAt = at;
        }
        if (best is not null) return best;
        // 还没有任何心跳：退回有插件目录的候选，交给调用方判断文件是否存在。
        foreach (string? candidate in Candidates(primary))
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                if (Directory.Exists(Path.Combine(candidate, PluginFolder))) return candidate;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return SafeInvoke(primary);
    }

    private static IEnumerable<string?> Candidates(Func<string?> primary)
    {
        yield return SafeInvoke(primary);
        yield return SafeActiveDirectory();
        yield return SafePluginsDirectory(PenguRegionalLoaders.International);
        yield return SafePluginsDirectory(PenguRegionalLoaders.China);
    }

    private static string? SafeInvoke(Func<string?> primary)
    {
        try { return primary(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? SafeActiveDirectory()
    {
        try { return PenguRegionalLoaders.ActivePluginsDirectory(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? SafePluginsDirectory(PenguRegionalLoader loader)
    {
        try { return loader.PluginsDirectory; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
