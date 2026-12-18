using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 外服换肤页：落盘 WAD 补丁引擎，目录单独指向 Riot 直营客户端。
/// 只使用客户端自带皮肤，不再有注入通道和内核中继的选项。
/// </summary>
public sealed class ForeignSkinForm : UserControl, IThemeAware
{
    private readonly IForeignSkinService _foreign;
    private readonly ISkinEngineCoordinator _engines;
    private readonly IApplicationSettingsStore _settings;
    private readonly AntdUI.Switch _enabled = new() { Name = "ForeignSkinEnabled", Width = 52, Height = 30 };
    private readonly AntdUI.Switch _random = new() { Name = "ForeignRandomSkin", Width = 52, Height = 30 };
    private readonly AntdUI.Switch _historic = new() { Name = "ForeignHistoricSkin", Width = 52, Height = 30 };
    /// <summary>写盘阈值候选（毫秒），对应 Rose 的 injection_threshold 0.35–2.0s。</summary>
    private static readonly int[] ThresholdChoices = [350, 500, 750, 1000, 1500, 2000];
    private readonly AntdUI.Select _threshold = new() { Name = "ForeignSkinThreshold", Width = 132, Height = 32, List = true };
    private readonly AntdUI.Input _path = new() { Name = "ForeignSkinGamePath", ReadOnly = true, PlaceholderText = "点「浏览…」或「自动检测」选择 League of Legends 安装目录" };
    private readonly AntdUI.Button _detect = new() { Name = "ForeignSkinDetect", Text = "自动检测", Width = 110, Height = 40 };
    private readonly AntdUI.Button _browse = new() { Name = "ForeignSkinBrowse", Text = "浏览…", Width = 90, Height = 40 };
    private readonly AntdUI.Label _status = new() { Name = "ForeignSkinStatus", TextMultiLine = true };
    private readonly AntdUI.Label _lastFailure = new() { Name = "ForeignSkinLastFailure", TextMultiLine = true, Visible = false };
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
    private string? _error;
    private bool _syncingEnabled;
    private bool _busy;
    private bool _vanguardInstalled;
    private bool _disposed;

    public ForeignSkinForm(IForeignSkinService foreign, ISkinEngineCoordinator engines, IApplicationSettingsStore settings)
    {
        _foreign = foreign;
        _engines = engines;
        _settings = settings;
        Dock = DockStyle.Fill;
        Font = new Font(UiMetrics.FontFamily, 10);
        Name = "ForeignSkinPage";
        BuildLayout();
        _enabled.CheckedChanged += async (_, _) => { if (!_syncingEnabled) await ToggleEnabledAsync(_enabled.Checked); };
        _detect.Click += (_, _) => DetectGamePath();
        _browse.Click += (_, _) => BrowseGamePath();
        _refresh.Click += async (_, _) => await RefreshCatalogAsync();
        _apply.Click += async (_, _) => await ApplyAsync();
        _restore.Click += (_, _) => Restore();
        _uninstallVanguard.Click += async (_, _) => await UninstallVanguardAsync();
        _random.CheckedChanged += (_, _) => { if (!_syncingEnabled) SaveModes(); };
        _historic.CheckedChanged += (_, _) => { if (!_syncingEnabled) SaveModes(); };
        _threshold.SelectedIndexChanged += (_, _) => { if (!_syncingEnabled) SaveThreshold(); };
        _foreign.Changed += ForeignChanged;
        _engines.Changed += SyncFromEngines;
        VisibleChanged += (_, _) => { if (Visible) { SyncFromEngines(); RefreshVanguardState(); } };
        ApplyTheme(UiTheme.Palette);
        SyncFromEngines();
        RefreshVanguardState();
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
        var directory = Card("游戏目录", _path, _detect, _browse, _status, _lastFailure, _vanguardState, _uninstallVanguard);
        var selection = Card("英雄与皮肤", _champion, _skins, _refresh, _apply, _restore);
        var randomLabel = Label("随机皮肤");
        var historicLabel = Label("历史皮肤");
        var thresholdLabel = Label("写盘阈值");
        var options = Card("换肤选项", randomLabel, _random, historicLabel, _historic, thresholdLabel, _threshold);
        var help = Card("使用说明", _hint);
        foreach (int ms in ThresholdChoices) _threshold.Items.Add($"{ms / 1000.0:0.00} 秒");
        _body.Controls.Add(_content);
        Controls.Add(_body);

        bool arranging = false;
        void Arrange()
        {
            if (arranging || _disposed || _body.ClientSize.Width <= 0) return;
            arranging = true;
            _content.SuspendLayout();
            try
            {
                int D(int value) => LogicalToDeviceUnits(value);
                int pad = D(18), gap = D(14);
                int width = Math.Max(D(340), _body.ClientSize.Width - 2 * pad);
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
                int vanguardY = y + D(4);
                _uninstallVanguard.SetBounds(width - pad - D(136), vanguardY, D(136), D(40));
                _vanguardState.SetBounds(pad, vanguardY, Math.Max(D(80), inside - D(146)), D(40));
                y = Math.Max(_vanguardState.Bottom, _uninstallVanguard.Bottom);
                directory.SetBounds(0, D(54), width, y + D(14));

                bool split = width >= D(900);
                int side = split ? Math.Clamp(width / 3, D(300), D(420)) : width;
                int left = split ? width - side - gap : width;
                int field = left - 2 * pad;
                bool wrap = field < D(480);
                _champion.SetBounds(pad, D(46), field, D(28));
                _skins.SetBounds(pad, D(78), field, D(42));
                _refresh.SetBounds(pad, D(134), D(156), D(42));
                _apply.SetBounds(pad + D(162), D(134), D(144), D(42));
                _restore.SetBounds(wrap ? pad : left - pad - D(150), D(wrap ? 180 : 134), D(150), D(42));
                selection.SetBounds(0, directory.Bottom + gap, left, D(wrap ? 236 : 192));

                void Option(Control label, Control input, int top, int inputWidth, int inputHeight)
                {
                    label.SetBounds(pad, D(top), side - 2 * pad - D(inputWidth + 8), D(42));
                    input.SetBounds(side - pad - D(inputWidth), D(top + (42 - inputHeight) / 2), D(inputWidth), D(inputHeight));
                }
                Option(randomLabel, _random, 46, 52, 30);
                Option(historicLabel, _historic, 90, 52, 30);
                Option(thresholdLabel, _threshold, 134, 132, 38);
                options.SetBounds(split ? left + gap : 0, split ? selection.Top : selection.Bottom + gap, side, D(192));

                _hint.SetBounds(pad, D(48), inside, Measure(_hint, inside));
                help.SetBounds(0, options.Bottom + gap, width, _hint.Bottom + D(12));
                _content.Size = new Size(width, help.Bottom);
                _content.Location = new Point(pad + _body.AutoScrollPosition.X, pad + _body.AutoScrollPosition.Y);
                _body.AutoScrollMinSize = new Size(width + 2 * pad, help.Bottom + 2 * pad);
            }
            finally { _content.ResumeLayout(true); arranging = false; }
        }

        _body.ClientSizeChanged += (_, _) => Arrange();
        DpiChangedAfterParent += (_, _) => Arrange();
        _status.TextChanged += (_, _) => Arrange();
        _lastFailure.TextChanged += (_, _) => Arrange();
        _vanguardState.TextChanged += (_, _) => Arrange();
        _hint.TextChanged += (_, _) => Arrange();
        Arrange();
    }

