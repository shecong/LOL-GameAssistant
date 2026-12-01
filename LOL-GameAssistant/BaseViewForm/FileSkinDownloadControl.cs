using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class FileSkinDownloadControl : UserControl
{
    private readonly IFileSkinResourceInstaller _installer;
    private readonly Action? _resourcesChanged;
    private readonly IInstalledFileSkinResources? _local;
    private readonly DownloadLocationControl _downloadLocation = new("FileSkinDownloadLocation", "资源下载地址");
    private readonly DownloadLocationControl _installLocation = new("FileSkinInstallLocation", "资源安装目录", directory: true);
    private readonly AntdUI.Button _uninstall = new() { Name = "FileSkinUninstall", Text = "卸载资源", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Error };
    private IReadOnlyList<string> _urls = [];
    private bool _uninstalling;
    private readonly UiRequestScope _lifetime = new();
    private readonly AntdUI.Label _update = new() { Name = "FileSkinResourceUpdate", Dock = DockStyle.Top, Height = 54, TextMultiLine = true };
    private readonly AntdUI.Label _status = new() { Name = "FileSkinStatus", Dock = DockStyle.Top, Height = 38, TextMultiLine = true };
    private readonly AntdUI.Select _source = new() { Name = "FileSkinResourceSource", Width = 128, Height = 38, List = true, DropDownArrow = true };
    private readonly AntdUI.Button _download = new() { Name = "FileSkinDownloadResources", Text = "下载资源", AutoSize = true, Height = 38, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _import = new() { Name = "FileSkinImportResources", Text = "导入资源包", AutoSize = true, Height = 38 };
    private readonly AntdUI.Button _check = new() { Name = "FileSkinCheckResourceUpdates", Text = "检查更新", AutoSize = true, Height = 38 };
    private readonly AntdUI.Label _progressText = new() { Name = "FileSkinResourceProgressText", Dock = DockStyle.Top, Height = 34, AutoEllipsis = true };
    private readonly AntdUI.Progress _progress = new() { Name = "FileSkinResourceProgressBar", Dock = DockStyle.Top, Height = 12, UseSystemText = false, Animation = 0 };
    private CancellationTokenSource? _request;
    private bool _checking;
    private FileSkinResourceDownloadProgress? _lastProgress;

    internal FileSkinDownloadControl(IFileSkinResourceInstaller installer, Action? resourcesChanged = null)
    {
        _installer = installer;
        _resourcesChanged = resourcesChanged;
        _local = installer as IInstalledFileSkinResources;
        Dock = DockStyle.Fill;
        _source.Items.AddRange(["自动选源", "服务器", "GitHub"]);
        _source.SelectedIndex = 0;
        _update.Text = "检查独立换肤资源的版本，或导入已下载的 ZIP。";
        var actions = DownloadCenterForm.Actions(_source, _download, _import, _check);
        var maintenance = DownloadCenterForm.Actions(_uninstall);
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var content = new Panel { Dock = DockStyle.Top, AutoSize = true };
        content.Controls.AddRange([maintenance, _installLocation, _downloadLocation, _status, _progress, _progressText, actions, _update]);
        viewport.Controls.Add(content);
        Controls.Add(viewport);
        _download.Click += async (_, _) =>
        {
            if (_request == null) await InstallResourcesAsync(null);
            else
            {
                _download.Enabled = false;
                _download.Text = "正在取消…";
                _request.Cancel();
            }
        };
        _import.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "选择独立换肤资源包", Filter = "换肤资源包 (*.zip)|*.zip" };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK) await InstallResourcesAsync(dialog.FileName);
        };
        _source.SelectedIndexChanged += (_, _) => RefreshDownloadLocation();
        _check.Click += async (_, _) => await CheckResourceUpdatesAsync();
        _uninstall.Click += async (_, _) => await UninstallAsync();
        RefreshInstallLocation();
        RefreshDownloadLocation();
        Load += async (_, _) => await CheckResourceUpdatesAsync();
        Disposed += (_, _) => _lifetime.Dispose();
    }

    internal async Task CheckResourceUpdatesAsync()
    {
        if (_checking || _request != null || _uninstalling || IsDisposed) return;
        _checking = true;
        UpdateButtons();
        _update.Text = "正在检查资源更新…";
        try
        {
            var update = await _installer.CheckForUpdatesAsync(_lifetime.Token);
            if (IsDisposed) return;
            if (update == null)
            {
                _update.Text = "未获取到资源版本信息。";
                return;
            }
            _urls = update.Release.Urls;
            RefreshDownloadLocation();
            string patch = string.IsNullOrWhiteSpace(update.Release.GamePatch) ? "" : " · 游戏 " + update.Release.GamePatch;
            _update.Text = !update.CheckedOnline ? update.Message + " · " + update.Release.Version
                : update.UpdateAvailable ? $"可更新：{update.InstalledVersion} → {update.Release.Version}{patch}"
                : $"资源已是最新：{update.Release.Version}{patch}";
            _update.AccessibleDescription = update.Message + "；" + update.Release.Notes;
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested) { }
        catch (Exception error) { if (!IsDisposed) _update.Text = "资源更新检查失败：" + error.Message; }
        finally
        {
            _checking = false;
            if (!IsDisposed) { UpdateButtons(); RefreshInstallLocation(); }
        }
    }

    internal async Task InstallResourcesAsync(string? archive)
    {
        if (IsDisposed || _request != null || _checking || _uninstalling) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _request = request;
        _lastProgress = null;
        _download.Text = archive == null ? "取消下载" : "取消安装";
        UpdateButtons();
        _progress.Value = 0;
        _progressText.Text = archive == null ? "正在获取资源总大小…" : "正在导入资源…";
        _status.Text = "";
        bool installed = false;
        try
        {
            if (archive == null)
            {
                var progress = new Progress<FileSkinResourceDownloadProgress>(value =>
                {
                    if (!IsDisposed && ReferenceEquals(_request, request) && !request.IsCancellationRequested) ShowProgress(value);
                });
                await _installer.DownloadResourcesAsync(request.Token, _source.SelectedIndex == 2, progress);
            }
            else await Task.Run(() => _installer.ImportResourcesAsync(archive, request.Token), request.Token);
            if (IsDisposed) return;
            installed = true;
            _progress.Value = 1;
            _progressText.Text = "资源已安装";
            _resourcesChanged?.Invoke();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (IsDisposed) return;
            _status.Text = archive == null ? "下载已取消，已保留断点，再次点击下载可继续。" : "已取消资源安装。";
            if (_lastProgress is { } progress) ShowProgress(progress with { Stage = "下载已取消" });
            else _progressText.Text = "已取消";
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            _progressText.Text = "资源获取失败";
            _status.Text = "资源安装失败：" + error.Message;
        }
        finally
        {
            _request = null;
            if (!IsDisposed)
            {
                _download.Text = "下载资源";
                UpdateButtons();
                RefreshInstallLocation();
            }
        }
        if (installed) await CheckResourceUpdatesAsync();
    }

    private async Task UninstallAsync()
    {
        if (_local == null || !_uninstall.Enabled ||
            !DownloadLocationControl.Confirm(this, "卸载换肤资源", "删除通过下载中心安装的所有资源版本？游戏文件和随助手附带的资源会保留。")) return;
        _uninstalling = true;
        UpdateButtons();
        _status.Text = "正在卸载换肤资源…";
        try
        {
            await Task.Run(() => _local.UninstallResourcesAsync(_lifetime.Token), _lifetime.Token);
            if (IsDisposed) return;
            _progress.Value = 0;
            _progressText.Text = "";
            _status.Text = "已卸载独立安装的换肤资源。";
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested) { }
        catch (Exception ex) { if (!IsDisposed) _status.Text = "卸载未完成：" + ex.Message; }
        finally
        {
            _uninstalling = false;
            if (!IsDisposed)
            {
                _resourcesChanged?.Invoke();
                UpdateButtons();
                RefreshInstallLocation();
            }
        }
        if (!IsDisposed) await CheckResourceUpdatesAsync();
    }

    private void UpdateButtons()
    {
        bool idle = !_checking && !_uninstalling && _request == null;
        _download.Enabled = _request != null || idle;
        _source.Enabled = _check.Enabled = _import.Enabled = idle;
        _uninstall.Enabled = idle && _local?.CanUninstallResources == true;
    }

    private void RefreshInstallLocation()
    {
        try { _installLocation.SetLocation(_local?.ResourceDirectory, "安装目录暂不可用"); }
        catch (Exception ex) { _installLocation.SetLocation(null, ex.Message); }
    }

    private void RefreshDownloadLocation()
    {
        bool github = _source.SelectedIndex == 2;
        var preferred = _urls.Select(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null)
            .Where(uri => uri != null).OrderBy(uri => uri!.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) == github ? 0 : 1)
            .FirstOrDefault();
        _downloadLocation.SetLocation(preferred?.AbsoluteUri, "检查更新后显示下载地址");
    }

    private void ShowProgress(FileSkinResourceDownloadProgress progress)
    {
        _lastProgress = progress;
        _progressText.Text = progress.Description;
        _progress.Value = (float)((progress.Percent ?? 0) / 100);
    }
}
