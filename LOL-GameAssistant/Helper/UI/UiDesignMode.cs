using System.ComponentModel;

namespace LOL_GameAssistant.Helper;

internal static class UiDesignMode
{
    internal static bool IsActive(Control? control = null)
    {
        // 构造期间还没有 Site，嵌套控件也可能只有父容器由设计器托管。
        if (LicenseManager.UsageMode == LicenseUsageMode.Designtime) return true;
        for (var current = control; current != null; current = current.Parent)
            if (current.Site?.DesignMode == true) return true;
        return false;
    }
}
