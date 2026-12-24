using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class FileSkinDownloadControl : UserControl, IThemeAware
{
    private readonly IFileSkinResourceInstaller _installer;
    private readonly Action? _resourcesChanged;
    private readonly Action<bool>? _updateChanged;
    private readonly IInstalledFileSkinResources? _local;
    private readonly DownloadLocationControl _downloadLocation = new("FileSkinDownloadLocation", "资源下载地址");
    private readonly DownloadLocationControl _installLocation = new("FileSkinInstallLocation", "资源安装目录", directory: true);
    private readonly DownloadLocationControl _packLocation = new("FileSkinPackLocation", "皮肤包保存目录", directory: true);
    private readonly AntdUI.Button _uninstall = new() { Name = "FileSkinUninstall", Text = "卸载皮肤包", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Error };
    private IReadOnlyList<string> _urls = [];
    private bool _uninstalling;
    private readonly UiRequestScope _lifetime = new();
    private readonly List<AntdUI.Label> _secondaryLabels = [];
    private readonly AntdUI.Label _update = new() { Name = "FileSkinResourceUpdate", Dock = DockStyle.Top, Height = 36, TextMultiLine = true, ForeColor = Color.DimGray };
    private readonly AntdUI.Label _status = new() { Name = "FileSkinStatus", Dock = DockStyle.Top, Height = 48, TextMultiLine = true, Visible = false };
    private readonly AntdUI.Select _source = new() { Name = "FileSkinResourceSource", Width = 128, Height = 38, List = true, DropDownArrow = true };
    private readonly AntdUI.Button _download = new() { Name = "FileSkinDownloadResources", Text = "下载资源", AutoSize = true, Height = 38, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _import = new() { Name = "FileSkinImportResources", Text = "导入资源包", AutoSize = true, Height = 38 };
    private readonly AntdUI.Button _check = new() { Name = "FileSkinCheckResourceUpdates", Text = "检查更新", AutoSize = true, Height = 38 };
    private readonly AntdUI.Label _progressText = new() { Name = "FileSkinResourceProgressText", Dock = DockStyle.Top, Height = 28, AutoEllipsis = true, Visible = false };
    private readonly AntdUI.Progress _progress = new() { Name = "FileSkinResourceProgressBar", Dock = DockStyle.Top, Height = 16, UseSystemText = false, Animation = 0, Visible = false };
    private CancellationTokenSource? _request;
    private bool _checking;
    private FileSkinResourceDownloadProgress? _lastProgress;
    private readonly AntdUI.Button _generatePacks = new() { Name = "FileSkinGeneratePacks", Text = "生成 / 更新皮肤包", AutoSize = true, Height = 38 };
    private readonly AntdUI.Button _cleanupHistory = new() { Name = "FileSkinCleanupHistory", Text = "清理历史垃圾", AutoSize = true, Height = 38 };
    private readonly AntdUI.Progress _taskProgress = new() { Name = "FileSkinTaskProgress", Dock = DockStyle.Top, Height = 16, UseSystemText = false, Animation = 0, Visible = false };
    private readonly AntdUI.Label _taskStatus = new() { Name = "FileSkinTaskStatus", Dock = DockStyle.Top, Height = 48, TextMultiLine = true, Visible = false };
    private readonly AntdUI.Label _skinSummary = new() { Name = "FileSkinGenerationSkinSummary", Height = 40, TextMultiLine = true, Text = "皮肤统计：开始生成后显示" };
    private readonly AntdUI.Label _chromaSummary = new() { Name = "FileSkinGenerationChromaSummary", Height = 40, TextMultiLine = true, Text = "炫彩统计：开始生成后显示" };
    private SkinPackGenerationProgress? _generation;
    private bool _maintaining;
    private DateTime _taskStart = DateTime.UtcNow;
    private string _taskEta = "";

    internal FileSkinDownloadControl(IFileSkinResourceInstaller installer, Action? resourcesChanged = null,
        Func<Task<FileSkinResourceUpdate?>>? initialCheck = null, Action<bool>? updateChanged = null)
    {
        _installer = installer;
        _resourcesChanged = resourcesChanged;
        _updateChanged = updateChanged;
        _local = installer as IInstalledFileSkinResources;
        Dock = DockStyle.Fill;
        _source.Items.AddRange(["自动选源", "服务器", "GitHub"]);
        _source.SelectedIndex = 0;
        _update.Text = "检查独立换肤资源的版本，或导入已下载的 ZIP。";
        var sourceLabel = new AntdUI.Label { Text = "下载源", Width = 56, Height = 38, ForeColor = Color.DimGray };
        var maintenanceHint = new AntdUI.Label { Text = "卸载只移除皮肤包和生成缓存，保留工具和索引，可直接重新生成。", Height = 32, TextMultiLine = true, ForeColor = Color.DimGray };
        _secondaryLabels.AddRange([_update, sourceLabel, maintenanceHint]);
        var actions = DownloadCenterForm.Actions(sourceLabel, _source, _download, _import, _check);
        var packTools = DownloadCenterForm.Actions(_generatePacks, _cleanupHistory, _uninstall);
        foreach (var row in new[] { actions, packTools })
        {
            row.Padding = Padding.Empty;
            row.Margin = Padding.Empty;
            row.MinimumSize = new Size(0, 46);
            foreach (Control button in row.Controls) button.Margin = new Padding(0, 2, 8, 6);
        }
        var viewport = new Panel { Name = "FileSkinDownloadViewport", Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 4, 8, 0) };
        var content = new TableLayoutPanel
        {
            Name = "FileSkinDownloadSections", Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = Padding.Empty
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddSection(content, "FileSkinDownloadSection", "下载与更新", _update, actions, _progressText, _progress, _status);
        AddSection(content, "FileSkinLocationsSection", "资源位置", _downloadLocation, _installLocation);
        AddSection(content, "FileSkinMaintenanceSection", "资源维护",
            maintenanceHint, packTools, _skinSummary, _chromaSummary, _packLocation, _taskStatus, _taskProgress);
        _packLocation.SetLocation(SkinPackTooling.LocalPacksDirectory);
        viewport.Controls.Add(content);
        Controls.Add(viewport);
        foreach (var label in new[] { _status, _progressText, _taskStatus })
            label.TextChanged += (_, _) => label.Visible = !string.IsNullOrWhiteSpace(label.Text);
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
        _generatePacks.Click += async (_, _) => await GeneratePacksAsync();
        _cleanupHistory.Click += async (_, _) => await CleanupHistoryAsync();
        RefreshInstallLocation();
        RefreshDownloadLocation();
        Load += async (_, _) => await CheckResourceUpdatesAsync(initialCheck);
        Disposed += (_, _) => _lifetime.Dispose();
        ApplyTheme(UiTheme.Palette);
    }

    public void ApplyTheme(ThemePalette palette)
    {
        foreach (var label in _secondaryLabels) label.ForeColor = palette.TextSecondary;
        Invalidate(true);
    }

    private static void AddSection(TableLayoutPanel content, string name, string title, params Control[] controls)
    {
        var card = new TableLayoutPanel
        {
            Name = name, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 0, 0, 14)
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, card.ClientRectangle, UiTheme.Palette.Border, ButtonBorderStyle.Solid);
        var heading = new AntdUI.Label
        {
            Text = title, Height = 30, Dock = DockStyle.Top,
            Font = new Font(UiMetrics.FontFamily, 11, FontStyle.Bold), Margin = new Padding(0, 0, 0, 6)
        };
        foreach (Control control in new Control[] { heading }.Concat(controls))
        {
            control.Dock = DockStyle.Top;
            control.Margin = control is FlowLayoutPanel ? Padding.Empty : new Padding(0, 0, 0, 6);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(control, 0, card.RowCount++);
        }
        // Let the table measure the actual wrapped action rows. A separate fixed card
        // height can clip them when a hidden page is shown or the DPI changes.
        foreach (var flow in controls.OfType<FlowLayoutPanel>())
        {
            flow.AutoSize = false;
            void FitActions()
            {
                if (flow.IsDisposed || flow.ClientSize.Width <= 1 || !flow.Visible) return;
                int height = flow.GetPreferredSize(new Size(flow.ClientSize.Width, 0)).Height;
                flow.Height = Math.Max(flow.MinimumSize.Height, height);
            }
            flow.Layout += (_, _) => FitActions();
            flow.VisibleChanged += (_, _) => FitActions();
        }
        foreach (var label in controls.OfType<AntdUI.Label>().Where(label => label.TextMultiLine))
        {
            int minimum = label.Height;
            void Measure()
            {
                if (label.IsDisposed || label.Width <= 1) return;
                var size = TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
                label.Height = Math.Max(WindowLayout.Px(label, minimum), size.Height + WindowLayout.Px(label, 6));
            }
            label.TextChanged += (_, _) => Measure();
            label.SizeChanged += (_, _) => Measure();
            label.FontChanged += (_, _) => Measure();
            label.DpiChangedAfterParent += (_, _) => Measure();
            label.VisibleChanged += (_, _) => Measure();
        }
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.Controls.Add(card, 0, content.RowCount++);
    }

    internal async Task CheckResourceUpdatesAsync(Func<Task<FileSkinResourceUpdate?>>? initialCheck = null)
    {
        if (_checking || _request != null || _uninstalling || _maintaining || IsDisposed) return;
        _checking = true;
        UpdateButtons();
        _update.Text = "正在检查资源更新…";
        try
        {
            var update = initialCheck == null
                ? await _installer.CheckForUpdatesAsync(_lifetime.Token)
                : await initialCheck();
            if (IsDisposed) return;
            if (update == null)
            {
                _update.Text = "未获取到资源版本信息。";
                return;
            }
            if (initialCheck == null && update.CheckedOnline) _updateChanged?.Invoke(update.UpdateAvailable);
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
        if (IsDisposed || _request != null || _checking || _uninstalling || _maintaining) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _request = request;
        _lastProgress = null;
        _download.Text = archive == null ? "取消下载" : "取消安装";
        UpdateButtons();
        _progress.Value = 0;
        _progress.Visible = true;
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
            !DownloadLocationControl.Confirm(this, "卸载皮肤包", "删除下载中心安装的皮肤包、本地生成的所有版本及生成缓存？删除后无法回滚。保留哈希表、索引、工具和游戏文件，可直接重新生成。")) return;
        _uninstalling = true;
        UpdateButtons();
        _status.Text = "正在卸载皮肤包…";
        try
        {
            _taskProgress.Value = 0;
            _taskProgress.Visible = _taskStatus.Visible = true;
            _taskStatus.Text = "正在扫描皮肤包…";
            DateTime? started = null;
            var progress = new Progress<PackRemovalProgress>(value =>
            {
                if (IsDisposed || !_uninstalling) return;
                if (value.Total == 0)
                {
                    _taskStatus.Text = $"正在扫描，已找到 {value.Completed:N0} 个文件…";
                    return;
                }
                started ??= DateTime.UtcNow;
                _taskProgress.Value = (float)value.Completed / value.Total;
                _taskStatus.Text = $"{value.Stage} · {_taskProgress.Value:P0} · 剩余 {value.Total - value.Completed:N0} 项 · {FormatEta(started.Value, value.Completed, value.Total)}";
            });
            await Task.Run(() => _local.UninstallResourcesAsync(_lifetime.Token, progress), _lifetime.Token);
            if (IsDisposed) return;
            _progress.Value = 0;
            _progressText.Text = "";
            _generation = null;
            _taskProgress.Value = 1;
            _taskStatus.Text = "卸载完成，生成工具和索引已保留。";
            _skinSummary.Text = "皮肤包已卸载";
            _chromaSummary.Text = "可直接点击「生成 / 更新皮肤包」";
            _packLocation.SetLocation(SkinPackTooling.LocalPacksDirectory);
            _status.Text = "已卸载皮肤包，保留生成组件，可直接重新生成。";
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested) { }
        catch (Exception ex) { if (!IsDisposed) _taskStatus.Text = _status.Text = "卸载未完成：" + ex.Message; }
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

    private async Task GeneratePacksAsync()
    {
        if (_maintaining || _uninstalling || _checking || _request != null || IsDisposed) return;
        _maintaining = true;
        _generation = null;
        _skinSummary.Text = "皮肤统计：正在读取资源清单…";
        _chromaSummary.Text = "炫彩统计：正在读取资源清单…";
        _packLocation.SetLocation(SkinPackTooling.LocalPacksDirectory);
        UpdateButtons();
        _taskProgress.Value = 0;
        _taskProgress.Visible = _taskStatus.Visible = true;
        _taskStatus.Text = "正在核对当前客户端目录与资源…";
        try
        {
            _taskStart = DateTime.UtcNow;
            _taskEta = "计算中…";
            int code = await SkinPackTooling.GenerateAsync(line =>
            {
                if (IsDisposed) return;
                try { BeginInvoke(() => { if (!IsDisposed && _maintaining) _taskStatus.Text = "生成皮肤包：" + line + (_taskEta.Length == 0 ? "" : " · " + _taskEta); }); }
                catch (InvalidOperationException) { }
            }, (current, total) =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(() =>
                    {
                        if (IsDisposed || !_maintaining || _generation != null) return;
                        _taskProgress.Value = total > 0 ? (float)current / total : 0f;
                        _taskEta = FormatEta(_taskStart, current, total);
                        _taskStatus.Text = $"生成皮肤包 {current}/{total} · {_taskEta}";
                    });
                }
                catch (InvalidOperationException) { }
            }, _lifetime.Token, details =>
            {
                if (IsDisposed) return;
                try { BeginInvoke(() => { if (!IsDisposed && _maintaining) ShowGenerationProgress(details); }); }
                catch (InvalidOperationException) { }
            }).ConfigureAwait(true);
            if (!IsDisposed)
            {
                _taskProgress.Value = code == 0 ? 1 : _taskProgress.Value;
                _taskStatus.Text = code != 0 ? $"生成中止（退出码 {code}），已完成的皮肤包已保留。"
                    : _generation is { SkinFailed: > 0 } or { ChromaFailed: > 0 }
                        ? "生成结束，部分皮肤包生成失败，请查看上方统计。"
                        : "离线生成完成，待实测。隔离项见目录内 review.tsv。";
                _packLocation.SetLocation(_generation?.OutputDirectory ?? SkinPackTooling.LocalPacksDirectory);
                _resourcesChanged?.Invoke();
            }
        }
        catch (System.ComponentModel.Win32Exception) { if (!IsDisposed) _taskStatus.Text = "无法启动本地资源工具，请检查 mod-tools.exe"; }
        catch (OperationCanceledException) { if (!IsDisposed) { _taskProgress.Visible = false; _taskStatus.Text = "已取消生成，已完成的皮肤包已保留。"; } }
        catch (Exception error) { if (!IsDisposed) _taskStatus.Text = "生成失败：" + error.Message; }
        finally { _maintaining = false; if (!IsDisposed) UpdateButtons(); }
    }

    internal void ShowGenerationProgress(SkinPackGenerationProgress value)
    {
        _generation = value;
        _skinSummary.Text = $"皮肤：已就绪 {value.SkinGenerated + value.SkinExisting + value.Native:N0} / {value.SkinTotal:N0} · 已处理 {value.SkinsProcessed:N0} · 原生 {value.Native:N0} · 另列炫彩 {value.Aliases:N0}\n"
            + $"新生成 {value.SkinGenerated:N0} · 复用已有 {value.SkinExisting:N0} · 缺失/不适配 {value.SkinSkipped - value.Native - value.Aliases:N0} · 失败 {value.SkinFailed:N0}";
        _chromaSummary.Text = $"炫彩：已就绪 {value.ChromaGenerated + value.ChromaExisting:N0} / {value.ChromaTotal:N0} · 已处理 {value.ChromasProcessed:N0} · 旧形态未映射 {value.Variants:N0}\n"
            + $"新生成 {value.ChromaGenerated:N0} · 复用已有 {value.ChromaExisting:N0} · 缺失/不适配 {value.ChromaSkipped - value.Variants:N0} · 失败 {value.ChromaFailed:N0}";
        _packLocation.SetLocation(value.OutputDirectory, SkinPackTooling.LocalPacksDirectory);
        _taskProgress.Visible = true;
        _taskProgress.Value = value.Total > 0 ? (float)value.Processed / value.Total : value.Stage == "completed" ? 1 : 0;
        _taskEta = FormatEta(_taskStart, value.Processed, value.Total);
        string stage = value.Stage == "completed" ? "统计完成" : value.Stage == "starting" ? "已读取资源清单" : $"正在处理 {value.Champion}";
        _taskStatus.Text = $"{stage} · 英雄 {value.ChampionsCompleted}/{value.ChampionsTotal} · 总进度 {value.Processed:N0}/{value.Total:N0}"
            + (value.Stage == "completed" ? "" : $" · {_taskEta}");
    }

    private async Task CleanupHistoryAsync()
    {
        if (_maintaining || _uninstalling || _checking || _request != null || IsDisposed) return;
        _maintaining = true;
        UpdateButtons();
        _taskProgress.Visible = _taskStatus.Visible = true;
        _taskProgress.Value = 0;
        _taskStatus.Text = "正在检查并清理历史文件…";
        try
        {
            var result = await Task.Run(() => SkinPackTooling.CleanupHistoryDetailed(_installer as ICslolSkinService, (current, total) =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(() =>
                    {
                        if (IsDisposed || !_maintaining) return;
                        _taskProgress.Value = total > 0 ? (float)current / total : 0f;
                        _taskStatus.Text = $"清理历史文件 {current}/{total}";
                    });
                }
                catch (InvalidOperationException) { }
            })).ConfigureAwait(true);
            if (!IsDisposed)
            {
                _taskProgress.Visible = result.Succeeded;
                _taskProgress.Value = result.Succeeded ? 1 : 0;
                _taskStatus.Text = result.Message;
            }
        }
        catch (Exception error) { if (!IsDisposed) { _taskProgress.Visible = false; _taskStatus.Text = "清理失败：" + error.Message; } }
        finally { _maintaining = false; if (!IsDisposed) UpdateButtons(); }
    }

    private static string FormatEta(DateTime started, int current, int total)
    {
        if (current <= 0 || total <= 0) return "预计剩余 —";
        double per = (DateTime.UtcNow - started).TotalSeconds / current;
        var remain = TimeSpan.FromSeconds(Math.Max(0, per * (total - current)));
        string text = remain.TotalHours >= 1 ? remain.ToString(@"h\:mm\:ss") : remain.ToString(@"m\:ss");
        return "预计剩余 " + text;
    }

    private void UpdateButtons()
    {
        bool idle = !_checking && !_uninstalling && _request == null && !_maintaining;
        _generatePacks.Enabled = _cleanupHistory.Enabled = idle;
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
        _progress.Visible = true;
        _progressText.Text = progress.Description;
        _progress.Value = (float)((progress.Percent ?? 0) / 100);
    }
}
