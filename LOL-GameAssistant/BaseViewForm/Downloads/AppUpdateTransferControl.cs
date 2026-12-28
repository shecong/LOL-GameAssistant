using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using System.Diagnostics;
using ComboBox = AntdUI.Select;
using Panel = AntdUI.Panel;
using ProgressBar = AntdUI.Progress;
using TextBox = AntdUI.Input;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class AppUpdateTransferControl : UserControl
{
    private readonly CancellationTokenSource _downloadLifetime = new();
    private CancellationTokenSource? _request;
    private PreparedUpdate? _prepared;
    private bool _downloading;
    private bool _installing;
    internal bool IsInstalling => _installing;
    internal bool IsBusy => _downloading || _installing;

    internal AppUpdateTransferControl(UpdateRelease release, UpdatePackageService packageService,
        Action<string>? openUrl = null, Form? window = null, Action<string>? installerAddressChanged = null)
    {
        Dock = DockStyle.Fill;
        bool popup = window != null;
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = Padding.Empty,
            ColumnCount = 1,
            RowCount = popup ? 4 : 6
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (popup)
        {
            content.RowStyles[2].Height = 0;
            content.Controls.Add(new Label
            {
                Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(22, 0, 12, 16),
                Text = UiLanguage.IsEnglish
                    ? $"Current v{AppVersion.Current.ToString(3)}   ·   Choose when to restart after downloading."
                    : $"当前版本 v{AppVersion.Current.ToString(3)}   ·   下载完成后可自行选择重启时间"
            }, 0, 0);
            content.Controls.Add(new UpdateHistoryView(release), 0, 1);
        }
        else
        {
            var version = new AntdUI.Label
            {
                Dock = DockStyle.Top,
                Text = UiLanguage.IsEnglish
                    ? $"New version: {release.TagName} (current: {AppVersion.Current.ToString(3)})\nUpdating is optional. Choose a download source or QQ group {UpdateAvailableForm.QqGroupNumber}."
                    : $"发现新版本 {release.TagName}，当前版本 {AppVersion.Current.ToString(3)}\n可选择下载源，或加入 QQ 群 {UpdateAvailableForm.QqGroupNumber} 获取。更新可稍后进行。"
            };
            content.Controls.Add(version, 0, 0);
            DownloadCenterForm.WrapDownloadText(version, 34);
            content.Controls.Add(new TextBox
            {
                Name = "UpdateReleaseNotes",
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                AutoScroll = true,
                Margin = new Padding(0, 12, 0, 12),
                Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                    ? (UiLanguage.IsEnglish ? "No release notes provided." : "此版本未提供更新说明。")
                    : release.ReleaseNotes.ReplaceLineEndings(Environment.NewLine)
            }, 0, 1);
        }
        var transfer = new Panel { Dock = DockStyle.Fill };
        var transferStatus = new AntdUI.Label
        {
            Name = "UpdateDownloadStatus",
            Dock = DockStyle.Fill,
            TextMultiLine = true,
            Text = UiLanguage.IsEnglish ? "Download first, then choose when to restart and install."
                : "先下载并校验，完成后可选择重启安装；下载期间可继续使用。"
        };
        transfer.Controls.Add(transferStatus);
        ProgressBar? transferProgress = null;
        UpdateDownloadMeter? meter = null;
        if (popup)
        {
            transfer.Margin = new Padding(22, 4, 22, 0);
            meter = new UpdateDownloadMeter();
            transfer.Controls.Add(meter);
            meter.BringToFront();
        }
        else
        {
            transferProgress = new ProgressBar { Dock = DockStyle.Bottom, Height = 12 };
            transfer.Controls.Add(transferProgress);
        }
        content.Controls.Add(transfer, 0, 2);
        void ShowStatus(bool downloading = false)
        {
            if (meter == null) return;
            if (!downloading) meter.Reset();
            transferStatus.Visible = !downloading;
            content.RowStyles[2].Height = LogicalToDeviceUnits(downloading ? 76 : 56);
        }

        var source = new ComboBox { Name = "UpdateDownloadSource", List = true, DropDownArrow = true, Width = 190, Height = 36 };
        if (release.ServerManifestUrl != null) source.Items.Add(UiLanguage.IsEnglish ? "Server download" : "服务器下载");
        source.Items.Add(UiLanguage.IsEnglish ? "GitHub download" : "GitHub 下载");
        source.SelectedIndex = release.ServerManifestUrl != null && !release.PreferServerDownload ? 1 : 0;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        var autoUpdate = new AntdUI.Button { Name = "DownloadAndInstallUpdate", Text = UiLanguage.IsEnglish ? "Download update" : "下载更新", AutoSize = true, Height = 40, Type = AntdUI.TTypeMini.Primary, Enabled = false };
        var download = new AntdUI.Button { Name = "DownloadUpdate", Text = UiLanguage.IsEnglish ? "GitHub download" : "GitHub 下载", AutoSize = true, Height = 40 };
        var group = new AntdUI.Button { Name = "GetUpdateFromQq", Text = UiLanguage.IsEnglish ? "Get via QQ group" : "QQ群获取", AutoSize = true, Height = 40 };
        download.Click += (_, _) => Open(release.ReleaseUrl);
        group.Click += (_, _) => Open(UpdateAvailableForm.QqGroupUrl);
        if (window != null)
        {
            var later = new AntdUI.Button { Name = "UpdateLater", Text = UiLanguage.IsEnglish ? "Later" : "稍后再说", AutoSize = true, Height = 40 };
            later.Click += (_, _) => window.Close();
            window.CancelButton = later;
            source.Width = 158;
            download.Text = "GitHub ↗";
            group.Text = UiLanguage.IsEnglish ? "QQ group" : "QQ群获取";
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1,
                Margin = new Padding(16, 9, 16, 10)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            source.Anchor = download.Anchor = group.Anchor = AnchorStyles.Left;
            actions.Controls.AddRange([later, autoUpdate]);
            actions.WrapContents = false;
            actions.Margin = Padding.Empty;
            footer.Controls.Add(source, 0, 0);
            footer.Controls.Add(download, 1, 0);
            footer.Controls.Add(group, 2, 0);
            footer.Controls.Add(actions, 3, 0);
            content.Controls.Add(footer, 0, 3);
        }
        else
        {
            var sourceRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 6, 0, 8) };
            sourceRow.Controls.Add(new AntdUI.Label
            {
                Text = UiLanguage.IsEnglish ? "Download source:" : "下载源：",
                AutoSize = true, Margin = new Padding(0, 6, 8, 0)
            });
            sourceRow.Controls.Add(source);
            content.Controls.Add(sourceRow, 0, 3);
            actions.Controls.AddRange([autoUpdate, download, group]);
            var address = new DownloadLocationControl("AppUpdateDownloadLocation", UiLanguage.IsEnglish ? "Full portable ZIP" : "便携完整包地址");
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, address.Height));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.Controls.Add(address, 0, 4);
            content.Controls.Add(actions, 0, 5);
            source.SelectedIndexChanged += (_, _) => _ = RefreshAddressAsync();
            _ = RefreshAddressAsync();
            async Task RefreshAddressAsync()
            {
                try
                {
                    bool server = release.ServerManifestUrl != null && source.SelectedIndex == 0;
                    string package = server ? UpdatePlatform.Package(UpdatePlatform.Current) : UpdatePlatform.PublicPortable;
                    address.SetLocation(UpdatePackageService.AssetUrl(release, package, server).AbsoluteUri);
                    string installer = server ? UpdatePlatform.LegacyInstaller(release.Version) : UpdatePlatform.PublicInstaller;
                    installerAddressChanged?.Invoke(UpdatePackageService.AssetUrl(release, installer, server).AbsoluteUri);
                    if (server) return;
                    var links = await packageService.GithubDownloadLinksAsync(release, _downloadLifetime.Token);
                    if (IsDisposed || Disposing || (release.ServerManifestUrl != null && source.SelectedIndex == 0)) return;
                    address.SetLocation(links.Portable.AbsoluteUri);
                    installerAddressChanged?.Invoke(links.Installer.AbsoluteUri);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException)
                {
                    // 直链预览失败时仍可使用原始文件名，自动更新另行校验。
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or PlatformNotSupportedException)
                {
                    if (IsDisposed || Disposing || (release.ServerManifestUrl != null && source.SelectedIndex == 0)) return;
                    address.SetLocation(release.ReleaseUrl);
                    installerAddressChanged?.Invoke(release.ReleaseUrl);
                }
            }
        }
        Controls.Add(content);
        Load += async (_, _) =>
        {
            autoUpdate.Enabled = source.Enabled = false;
            transferStatus.Text = UiLanguage.IsEnglish ? "Checking downloaded update…" : "正在检查已下载的更新包…";
            try
            {
                _prepared = await packageService.TryRestoreAsync(release, null, _downloadLifetime.Token);
                if (IsDisposed) return;
                if (_prepared != null) ShowPrepared();
                else transferStatus.Text = UiLanguage.IsEnglish ? "Download first, then choose when to restart and install."
                    : "先下载并校验，完成后可选择重启安装；已完成的下载会保留。";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                RuntimeDiagnostics.WriteException(ex);
                if (!IsDisposed)
                {
                    ShowStatus();
                    transferStatus.Text = "未能恢复本地更新包，可重新下载：" + ex.Message;
                }
            }
            finally
            {
                if (!IsDisposed) { autoUpdate.Enabled = true; source.Enabled = _prepared == null; }
            }
        };
        autoUpdate.Click += async (_, _) =>
        {
            if (_downloading) { _request?.Cancel(); return; }
            if (_installing) return;
            try
            {
                if (_prepared == null)
                {
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(_downloadLifetime.Token);
                    _request = request;
                    _downloading = true;
                    source.Enabled = false;
                    autoUpdate.Text = UiLanguage.IsEnglish ? "Cancel download" : "取消下载";
                    ShowStatus(downloading: true);
                    meter?.Report(new(0, 0, UiLanguage.IsEnglish ? "Connecting…" : "正在连接下载源…"));
                    var progress = new Progress<UpdateDownloadProgress>(value =>
                    {
                        if (IsDisposed || !ReferenceEquals(_request, request) || request.IsCancellationRequested) return;
                        meter?.Report(value);
                        transferStatus.Text = $"{value.Stage}  {value.Percent}%";
                        if (transferProgress != null) transferProgress.Value = Math.Clamp(value.Percent / 100F, 0, 1);
                    });
                    bool useServer = release.ServerManifestUrl != null && source.SelectedIndex == 0;
                    _prepared = await packageService.PrepareAsync(release, progress, request.Token, useServer);
                    if (IsDisposed) return;
                    ShowPrepared();
                    return;
                }
                _installing = true;
                autoUpdate.Enabled = false;
                transferStatus.Text = "正在启动更新器，请稍候…";
                await UpdateInstaller.LaunchAsync(_prepared);
                // Application.Exit 使用 ApplicationExitCall，不会触发“关闭时最小化到托盘”。
                _installing = false;
                System.Windows.Forms.Application.Exit();
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                {
                    ShowStatus();
                    transferStatus.Text = "下载已取消，可以重新下载。";
                    if (transferProgress != null) transferProgress.Value = 0;
                    autoUpdate.Text = "下载更新";
                    autoUpdate.Enabled = source.Enabled = true;
                }
            }
            catch (Exception ex)
            {
                RuntimeDiagnostics.WriteException(ex);
                if (!IsDisposed)
                {
                    ShowStatus();
                    transferStatus.Text = "更新未完成：" + ex.Message;
                    autoUpdate.Text = _prepared == null ? "重试下载" : "重试安装";
                    autoUpdate.Enabled = true;
                    source.Enabled = _prepared == null;
                }
            }
            finally { _request = null; _downloading = false; _installing = false; }
        };

        void ShowPrepared()
        {
            ShowStatus();
            transferStatus.Text = UiLanguage.IsEnglish ? "Update downloaded. Restart and install now, or close this window and install later."
                : "更新包已下载并校验，可随时重启助手并安装；关闭窗口或重启助手后仍可继续安装，无需重复下载。";
            if (transferProgress != null) transferProgress.Value = 1;
            autoUpdate.Text = UiLanguage.IsEnglish ? "Restart and install" : "重启并安装";
            source.Enabled = false;
        }

        void Open(string url)
        {
            try
            {
                if (openUrl != null) openUrl(url);
                else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                if (FindForm() is { } owner) UiMessage.warn(owner, $"无法打开链接，可在浏览器访问项目发布页，或搜索 QQ 群 {UpdateAvailableForm.QqGroupNumber} 获取更新。\n{ex.Message}");
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _downloadLifetime.Cancel();
            _downloadLifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