    private void SyncFromEngines()
    {
        if (_disposed) return;
        _syncingEnabled = true;
        try
        {
            _enabled.Checked = _engines.IsEnabled(SkinEngineMode.Foreign);
            var modes = _settings.Load();
            _random.Checked = modes.RandomSkinEnabled;
            _historic.Checked = modes.HistoricSkinEnabled;
            int nearest = 0;
            for (int index = 1; index < ThresholdChoices.Length; index++)
                if (Math.Abs(ThresholdChoices[index] - modes.SkinWriteThresholdMs)
                    < Math.Abs(ThresholdChoices[nearest] - modes.SkinWriteThresholdMs)) nearest = index;
            _threshold.SelectedIndex = nearest;
            _path.Text = _foreign.Target.IsValid ? _foreign.GamePath : _settings.Load().ForeignSkinGamePath;
            string live = _foreign.Status + (_foreign.Target.IsValid ? $"\r\n已识别：{_foreign.Target.ExecutablePath}" : "");
            _status.Text = _error ?? live;
            _lastFailure.Text = _error is null ? "" : _foreign.LastError ?? "";
        }
        finally { _syncingEnabled = false; }
        UpdateButtons();
    }

    private void ForeignChanged()
    {
        if (_disposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(SyncFromEngines);
        else SyncFromEngines();
    }

    private void SaveModes()
    {
        _settings.Update(settings =>
        {
            settings.RandomSkinEnabled = _random.Checked;
            settings.HistoricSkinEnabled = _historic.Checked;
        });
        // 清掉插件写下的 modes.json，插件 Alt+R/Alt+H 下次切换时会重新写。
        LOL_GameAssistant.Infrastructure.Skins.SkinModeFiles.Clear();
    }

    private void SaveThreshold()
    {
        int index = Math.Clamp(_threshold.SelectedIndex, 0, ThresholdChoices.Length - 1);
        _settings.Update(settings => settings.SkinWriteThresholdMs = ThresholdChoices[index]);
    }

    private async Task ToggleEnabledAsync(bool enabled)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            await _engines.SetEnabledAsync(SkinEngineMode.Foreign, enabled, _lifetime.Token).ConfigureAwait(true);
            _error = null;
            if (!enabled) ClearCatalog();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _error = error.Message;
            _status.Text = _error;
            _syncingEnabled = true;
            try { _enabled.Checked = _engines.IsEnabled(SkinEngineMode.Foreign); } finally { _syncingEnabled = false; }
        }
        finally { _busy = false; SyncFromEngines(); }
    }

    private void DetectGamePath()
    {
        try
        {
            bool ok = _foreign.SetGamePath("");
            _path.Text = ok ? _foreign.GamePath : "";
            _status.Text = ok ? $"已自动检测到外服客户端：{_foreign.Target.ExecutablePath}" : "未能自动检测，请手动选择 League of Legends 安装目录。";
            _error = ok ? null : "自动检测失败：请手动选择 Game 目录。";
        }
        catch (Exception error) { _status.Text = "检测失败：" + error.Message; }
        SyncFromEngines();
    }

    private void BrowseGamePath()
    {
        using var dialog = new FolderBrowserDialog { Description = "选择 League of Legends 安装目录或 Game 目录", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            bool ok = _foreign.SetGamePath(dialog.SelectedPath);
            _path.Text = ok ? _foreign.GamePath : dialog.SelectedPath;
            _status.Text = ok ? $"已识别外服客户端：{_foreign.Target.ExecutablePath}" : "该目录内没有 League of Legends.exe。";
            _error = ok ? null : "该目录内没有 League of Legends.exe，请选择安装根目录或 Game 目录。";
        }
        catch (Exception error) { _status.Text = "设置目录失败：" + error.Message; }
        SyncFromEngines();
    }

    private async Task RefreshCatalogAsync()
    {
        if (!_engines.IsEnabled(SkinEngineMode.Foreign)) { _status.Text = "请先启用外服换肤。"; return; }
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            _status.Text = "正在读取当前选人的英雄与客户端皮肤…";
            var catalog = await _foreign.ReadCatalogAsync(_lifetime.Token).ConfigureAwait(true);
            _catalog = catalog;
            _champion.Text = catalog is null ? "当前选人尚未读取到英雄" : $"当前英雄：{catalog.ChampionName}（{catalog.ChampionKey}）";
            _skins.Items.Clear();
        foreach (var entry in catalog?.Entries ?? [])
        {
            string label = entry.IsChroma
                ? "    " + entry.Name + (entry.Owned ? "（炫彩）" : "（炫彩 · 未拥有）")
                : entry.Name + (entry.IsBase ? "（基础）" : entry.Owned ? "" : "（未拥有）");
            _skins.Items.Add(new AntdUI.SelectItem(label, entry.SkinId));
        }
            _skins.SelectedIndex = _skins.Items.Count > 0 ? 0 : -1;
            _status.Text = _foreign.LastError ?? (catalog is null ? "读取失败" : $"已读取 {catalog.Entries.Count} 个客户端皮肤。");
            _error = _foreign.LastError;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = "读取失败：" + error.Message; _status.Text = _error; ClearCatalog(); }
        finally { _busy = false; UpdateButtons(); }
    }

    private async Task ApplyAsync()
    {
        if (_busy) return;
        if (_catalog is null) { _status.Text = "请先读取当前英雄与皮肤。"; return; }
        if (_skins.SelectedIndex < 0 || _skins.SelectedIndex >= _catalog.Entries.Count)
        { _status.Text = "请选择要应用的皮肤。"; return; }
        var entry = _catalog.Entries[_skins.SelectedIndex];
        int skinId = entry.IsChroma ? entry.ParentSkinId : entry.SkinId;
        int chromaId = entry.IsChroma ? entry.SkinId : 0;
        _busy = true;
        UpdateButtons();
        try
        {
            _status.Text = "正在写入外服游戏文件…";
            var result = await _foreign.ApplyAsync(_catalog.ChampionId, skinId, chromaId, _lifetime.Token).ConfigureAwait(true);
            _status.Text = result.Message;
            _error = result.Succeeded ? null : result.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _error = "应用失败：" + error.Message; _status.Text = _error; }
        finally { _busy = false; SyncFromEngines(); }
    }

    private void Restore()
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var result = _foreign.Restore("手动还原");
            _status.Text = result.Message;
            _error = result.Succeeded ? null : result.Message;
        }
        catch (Exception error) { _error = "还原失败：" + error.Message; _status.Text = _error; }
        finally { _busy = false; SyncFromEngines(); }
    }

    private void ClearCatalog()
    {
        _catalog = null;
        _skins.Items.Clear();
        _skins.SelectedIndex = -1;
        _champion.Text = "尚未读取当前英雄";
    }

    private void UpdateButtons()
    {
        bool enabled = _engines.IsEnabled(SkinEngineMode.Foreign);
        _refresh.Enabled = enabled && !_busy;
        _apply.Enabled = enabled && !_busy && _catalog is not null && _skins.Items.Count > 0;
        _restore.Enabled = !_busy;
        _detect.Enabled = !_busy;
        _browse.Enabled = !_busy;
        _uninstallVanguard.Enabled = !_busy && _vanguardInstalled;
        _enabled.Enabled = !_busy;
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
        if (disposing)
        {
            _disposed = true;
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
        _enabled.BackColor = _random.BackColor = _historic.BackColor = Color.Transparent;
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
