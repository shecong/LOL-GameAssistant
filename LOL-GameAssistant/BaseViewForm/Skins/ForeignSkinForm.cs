using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 外服换肤页：落盘 WAD 补丁引擎，目录单独指向 Riot 直营客户端。
/// 只使用客户端自带皮肤，不再有注入通道和内核中继的选项。
/// </summary>
public sealed partial class ForeignSkinForm : UserControl, IThemeAware
{
    private readonly IForeignSkinService _foreign;
    private readonly IForeignSkinState? _state;
    private readonly ISkinEngineCoordinator _engines;
    private readonly IApplicationSettingsStore _settings;
    private readonly AntdUI.Switch _enabled = new() { Name = "ForeignSkinEnabled", Width = 52, Height = 30 };
    /// <summary>写盘阈值候选（毫秒），对应 Rose 的 injection_threshold 0.35–2.0s。</summary>
    private static readonly int[] ThresholdChoices = [350, 500, 750, 1000, 1500, 2000];
    private readonly AntdUI.Select _threshold = new() { Name = "ForeignSkinThreshold", Width = 132, Height = 32, List = true };
    private readonly AntdUI.Input _path = new() { Name = "ForeignSkinGamePath", ReadOnly = true, PlaceholderText = "点「浏览…」或「自动检测」选择 League of Legends 安装目录" };
    private readonly AntdUI.Button _detect = new() { Name = "ForeignSkinDetect", Text = "自动检测", Width = 110, Height = 40 };
    private readonly AntdUI.Button _browse = new() { Name = "ForeignSkinBrowse", Text = "浏览…", Width = 90, Height = 40 };
    private readonly AntdUI.Label _status = new() { Name = "ForeignSkinStatus", TextMultiLine = true };
    private readonly AntdUI.Label _lastFailure = new() { Name = "ForeignSkinLastFailure", TextMultiLine = true, Visible = false };
    private readonly AntdUI.Button _confirmRepair = new() { Name = "ForeignSkinConfirmRepair", Text = "已完成官方修复，归档旧记录", Visible = false };
    private readonly AntdUI.Label _vanguardState = new() { Name = "ForeignSkinVanguardState", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly AntdUI.Button _uninstallVanguard = new() { Name = "ForeignSkinUninstallVanguard", Text = "卸载 Vanguard", Width = 136, Height = 40 };
    private readonly AntdUI.Label _champion = new() { Name = "ForeignSkinChampion", AutoEllipsis = true, Text = "尚未读取当前英雄" };
    private readonly AntdUI.Select _skins = new()
    {
        Name = "ForeignSkinCatalog",
        PlaceholderText = "锁定英雄后，点击「读取英雄与皮肤」"
    };
    private readonly AntdUI.Button _refresh = new() { Name = "ForeignSkinRefresh", Text = "读取英雄与皮肤", Width = 156, Height = 42, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _apply = new() { Name = "ForeignSkinApply", Text = "应用所选皮肤", Width = 150, Height = 42 };
    private readonly AntdUI.Button _restore = new() { Name = "ForeignSkinRestore", Text = "还原官方文件", Width = 150, Height = 42 };
    private readonly AntdUI.Label _hint = new()
    {
        TextMultiLine = true,
        Text = "仅使用客户端自带的皮肤，无需额外下载资源，也不向游戏进程注入。\r\n"
            + "应用时会修改外服 Game 目录中的英雄 WAD 文件，对局结束或关闭开关时自动还原。\r\n"
            + "Vanguard 会拦截落盘换肤修改游戏文件；启用 Vanguard 的客户端可先卸载 Vanguard，卸载后需重启电脑。\r\n"
            + "开启后会同时启用国际区 Pengu Loader 的选人页解锁，可选择未拥有的皮肤。必要时会提示重启客户端。"
    };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Panel _content = new();
    private readonly List<AntdUI.Panel> _cards = [];
    private readonly CancellationTokenSource _lifetime = new();
    private ForeignSkinCatalog? _catalog;
    private string? _catalogPath;
    private string? _error;
    private bool _syncingEnabled;
    private bool _busy;
    private bool _vanguardInstalled;
    private bool _disposed;

    public ForeignSkinForm(IForeignSkinService foreign, ISkinEngineCoordinator engines, IApplicationSettingsStore settings)
    {
        _foreign = foreign;
        _state = foreign as IForeignSkinState;
        _engines = engines;
        _settings = settings;
        Dock = DockStyle.Fill;
        Font = new Font(UiMetrics.FontFamily, 10);
        Name = "ForeignSkinPage";
        BuildLayout();
        _enabled.CheckedChanged += async (_, _) => { if (!_syncingEnabled) await ToggleEnabledAsync(_enabled.Checked); };
        _detect.Click += (_, _) => SetGamePath("");
        _browse.Click += (_, _) => BrowseGamePath();
        _refresh.Click += async (_, _) => await RefreshCatalogAsync();
        _apply.Click += async (_, _) => await ApplyAsync();
        _restore.Click += async (_, _) => await RestoreAsync();
        _confirmRepair.Click += async (_, _) => await ConfirmRepairAsync();
        _uninstallVanguard.Click += async (_, _) => await UninstallVanguardAsync();
        _threshold.SelectedIndexChanged += (_, _) => { if (!_syncingEnabled) SaveThreshold(); };
        _foreign.Changed += ForeignChanged;
        _engines.Changed += ForeignChanged;
        VisibleChanged += (_, _) => { if (!_disposed && Visible) { SyncFromEngines(); RefreshVanguardState(); } };
        ApplyTheme(UiTheme.Palette);
        SyncFromEngines();
        RefreshVanguardState();
        SkinOwnershipBadges.Observe(this, RefreshOwnershipBadges);
    }

    private void BuildLayout()
    {
        AntdUI.Label Label(string text, int size = 0) => new()
        {
            Text = text, TextAlign = ContentAlignment.MiddleLeft,
            Font = size == 0 ? Font : new Font(UiMetrics.FontFamily, size, FontStyle.Bold)
        };

        AntdUI.Panel Card(string title, params Control[] children)
        {
            var card = new AntdUI.Panel { Radius = 10, BorderWidth = 1 };
            var caption = Label(title, 12);
            caption.Dock = DockStyle.Top;
            card.Controls.Add(caption);
            card.Controls.AddRange(children);
            _content.Controls.Add(card);
            _cards.Add(card);
            return card;
        }

        var title = Label("外服换肤", 17);
        var enableLabel = Label("启用外服换肤");
        _content.Controls.AddRange([title, enableLabel, _enabled]);
        var directory = Card("游戏目录", _path, _detect, _browse, _status, _lastFailure, _confirmRepair, _vanguardState, _uninstallVanguard);
        var thresholdLabel = Label("写盘阈值");
        var selection = Card("英雄与皮肤", _champion, _skins, _refresh, _apply, _restore, thresholdLabel, _threshold);
        var help = Card("使用说明", _hint);
        foreach (int ms in ThresholdChoices) _threshold.Items.Add($"{ms / 1000.0:0.00} 秒");
        _body.Controls.Add(_content);
        Controls.Add(_body);

        bool arranging = false;
        void Arrange()
        {
            if (arranging || _disposed || _body.ClientSize.Width <= 0) return;
            arranging = true;
            _body.SuspendLayout();
            _content.SuspendLayout();
            try
            {
                int D(int value) => LogicalToDeviceUnits(value);
                int pad = D(18), gap = D(14);
                // 布局期间纵向滚动条可能刚出现，使用稳定的外宽，避免带出空的横向滚动条。
                int width = Math.Max(D(340), _body.Width - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) - 2 * pad);
                int Measure(AntdUI.Label label, int available) =>
                    TextRenderer.MeasureText(label.Text, label.Font, new Size(available, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + D(6);

                foreach (var card in _cards)
                {
                    card.Padding = new Padding(pad, D(12), pad, D(12));
                    card.Controls[0].Height = D(30);
                }
                title.SetBounds(0, 0, width - D(188), D(44));
                enableLabel.SetBounds(width - D(166), 0, D(110), D(44));
                _enabled.SetBounds(width - D(52), D(7), D(52), D(30));

                int inside = width - 2 * pad;
                bool stackPath = inside < D(490);
                int actionY = D(stackPath ? 92 : 48);
                _path.SetBounds(pad, D(48), stackPath ? inside : inside - D(212), D(42));
                _detect.SetBounds(width - pad - D(204), actionY, D(108), D(42));
                _browse.SetBounds(width - pad - D(90), actionY, D(90), D(42));
                int y = actionY + D(46);
                _status.SetBounds(pad, y, inside, Measure(_status, inside));
                y = _status.Bottom;
                bool hasError = !string.IsNullOrWhiteSpace(_lastFailure.Text);
                _lastFailure.Visible = hasError;
                if (hasError)
                {
                    _lastFailure.SetBounds(pad, y + D(4), inside, Measure(_lastFailure, inside));
                    y = _lastFailure.Bottom;
                }
                if (_state?.CanConfirmRepair == true)
                {
                    _confirmRepair.SetBounds(pad, y + D(4), Math.Min(inside, D(248)), D(40));
                    y = _confirmRepair.Bottom;
                }
                int vanguardY = y + D(4);
                _uninstallVanguard.SetBounds(width - pad - D(136), vanguardY, D(136), D(40));
                _vanguardState.SetBounds(pad, vanguardY, Math.Max(D(80), inside - D(146)), D(40));
                y = Math.Max(_vanguardState.Bottom, _uninstallVanguard.Bottom);
                directory.SetBounds(0, D(54), width, y + D(14));

                _champion.SetBounds(pad, D(46), inside, D(28));
                _skins.SetBounds(pad, D(78), inside, D(42));
                _refresh.SetBounds(pad, D(134), D(156), D(42));
                _apply.SetBounds(pad + D(162), D(134), D(144), D(42));
                bool wrap = inside < D(480);
                _restore.SetBounds(wrap ? pad : pad + D(312), D(wrap ? 180 : 134), D(150), D(42));
                bool inline = inside >= D(730);
                int thresholdX = inline ? width - pad - D(244) : pad;
                int thresholdY = inline ? _restore.Top : _restore.Bottom + D(4);
                thresholdLabel.SetBounds(thresholdX, thresholdY, D(104), D(42));
                _threshold.SetBounds(thresholdX + D(112), thresholdY + D(2), D(132), D(38));
                selection.SetBounds(0, directory.Bottom + gap, width, thresholdLabel.Bottom + D(16));

                _hint.SetBounds(pad, D(48), inside, Measure(_hint, inside));
                help.SetBounds(0, selection.Bottom + gap, width, _hint.Bottom + D(12));
                _content.Size = new Size(width, help.Bottom);
                _content.Location = new Point(pad + _body.AutoScrollPosition.X, pad + _body.AutoScrollPosition.Y);
                _body.AutoScrollMinSize = new Size(0, help.Bottom + 2 * pad);
            }
            finally
            {
                _content.ResumeLayout(true);
                _body.ResumeLayout(true);
                arranging = false;
            }
        }

        _body.ClientSizeChanged += (_, _) => Arrange();
        DpiChangedAfterParent += (_, _) => Arrange();
        _status.TextChanged += (_, _) => Arrange();
        _lastFailure.TextChanged += (_, _) => Arrange();
        _confirmRepair.VisibleChanged += (_, _) => Arrange();
        _vanguardState.TextChanged += (_, _) => Arrange();
        _hint.TextChanged += (_, _) => Arrange();
        Arrange();
    }

    private bool IsCurrent(ForeignSkinCatalog catalog, string? path) =>
        _engines.IsEnabled(SkinEngineMode.Foreign)
        && string.Equals(path, _foreign.GamePath, StringComparison.OrdinalIgnoreCase)
        && (_state?.IsCurrent(catalog) ?? true);

    private void SyncFromEngines(string? notice = null)
    {
        if (_disposed) return;
        _syncingEnabled = true;
        try
        {
            _enabled.Checked = _engines.IsEnabled(SkinEngineMode.Foreign);
            if (_catalog is not null && !IsCurrent(_catalog, _catalogPath)) ClearCatalog();
            var settings = _settings.Load();
            int nearest = 0;
            for (int index = 1; index < ThresholdChoices.Length; index++)
                if (Math.Abs(ThresholdChoices[index] - settings.SkinWriteThresholdMs)
                    < Math.Abs(ThresholdChoices[nearest] - settings.SkinWriteThresholdMs)) nearest = index;
            _threshold.SelectedIndex = nearest;
            var target = _foreign.Target;
            _path.Text = target.IsValid ? target.GameDirectory : settings.ForeignSkinGamePath;
            bool pending = _state?.RecoveryPending == true || (!_enabled.Checked && _state?.NeedsRestore == true);
            if (pending)
            {
                _status.Text = "外服官方文件待还原。对局中会等待游戏退出，还原完成前请勿切换模式。";
                _lastFailure.Text = _foreign.LastError ?? _error ?? _foreign.Status;
                // 重试结果由服务通知，不能让上次操作的错误盖住还原成功的状态。
                _error = null;
            }
            else if (!_busy)
            {
                var serviceError = _foreign.LastError;
                // 服务已经记录的错误由服务负责清除，以免后台重试成功后界面仍显示旧消息。
                if (_error == serviceError) _error = null;
                string message = _error ?? serviceError ?? notice ?? _foreign.Status;
                _status.Text = message + (target.IsValid ? $"\r\n已识别：{target.ExecutablePath}" : "");
                _lastFailure.Text = serviceError != message ? serviceError ?? "" : "";
            }
        }
        finally { _syncingEnabled = false; }
        UpdateButtons();
    }

    private void ForeignChanged()
    {
        if (_disposed || !IsHandleCreated) return;
        if (!InvokeRequired)
        {
            if (IsHandleCreated) SyncFromEngines();
            return;
        }
        try { BeginInvoke(() => SyncFromEngines()); }
        catch (InvalidOperationException) { /* 通知排队前控件句柄已销毁。 */ }
    }

    private void SaveThreshold()
    {
        int index = Math.Clamp(_threshold.SelectedIndex, 0, ThresholdChoices.Length - 1);
        _settings.Update(settings => settings.SkinWriteThresholdMs = ThresholdChoices[index]);
    }

    private async Task ToggleEnabledAsync(bool enabled)
    {
        if (_busy || _disposed) return;
        _busy = true;
        _error = null;
        UpdateButtons();
        try
        {
            await _engines.SetEnabledAsync(SkinEngineMode.Foreign, enabled, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = error.Message; }
        finally { _busy = false; SyncFromEngines(); }
    }

    private void SetGamePath(string path)
    {
        if (_busy || _disposed) return;
        try
        {
            _error = _foreign.SetGamePath(path) ? null : _foreign.LastError
                ?? (path.Length == 0 ? "自动检测失败，请手动选择外服 Game 目录。" : "未识别外服客户端，请检查安装目录。");
        }
        catch (Exception error) { _error = "设置目录失败：" + error.Message; }
        SyncFromEngines();
    }

    private void BrowseGamePath()
    {
        using var dialog = new FolderBrowserDialog { Description = "选择 League of Legends 安装目录或 Game 目录", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) SetGamePath(dialog.SelectedPath);
    }

    private async Task RefreshCatalogAsync(CancellationToken token = default)
    {
        if (_busy || _disposed || _state?.RecoveryPending == true) return;
        if (!_engines.IsEnabled(SkinEngineMode.Foreign)) { _status.Text = "请先启用外服换肤。"; return; }
        _busy = true;
        _error = null;
        ClearCatalog();
        UpdateButtons();
        string? notice = null;
        try
        {
            _status.Text = "正在读取当前选人的英雄与客户端皮肤…";
            string path = _foreign.GamePath;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
            var catalog = await _foreign.ReadCatalogAsync(request.Token).ConfigureAwait(true);
            request.Token.ThrowIfCancellationRequested();
            if (_disposed) return;
            if (catalog is null)
            {
                _error = _foreign.LastError ?? "未能读取当前英雄与皮肤。";
                return;
            }
            if (!IsCurrent(catalog, path))
            {
                notice = "选人或客户端已变化，请重新读取英雄与皮肤。";
                return;
            }
            _catalog = catalog;
            _catalogPath = path;
            _champion.Text = $"当前英雄：{catalog.ChampionName}（{catalog.ChampionKey}）";
            foreach (var entry in catalog.Entries)
                _skins.Items.Add(new AntdUI.SelectItem(SkinLabel(entry), entry.SkinId));
            _skins.SelectedIndex = _skins.Items.Count > 0 ? 0 : -1;
            notice = $"已读取 {catalog.Entries.Count} 个客户端皮肤。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _error = "读取失败：" + error.Message;
            if (!_disposed) ClearCatalog();
        }
        finally { _busy = false; SyncFromEngines(notice); }
    }

    private static string SkinLabel(ForeignSkinCatalogEntry entry)
    {
        if (entry.IsBase) return entry.Name + "（基础）";
        string name = entry.IsChroma ? "    " + entry.Name + "（炫彩）" : entry.Name;
        return SkinOwnershipBadges.IsOwned(entry.SkinId) ? name + " · " + UiLanguage.T("已拥有") : name;
    }

    private void RefreshOwnershipBadges()
    {
        if (_disposed || _catalog is not { } catalog) return;
        for (int i = 0; i < catalog.Entries.Count && i < _skins.Items.Count; i++)
        {
            if (_skins.Items[i] is not AntdUI.SelectItem item) continue;
            string label = SkinLabel(catalog.Entries[i]);
            if (item.Text == label) continue;
            bool showingSelection = _skins.SelectedIndex == i && _skins.Text == item.Text;
            item.Text = label;
            if (showingSelection) _skins.Text = label;
        }
        _skins.Invalidate();
    }

    private async Task<bool> ApplyAsync(CancellationToken remoteToken = default)
    {
        remoteToken.ThrowIfCancellationRequested();
        if (_busy || _disposed || _state?.RecoveryPending == true) return false;
        var catalog = _catalog;
        if (catalog is null || !IsCurrent(catalog, _catalogPath))
        {
            ClearCatalog();
            SyncFromEngines("请先重新读取当前英雄与皮肤。");
            return false;
        }
        if (_skins.SelectedIndex < 0 || _skins.SelectedIndex >= catalog.Entries.Count)
        { _status.Text = "请选择要应用的皮肤。"; return false; }
        var entry = catalog.Entries[_skins.SelectedIndex];
        int skinId = entry.IsChroma ? entry.ParentSkinId : entry.SkinId;
        int chromaId = entry.IsChroma ? entry.SkinId : 0;
        _busy = true;
        _error = null;
        UpdateButtons();
        string? notice = null;
        try
        {
            _status.Text = "正在应用所选皮肤…";
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, remoteToken);
            var result = await _foreign.ApplyAsync(catalog.ChampionId, skinId, chromaId, request.Token).ConfigureAwait(true);
            if (result.Succeeded) notice = result.Message;
            else _error = result.Message;
            return result.Succeeded;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = "应用失败：" + error.Message; }
        finally { _busy = false; SyncFromEngines(notice); }
        return false;
    }

    private async Task<bool> RestoreAsync(CancellationToken remoteToken = default)
    {
        remoteToken.ThrowIfCancellationRequested();
        if (_busy || _disposed) return false;
        _busy = true;
        _error = null;
        UpdateButtons();
        string? notice = null;
        try
        {
            _status.Text = "正在检查外服官方文件的还原状态…";
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, remoteToken);
            var result = await Task.Run(() => _foreign.Restore("手动还原"), request.Token).ConfigureAwait(true);
            if (result.Succeeded) notice = result.Message;
            else _error = result.Message;
            return result.Succeeded;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = "还原失败：" + error.Message; }
        finally { _busy = false; SyncFromEngines(notice); }
        return false;
    }

    private async Task ConfirmRepairAsync()
    {
        if (_busy || _disposed || _state?.CanConfirmRepair != true) return;
        if (!DownloadLocationControl.Confirm(this, "确认已用 Riot Client 修复游戏",
            "请仅在 Riot Client 已完成游戏修复后确认。此操作会关闭外服换肤，保留并归档旧记录，停止按旧记录还原。"
            + "\r\n此操作本身不会修复游戏文件。尚未完成官方修复时请选择取消。")) return;
        _busy = true;
        _error = null;
        UpdateButtons();
        try
        {
            var result = await _state.ConfirmRepairAsync(_lifetime.Token);
            if (!result.Succeeded) _error = result.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = "归档失败。" + error.Message; }
        finally { _busy = false; SyncFromEngines(); }
    }

    private void ClearCatalog()
    {
        _catalog = null;
        _catalogPath = null;
        _skins.Items.Clear();
        _skins.SelectedIndex = -1;
        _champion.Text = "尚未读取当前英雄";
    }

    private void UpdateButtons()
    {
        if (_disposed) return;
        bool enabled = _engines.IsEnabled(SkinEngineMode.Foreign);
        bool pending = _state?.RecoveryPending == true;
        bool canSelect = enabled && !_busy && !pending;
        _refresh.Enabled = canSelect;
        _apply.Enabled = canSelect && _catalog is not null && _skins.Items.Count > 0;
        _skins.Enabled = canSelect && _catalog is not null;
        _restore.Enabled = !_busy;
        _confirmRepair.Visible = _state?.CanConfirmRepair == true;
        _confirmRepair.Enabled = !_busy;
        _detect.Enabled = _browse.Enabled = !_busy && !pending && _state?.NeedsRestore != true;
        _uninstallVanguard.Enabled = !_busy && _vanguardInstalled;
        _enabled.Enabled = !_busy && (enabled || !pending);
    }

    private void RefreshVanguardState()
    {
        _vanguardInstalled = VanguardUninstaller.IsInstalled;
        _vanguardState.Text = _vanguardInstalled
            ? "已检测到 Riot Vanguard，可在下方卸载；卸载后需重启电脑"
            : "未检测到 Riot Vanguard";
        _uninstallVanguard.Enabled = !_busy && _vanguardInstalled;
    }

    private async Task UninstallVanguardAsync()
    {
        if (_busy || !_vanguardInstalled) return;
        if (!DownloadLocationControl.Confirm(this, "卸载 Vanguard",
            "将调用 Riot Vanguard 官方卸载程序卸载反作弊组件。\r\n"
            + "请先退出 Riot 客户端和游戏；卸载完成后需要重启电脑。\r\n"
            + "重启后再次启动 Riot 客户端时，会自动重新安装 Vanguard。是否继续？")) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var restored = _foreign.Restore("卸载 Vanguard");
            if (!restored.Succeeded)
            {
                _error = "卸载前还原官方文件失败：" + restored.Message;
                _status.Text = _error;
                return;
            }
            _error = null;
            _status.Text = "正在启动 Vanguard 卸载程序，请按系统提示确认…";
            int exitCode = await VanguardUninstaller.UninstallAsync(_lifetime.Token).ConfigureAwait(true);
            RefreshVanguardState();
            _status.Text = exitCode is 0 or 3010
                ? "Vanguard 卸载已完成。请重启电脑后再启动 Riot 客户端。"
                : $"Vanguard 卸载程序已退出（代码 {exitCode}），请确认卸载是否完成。";
        }
        catch (OperationCanceledException) { }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            _status.Text = "已取消 Vanguard 卸载。";
        }
        catch (Exception error)
        {
            _error = "卸载 Vanguard 失败：" + error.Message;
            _status.Text = _error;
        }
        finally
        {
            _busy = false;
            RefreshVanguardState();
            UpdateButtons();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _foreign.Changed -= ForeignChanged;
            _engines.Changed -= ForeignChanged;
            try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    public void ApplyTheme(ThemePalette palette)
    {
        AntdContentTheme.Apply(this, palette);
        BackColor = _body.BackColor = _content.BackColor = Color.Transparent;
        ForeColor = palette.TextPrimary;
        foreach (var label in _content.Controls.OfType<AntdUI.Label>())
        {
            label.BackColor = Color.Transparent;
            label.ForeColor = palette.TextPrimary;
        }
        _enabled.BackColor = Color.Transparent;
        foreach (var card in _cards)
        {
            card.BackColor = Color.Transparent;
            card.Back = Color.Transparent;
            card.BorderColor = palette.Border;
            foreach (var label in card.Controls.OfType<AntdUI.Label>())
            {
                label.BackColor = Color.Transparent;
                label.ForeColor = palette.TextPrimary;
            }
        }
        _status.ForeColor = _hint.ForeColor = palette.TextSecondary;
        _lastFailure.ForeColor = palette.IsDark ? Color.LightCoral : Color.Firebrick;
        foreach (var input in new AntdUI.Input[] { _path, _skins, _threshold })
            input.BackColor = palette.SurfaceMuted;
    }
}
