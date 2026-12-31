using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.GameData;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class AppDownloadsControl : UserControl
{
    private const string ReleasesUrl = "https://github.com/shecong/LOL-GameAssistant/releases/latest";
    private readonly IUpdateReleaseService _updates;
    private readonly UiRequestScope _lifetime = new();
    private readonly AntdUI.Label _status = new() { Name = "AppDownloadVersion", Dock = DockStyle.Top, Height = 48, TextMultiLine = true };
    private readonly AntdUI.Button _check = new() { Name = "AppDownloadCheck", Text = "检查更新", Height = 38, AutoSize = true };
    private readonly AntdUI.Label _models = new() { Name = "OcrModelsStatus", Dock = DockStyle.Top, Margin = Padding.Empty };
    private readonly AntdUI.Button _repair = new() { Name = "OcrModelsRepair", Height = 38, AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Panel _transferHost = new() { Dock = DockStyle.Fill };
    private readonly DownloadLocationControl _releaseLocation = new("AppReleaseLocation", "助手下载安装地址");
    private readonly DownloadLocationControl _installLocation = new("AppInstallLocation", "当前安装目录", directory: true);
    private UpdateRelease? _shown;
    private AppUpdateTransferControl? _transfer;
    private bool _checking;


    internal AppDownloadsControl(IUpdateReleaseService updates)
    {
        _updates = updates;
        Dock = DockStyle.Fill;
        var uninstall = new AntdUI.Button { Name = "AppUninstall", Text = "卸载助手", AutoSize = true, Height = 38, Type = AntdUI.TTypeMini.Error };
        var maintenance = DownloadCenterForm.Actions(uninstall);
        var models = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1
        };
        models.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        models.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        models.Controls.Add(_models, 0, 0);
        models.Controls.Add(_repair, 1, 0);
        DownloadCenterForm.WrapDownloadText(_models, 52);
        Controls.AddRange([_transferHost, models, _releaseLocation, _installLocation, DownloadCenterForm.Actions(_check), _status, maintenance]);
        maintenance.Dock = DockStyle.Bottom;
        DownloadCenterForm.FitDownloadViewport(this, () => _transfer is null ? 0 :
            WindowLayout.LogicalWidth(this) < 640 ? 410 : 360);
        _releaseLocation.SetLocation(ReleasesUrl);
        _installLocation.SetLocation(LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot);
        uninstall.Click += (_, _) => Uninstall();
        _status.Text = $"当前版本 {AppVersion.Current.ToString(3)}";
        _check.Click += async (_, _) => await CheckAsync();
        _repair.Click += async (_, _) => await RepairModelsAsync(maintenance);
        VisibleChanged += (_, _) =>
        {
            if (Visible && !_lifetime.HasActiveRequest) ShowModels();
        };
        AppUpdateChecker.AvailabilityChanged += OnAvailabilityChanged;
        Load += (_, _) => ShowAvailable();
        Disposed += (_, _) =>
        {
            AppUpdateChecker.AvailabilityChanged -= OnAvailabilityChanged;
            _lifetime.Dispose();
        };
    }

    private void ShowModels(string? result = null)
    {
        var status = OcrModelFiles.GetStatus(verifyManifest: true);
        string size = $"{status.TotalBytes / 1048576d:F1} MiB";
        bool en = UiLanguage.IsEnglish;
        _repair.Text = !status.HasManifest ? (en ? "Get full package" : "下载完整包")
            : status.IsAvailable ? (en ? "Verify and repair" : "校验并修复")
            : (en ? "Download OCR models" : "下载 OCR 模型");
        string state = status.IsAvailable ? (en ? "Installed" : "本机已安装") : (en ? "Unavailable" : "文件缺失或不可用");
        string hint = result ?? (status switch
        {
            { HasManifest: false, IsAvailable: true } => en ? "Local models can still be used. Get the full package to restore verification."
                : "本机模型可继续使用。安装清单缺失或无效，需完整解压对应架构的便携包或重新安装后才能校验。",
            { HasManifest: false } => en ? "Missing or invalid file manifest. Download and extract the full ZIP."
                : "安装清单缺失或无效，请下载对应架构的完整便携包并完整解压。",
            { IsAvailable: true } => en ? "Downloads only if files are missing or damaged." : "仅在模型缺失或损坏时下载。",
            _ => en ? "Download the models, then scan again in game." : "下载模型后，回到游戏再次点击「识别」。"
        });
        _models.Text = $"{(en ? "OCR model" : "OCR 模型")} v{OcrModelFiles.Version} · {size} · {state}\n{hint}";
    }

    private async Task RepairModelsAsync(Control maintenance)
    {
        if (_lifetime.HasActiveRequest) return;
        bool en = UiLanguage.IsEnglish;
        if (_checking || _transfer?.IsBusy == true)
        {
            ShowModels(en ? "Wait for the app update to finish." : "请等助手更新任务结束后再校验。");
            return;
        }

        if (!OcrModelFiles.GetStatus(verifyManifest: true).HasManifest)
        {
            ShowModels();
            DownloadLocationControl.Open(this, ReleasesUrl);
            return;
        }
        using var request = _lifetime.Begin();
        _check.Enabled = _transferHost.Enabled = maintenance.Enabled = false;
        _repair.Loading = true;
        _models.Text = en ? "Verifying OCR models…" : "正在校验 OCR 模型…";
        try
        {
            bool loadingModels = false;
            var progress = new Progress<UpdateDownloadProgress>(value =>
            {
                if (loadingModels || !request.IsCurrent || IsDisposed) return;
                _models.Text = value.Total > 0 ? $"{value.Stage}  {value.Percent}%" : value.Stage;
            });
            bool repaired = await new UpdatePackageService().RepairOcrModelsAsync(progress, request.Token);
            if (!request.IsCurrent) return;
            loadingModels = true;
            _models.Text = en ? "Loading verified OCR models…" : "正在加载已校验的 OCR 模型…";
            if (OcrModelFiles.GetStatus() is { IsAvailable: false } missing) throw new InvalidDataException(missing.Message);
            await GameOcrClient.EnsureModelsLoadedAsync(request.Token);
            if (request.IsCurrent) ShowModels(repaired
                ? (en ? "Models repaired and loaded. Scan again in game." : "模型已修复并加载，请回到游戏再次点击「识别」。")
                : (en ? "Models verified and loaded. No download needed." : "模型已校验并加载，无需下载。"));
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCurrent) ShowModels((en ? "Verification or repair failed. " : "校验或修复失败，") + error.Message);
        }
        finally
        {
            if (!IsDisposed)
            {
                _repair.Loading = false;
                _check.Enabled = _transferHost.Enabled = maintenance.Enabled = true;
            }
        }
    }

    private void Uninstall()
    {
        if (_checking || _transfer?.IsBusy == true) return;
        try
        {
            var uninstaller = AppUninstall.Find(LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot);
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
        _releaseLocation.SetLocation(release?.ReleaseUrl ?? ReleasesUrl);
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
