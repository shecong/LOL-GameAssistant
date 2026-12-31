using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal static class SkinModeWarning
{
    private const string Memory = "近期检测封号严重，请关闭选人页解锁功能，尽量使用游戏外换肤模式。";
    private const string File = "近期检测封号严重，请关闭选人页解锁功能，在助手中应用皮肤。";

    internal static bool Confirm(Control owner, SkinEngineMode mode) => mode switch
    {
        SkinEngineMode.Memory => DownloadLocationControl.Confirm(owner, UiLanguage.T("内存换肤风险提示"), UiLanguage.T(Memory)),
        SkinEngineMode.File => DownloadLocationControl.Confirm(owner, UiLanguage.T("游戏外换肤风险提示"), UiLanguage.T(File)),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    // 仅在用户主动打开时确认。配置回显和模式同步仍由原有 CheckedChanged 路径处理。
    internal static void BindSwitch(AntdUI.Switch toggle, Func<bool> confirm)
    {
        toggle.AutoCheck = false;
        toggle.Click += (_, _) =>
        {
            if (toggle.IsDisposed || !toggle.Enabled) return;
            bool enable = !toggle.Checked;
            if (enable && !confirm()) return;
            if (!toggle.IsDisposed && toggle.Enabled) toggle.Checked = enable;
        };
    }
}
