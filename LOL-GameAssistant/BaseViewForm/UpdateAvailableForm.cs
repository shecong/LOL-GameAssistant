using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>独立窗口复用下载中心的更新操作控件。</summary>
internal sealed class UpdateAvailableForm : BorderlessAntdWindow
{
    internal const string QqGroupNumber = "1067459719";
    internal const string QqGroupUrl = "mqqapi://card/show_pslcard?src_type=internal&version=1&uin="
        + QqGroupNumber + "&card_type=group&source=qrcode";

    internal UpdateAvailableForm(UpdateRelease release, Action<string>? openUrl = null, UpdatePackageService? packageService = null)
    {
        Text = UiLanguage.IsEnglish ? "Update available" : "发现新版本";
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(680, 440);
        MinimumSize = new Size(580, 360);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = new Font(UiMetrics.FontFamily, 10);
        var transfer = new AppUpdateTransferControl(release, packageService ?? new(), openUrl, this);
        Controls.Add(transfer);
        FormClosing += (_, e) => { if (transfer.IsInstalling) e.Cancel = true; };
        AntdWindowChrome.AddHeader(this);
        UiTheme.Apply(this);
    }

    /// <summary>非模态窗口显式按主窗口居中，并避免超出当前屏幕工作区。</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Owner is { IsDisposed: false } owner)
        {
            Location = new Point(owner.Left + (owner.Width - Width) / 2,
                owner.Top + (owner.Height - Height) / 2);
            WindowLayout.FitToWorkingArea(this);
        }
    }
}