using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class AppDownloadsControl : UserControl
{
    private readonly IUpdateReleaseService _updates;
    private readonly UiRequestScope _lifetime = new();
    private readonly AntdUI.Label _status = new() { Name = "AppDownloadVersion", Dock = DockStyle.Top, Height = 48, TextMultiLine = true };
    private readonly AntdUI.Button _check = new() { Name = "AppDownloadCheck", Text = "检查更新", Height = 38, AutoSize = true };
    private readonly Panel _transferHost = new() { Dock = DockStyle.Fill };
    private readonly DownloadLocationControl _releaseLocation = new("AppReleaseLocation", "助手下载安装地址");
    private readonly DownloadLocationControl _installLocation = new("AppInstallLocation", "当前安装目录", directory: true);
    private UpdateRelease? _shown;
    private AppUpdateTransferControl? _transfer;
    private bool _checking;

    internal bool IsInstalling => _transfer?.IsInstalling == true;

    internal AppDownloadsControl(IUpdateReleaseService updates)
    {
        _updates = updates;
        Dock = DockStyle.Fill;
        var uninstall = new AntdUI.Button { Name = "AppUninstall", Text = "卸载助手", AutoSize = true, Height = 38, Type = AntdUI.TTypeMini.Error };
        var maintenance = DownloadCenterForm.Actions(uninstall);
        Controls.AddRange([_transferHost, _releaseLocation, _installLocation, DownloadCenterForm.Actions(_check), _status, maintenance]);
        maintenance.Dock = DockStyle.Bottom;
        DownloadCenterForm.FitDownloadViewport(this, () => _transfer is null ? 0 :
            WindowLayout.LogicalWidth(this) < 640 ? 410 : 360);
        _releaseLocation.SetLocation("https://github.com/shecong/LOL-GameAssistant/releases/latest");
        _installLocation.SetLocation(AppContext.BaseDirectory);
        uninstall.Click += (_, _) => Uninstall();
        _status.Text = $"当前版本 {AppVersion.Current.ToString(3)}";
        _check.Click += async (_, _) => await CheckAsync();
        AppUpdateChecker.AvailabilityChanged += OnAvailabilityChanged;
        Load += (_, _) => ShowAvailable();
        Disposed += (_, _) =>
        {
            AppUpdateChecker.AvailabilityChanged -= OnAvailabilityChanged;
            _lifetime.Dispose();
        };
    }

    private void Uninstall()
    {
        if (_checking || _transfer?.IsBusy == true) return;
        try
        {
            var uninstaller = AppUninstall.Find(AppContext.BaseDirectory);
            if (uninstaller == null)
            {
                _status.Text = "当前目录没有注册的卸载程序。若使用便携版，退出助手后可删除该目录。";
                return;
            }
            if (DownloadLocationControl.Confirm(this, "卸载 sc助手",
                "启动安装包提供的卸载程序并退出助手？用户设置和已下载资源会保留。") &&
                AppUninstall.Start(uninstaller)) System.Windows.Forms.Application.Exit();
        }
        catch (Exception error) { _status.Text = "无法启动卸载程序：" + error.Message; }
    }

    private async Task CheckAsync()
    {
        if (_checking || _transfer?.IsBusy == true) return;
        _checking = true;
        _check.Loading = true;
        _status.Text = "正在检查助手更新…";
        try
        {
            var release = await _updates.GetLatestAsync(_lifetime.Token);
            if (IsDisposed) return;
            if (release == null) { _status.Text = "未获取到版本信息。"; return; }
            AppUpdateChecker.SetAvailableRelease(release);
            ShowAvailable();
            if (AppUpdateChecker.AvailableRelease == null)
                _status.Text = $"当前已是最新版本 ({AppVersion.Current.ToString(3)})";
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!IsDisposed) _status.Text = "检查更新失败：" + error.Message;
        }
        finally
        {
            _checking = false;
            if (!IsDisposed) _check.Loading = false;
        }
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(ShowAvailable);
        else ShowAvailable();
    }

    private void ShowAvailable()
    {
        if (IsDisposed || _transfer?.IsBusy == true) return;
        var release = AppUpdateChecker.AvailableRelease;
        _status.Text = release == null ? $"当前版本 {AppVersion.Current.ToString(3)}"
            : $"当前版本 {AppVersion.Current.ToString(3)} · 可更新至 {release.TagName}";
        if (_shown == release) return;
        _shown = release;
        _releaseLocation.SetLocation(release?.ReleaseUrl ?? "https://github.com/shecong/LOL-GameAssistant/releases/latest");
        _transfer?.Dispose();
        _transfer = null;
        if (release == null) { PerformLayout(); return; }
        _transfer = new AppUpdateTransferControl(release, new UpdatePackageService(),
            installerAddressChanged: address => _releaseLocation.SetLocation(address));
        _transferHost.Controls.Add(_transfer);
        PerformLayout();
        UiTheme.Apply(_transfer);
        DownloadCenterForm.ApplySurface(_transfer, UiTheme.Palette);
        UiLanguage.Refresh(_transfer);
    }
}
