using System.Diagnostics;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 反作弊存在性探测。Vanguard 常驻后，任何用户态注入（窗口钩子、远程线程、APC）都会被
/// 内核层剥夺句柄或拒绝加载，外服换肤页需要先把这件事说清楚，而不是让用户看到注入失败。
/// </summary>
internal static class ForeignSkinGuard
{
    /// <summary>vgc（用户态服务）/ vgk（内核驱动）任一在跑即视为 Vanguard 生效。</summary>
    internal static bool VanguardActive()
    {
        try
        {
            return Process.GetProcessesByName("vgc").Length > 0
                || Process.GetProcessesByName("vgk").Length > 0
                || Process.GetProcessesByName("vgtray").Length > 0;
        }
        catch (Exception) { return false; }
    }
}
