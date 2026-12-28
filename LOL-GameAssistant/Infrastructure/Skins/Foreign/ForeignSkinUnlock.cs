using LOL_GameAssistant.Infrastructure.Pengu;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 外服选人页解锁：不再替换客户端插件包，改由国际区 Pengu Loader 的插件层完成
/// （改写 <c>/lol-champ-select/v1/skin-carousel-skins</c> 响应 + 拦截锁定皮肤按钮 + 上报选肤意图）。
/// 外服换肤开关打开时一并确保：Loader 已准备、IFEO 已激活、视觉插件在位、插件层解锁已打开。
/// </summary>
internal static class ForeignSkinUnlock
{
    internal sealed record Result(bool Ready, bool RestartNeeded, string Message);

    internal static Result Ensure(string? gamePath)
    {
        string? client = ClientPluginUnlock.ResolveClientDirectory(gamePath);
        if (client is null) return new(false, false, "未找到外服客户端目录，选人页解锁未启用。");
        PenguRegionalLoader loader = PenguRegionalLoaders.International;
        try
        {
            if (!loader.EnsurePrepared(out string prepared)) return new(false, false, prepared);
            if (loader.Activation.Activated != true && !loader.TryActivate(client, out string activated))
                return new(false, false, activated);
            if (!loader.SetUnlock(true, out string unlock)) return new(false, false, unlock);
            return new(true, ClientRestartPolicy.IsClientRunning(), "选人页解锁：Pengu 插件层已就绪。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Security.SecurityException or ArgumentException)
        {
            return new(false, false, "选人页解锁未启用：" + error.Message);
        }
    }
}
