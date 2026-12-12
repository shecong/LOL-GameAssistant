using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 外服换肤页：复用内存换肤内核，但固定走内核中继注入，面向 Riot 直营（外服）客户端。
/// 只负责安装目录、注入方式、英雄皮肤选择与启停，皮肤读写仍由内核完成。
/// </summary>
public sealed class ForeignSkinForm : UserControl, IThemeAware
{
    private readonly IForeignSkinService _foreign;
    private readonly ISkinEngineCoordinator _engines;
    private readonly IApplicationSettingsStore _settings;
    private readonly AntdUI.Switch _enabled = new() { Name = "ForeignSkinEnabled", Width = 52, Height = 30 };
    private readonly AntdUI.Input _path = new() { Name = "ForeignSkinGamePath", Dock = DockStyle.Fill, ReadOnly = true, PlaceholderText = "点「浏览…」或「自动检测」选择 League of Legends 安装目录" };
    private readonly AntdUI.Button _detect = new() { Name = "ForeignSkinDetect", Text = "自动检测", Width = 110, Height = 40 };
    private readonly AntdUI.Button _browse = new() { Name = "ForeignSkinBrowse", Text = "浏览…", Width = 90, Height = 40 };
    private static readonly string[] ChannelLabels =
    [
        "用户态窗口钩子（无需驱动）",
        "内核中继（需已签名驱动）",
        "内核回调表 KCT（需已签名驱动）"
    ];

    private readonly AntdUI.Label _channelLabel = new() { Text = "注入通道", Width = 90, Height = 32, TextAlign = ContentAlignment.MiddleLeft };
    private readonly AntdUI.Select _channel = new()
    {
        Name = "ForeignSkinChannel",
        Width = 380,
        Height = 36,
        List = true,
        DropDownArrow = true,
        AutoText = false,
        PlaceholderText = "选择注入通道"
    };
    private readonly AntdUI.Label _status = new() { Name = "ForeignSkinStatus", Dock = DockStyle.Top, Height = 62, Padding = new Padding(0, 8, 0, 0), Text = "尚未检测到外服客户端。" };
    private readonly AntdUI.Label _lastFailure = new() { Name = "ForeignSkinLastFailure", Dock = DockStyle.Top, Height = 44, Padding = new Padding(0, 4, 0, 0), ForeColor = Color.Firebrick, Text = "" };
    private readonly AntdUI.Label _champion = new() { Name = "ForeignSkinChampion", Dock = DockStyle.Top, Height = 40, Text = "尚未读取当前英雄" };
    private readonly AntdUI.Select _skins = new()
    {
        Name = "ForeignSkinEntries",
        Dock = DockStyle.Top,
        Height = 52,
        List = true,
        DropDownArrow = true,
        MaxCount = 16,
        AutoText = false,
        PlaceholderText = "启用后读取当前对局英雄的皮肤"
    };
    private readonly AntdUI.Button _refresh = new() { Name = "ForeignSkinRefresh", Text = "读取英雄与皮肤", Width = 156, Height = 42, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _apply = new() { Name = "ForeignSkinApply", Text = "应用所选皮肤", Width = 150, Height = 42 };
    private readonly AntdUI.Button _restore = new() { Name = "ForeignSkinRestore", Text = "恢复基础皮肤", Width = 150, Height = 42 };
    private readonly AntdUI.Label _hint = new()
    {
        Dock = DockStyle.Top,
        Height = 96,
        Padding = new Padding(8, 12, 8, 8),
        Text = "外服换肤复用助手已有的换肤内核，不改动游戏安装目录。\n注入只在对局开始前生效，切换皮肤后需要重新进入对局；退出游戏再关闭可完全释放模块。\n内核中继需要一个已签名并安装的 SkinCoreRelay 驱动；它不可用时会自动回退用户态注入（需以管理员运行助手）。"
    };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12) };
    private readonly CancellationTokenSource _lifetime = new();
    private SkinCoreReply? _catalog;
    private string? _error;
    private bool _syncingEnabled;
    private bool _busy;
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
        _channel.Items.AddRange([.. ChannelLabels.Select((label, index) => new AntdUI.SelectItem(label, index))]);
        _channel.SelectedIndex = 0;
        _channel.SelectedIndexChanged += (_, _) => ChannelChanged();
        _detect.Click += (_, _) => DetectGamePath();
        _browse.Click += (_, _) => BrowseGamePath();
        _refresh.Click += async (_, _) => await RefreshCatalogAsync();
        _apply.Click += async (_, _) => await ApplyAsync();
        _restore.Click += async (_, _) => await RestoreAsync();
        _foreign.Changed += ForeignChanged;
        _engines.Changed += SyncFromEngines;
        VisibleChanged += (_, _) => { if (Visible) SyncFromEngines(); };
        ApplyTheme(UiTheme.Palette);
        SyncFromEngines();
        UpdateButtons();
    }

    private void BuildLayout()
    {
        var heading = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        heading.Controls.Add(new AntdUI.Label
        {
            Text = "外服换肤",
            Anchor = AnchorStyles.Left,
            Height = 40,
            Width = 220,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(UiMetrics.FontFamily, 18, FontStyle.Bold),
            Margin = Padding.Empty
        }, 0, 0);
        var toggleRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 12, 0, 0), Margin = Padding.Empty };
        toggleRow.Controls.Add(new AntdUI.Label { Text = "启用外服换肤", Width = 120, Height = 32 });
        toggleRow.Controls.Add(_enabled);
        heading.Controls.Add(toggleRow, 1, 0);

        var pathRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 48, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 8));
        pathRow.Controls.Add(_path, 0, 0);
        pathRow.Controls.Add(_detect, 1, 0);
        pathRow.Controls.Add(_browse, 2, 0);

        var channelRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false, Margin = Padding.Empty };
        channelRow.Controls.Add(_channelLabel);
        channelRow.Controls.Add(_channel);
        channelRow.Controls.Add(new AntdUI.Label
        {
            Text = "内核通道需已签名并安装 SkinCoreRelay 驱动，不可用时自动回退用户态",
            AutoSize = true,
            Height = 32,
            Padding = new Padding(12, 6, 0, 0)
        });

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, WrapContents = true, Margin = Padding.Empty };
        buttons.Controls.AddRange([_refresh, _apply, _restore]);

        _body.Controls.Add(_hint);
        _body.Controls.Add(buttons);
        _body.Controls.Add(_skins);
        _body.Controls.Add(_champion);
        _body.Controls.Add(_lastFailure);
        _body.Controls.Add(_status);
        _body.Controls.Add(channelRow);
        _body.Controls.Add(pathRow);
        _body.Controls.Add(heading);
        Controls.Add(_body);
    }

    private void SyncFromEngines()
    {
        if (_disposed) return;
        _syncingEnabled = true;
        try
        {
            _enabled.Checked = _engines.IsEnabled(SkinEngineMode.Foreign);
            int channel = (int)_foreign.Channel;
            _channel.SelectedIndex = _channel.Items.Count == 0 ? -1 : Math.Clamp(channel, 0, _channel.Items.Count - 1);
            _path.Text = _foreign.Target.IsValid
                ? _foreign.GamePath
                : _settings.Load().ForeignSkinGamePath;
            string live = _foreign.Status + (_foreign.Target.IsValid ? $"\r\n已识别：{_foreign.Target.ExecutablePath}" : "");
            _status.Text = _error ?? live;
            _channel.Enabled = !_enabled.Checked;
            if (!string.IsNullOrEmpty(_error)) _lastFailure.Text = "";
            else if (!IsElevated()) _lastFailure.Text = "提示：助手当前未以管理员运行，窗口钩子注入需要管理员权限。";
            else if (_foreign.VanguardActive)
                _lastFailure.Text = _foreign.Channel == SkinInjectionChannel.Classic
                    ? "检测到 Vanguard（vgc/vgk）正在运行：用户态注入会被内核拒绝，请改用内核通道（需已签名驱动），或换到未启用 Vanguard 的客户端。"
                    : "检测到 Vanguard（vgc/vgk）正在运行：内核通道需要已签名并安装的驱动，否则注入同样会被拒。";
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
        catch (SkinCoreException error)
        {
            _error = Describe(error);
            _status.Text = _error;
            _lastFailure.Text = _error;
            _syncingEnabled = true;
            try { _enabled.Checked = _engines.IsEnabled(SkinEngineMode.Foreign); } finally { _syncingEnabled = false; }
        }
        catch (Exception error) { _error = "切换外服换肤失败：" + error.Message; _status.Text = _error; _lastFailure.Text = _error; }
        finally { _busy = false; SyncFromEngines(); }
    }

    private void ChannelChanged()
    {
        if (_syncingEnabled) return;
        try
        {
            _foreign.SetChannel((SkinInjectionChannel)Math.Max(0, _channel.SelectedIndex));
            _error = null;
        }
        catch (SkinCoreException error)
        {
            _error = Describe(error);
            _status.Text = _error;
            SyncFromEngines();
        }
    }

    private void DetectGamePath()
    {
        try
        {
            bool ok = _foreign.SetGamePath("");
            _path.Text = ok ? _foreign.GamePath : "";
            _status.Text = ok ? $"已自动检测到外服客户端：{_foreign.Target.ExecutablePath}" : "未能自动检测，请手动选择 League of Legends 安装目录。";
        }
        catch (Exception error) { _status.Text = "检测失败：" + error.Message; }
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
            if (!ok) _lastFailure.Text = "该目录内没有 League of Legends.exe，请选择安装根目录或 Game 目录。";
            else _lastFailure.Text = "";
        }
        catch (Exception error) { _status.Text = "设置目录失败：" + error.Message; }
    }

    private async Task RefreshCatalogAsync()
    {
        if (!_engines.IsEnabled(SkinEngineMode.Foreign)) { _status.Text = "请先启用外服换肤。"; return; }
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            _status.Text = "正在读取当前对局英雄…";
            SkinCoreReply catalog = await _foreign.GetCatalogAsync(_lifetime.Token).ConfigureAwait(true);
            _catalog = catalog;
            _champion.Text = string.IsNullOrEmpty(catalog.Model) ? "当前对局尚未读取到英雄" : $"当前英雄：{catalog.Model}";
            _skins.Items.Clear();
            foreach (SkinEntry entry in catalog.Entries)
                _skins.Items.Add(new AntdUI.SelectItem(string.IsNullOrEmpty(entry.Name) ? $"皮肤 {entry.SkinNum}" : entry.Name, entry.EntryId));
            _skins.SelectedIndex = catalog.Entries.Count > 0 ? 0 : -1;
            _status.Text = catalog.Entries.Count == 0 ? "当前对局没有可用皮肤条目（请进入对局后重试）。" : $"已读取 {catalog.Entries.Count} 个皮肤条目。";
        }
        catch (OperationCanceledException) { }
        catch (SkinCoreException error) { _lastFailure.Text = Describe(error); _status.Text = _lastFailure.Text; ClearCatalog(); }
        catch (Exception error) { _lastFailure.Text = "读取失败：" + error.Message; _status.Text = _lastFailure.Text; ClearCatalog(); }
        finally { _busy = false; UpdateButtons(); }
    }

    private async Task ApplyAsync()
    {
        if (_busy) return;
        if (_catalog is not { } catalog || string.IsNullOrEmpty(catalog.Session)) { _status.Text = "请先读取当前英雄与皮肤。"; return; }
        if (_skins.SelectedIndex < 0 || _skins.SelectedIndex >= catalog.Entries.Count) { _status.Text = "请选择要应用的皮肤。"; return; }
        SkinEntry entry = catalog.Entries[_skins.SelectedIndex];
        _busy = true;
        UpdateButtons();
        try
        {
            _status.Text = $"正在应用：{entry.Name}…";
            SkinCoreReply result = await _foreign.ApplyAsync(catalog.Session, entry.EntryId, _lifetime.Token).ConfigureAwait(true);
            _status.Text = result.StateVerified ? $"已应用：{entry.Name}" : "请求已提交，但游戏内状态尚未验证。";
        }
        catch (OperationCanceledException) { }
        catch (SkinCoreException error) { _status.Text = Describe(error); }
        catch (Exception error) { _status.Text = "应用失败：" + error.Message; }
        finally { _busy = false; UpdateButtons(); }
    }

    private async Task RestoreAsync()
    {
        if (_busy) return;
        if (_catalog is not { } catalog || string.IsNullOrEmpty(catalog.Session)) { _status.Text = "请先读取当前英雄与皮肤。"; return; }
        _busy = true;
        UpdateButtons();
        try
        {
            _status.Text = "正在恢复基础皮肤…";
            SkinCoreReply result = await _foreign.RestoreAsync(catalog.Session, _lifetime.Token).ConfigureAwait(true);
            _status.Text = result.Ok ? "已恢复基础皮肤。" : "恢复请求未确认，请退出对局后重试。";
        }
        catch (OperationCanceledException) { }
        catch (SkinCoreException error) { _status.Text = Describe(error); }
        catch (Exception error) { _status.Text = "恢复失败：" + error.Message; }
        finally { _busy = false; UpdateButtons(); }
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
        _apply.Enabled = enabled && !_busy && _catalog is not null;
        _restore.Enabled = enabled && !_busy && _catalog is not null;
        _detect.Enabled = !_busy;
        _browse.Enabled = !_busy;
        _enabled.Enabled = !_busy;
    }

    private static string Describe(SkinCoreException error)
    {
        string tail = error.Details is { } details && (details.Win32 is not null || !string.IsNullOrEmpty(details.Stage))
            ? $"（stage={details.Stage ?? "-"}, win32={(details.Win32?.ToString() ?? "-")}）"
            : "";
        return error.Code switch
        {
            "foreign_skin_game_missing" => "未找到外服 League of Legends.exe，请先选择正确的安装目录。",
            "foreign_skin_game_running" => "请先退出对局，再启用外服换肤。",
            "foreign_skin_relay_locked" => "请先关闭外服换肤，再切换注入方式。",
            "standard_windows_hook_rejected" => "Windows 拒绝安装窗口钩子" + HookHint(error) + tail,
            "kernel_driver_unavailable" => "内核中继驱动不可用（未签名或未安装）。安装 SkinCoreRelay 驱动后可在本页重新开启中继，当前请使用用户态注入。" + tail,
            "driver_status_not_supported" => "当前内核不支持驱动预检，已按用户态注入处理。",
            "hybrid_files_missing" => "缺少 Tools\\SkinCoreHybrid 组件，已按用户态注入处理。",
            "core_mode_busy" => "换肤内核正在处理请求，请稍后重试。",
            "core_mode_not_supported" => "当前内核不支持切换注入方式。",
            "skin_engine_file_selected" => "游戏外换肤正在运行，请先关闭它。",
            "game_window_not_found" => "尚未找到游戏窗口，请进入对局后重试。",
            "game_window_not_ready" => "游戏窗口还在加载（窗口尺寸尚未就绪），请等进入对局画面后重试。",
            _ => $"{error.Code}：{error.Message}" + tail
        };
    }

    /// <summary>SetWindowsHookEx 失败的常见 Win32 码给出可操作提示。</summary>
    private static string HookHint(SkinCoreException error)
    {
        // 宿主已用一次远端预留确认目标拒绝写入：这不是权限层级问题，是反作弊内核拦截。
        if (error.Details?.TargetProtected == true)
            return "：游戏客户端带有反作弊（Vanguard/ACE），用户态窗口钩子被内核直接拒绝。"
                 + "请改用内核中继（需已签名的 SkinCoreRelay 驱动）或文件换肤；国服客户端可继续使用经典通道。";
        return error.Details?.Win32 switch
        {
            5 => "：权限层级不一致。请以管理员运行助手，并确认游戏不是以更高权限启动；"
                 + "若客户端带反作弊（Vanguard/TP），用户态通道会被内核直接拒绝，需改用内核通道。",
            87 => "：游戏窗口线程已失效（可能刚退出对局或切换了窗口），请重新进入对局后重试。",
            126 or 127 => "：换肤核心 DLL 无法被游戏加载（路径或依赖缺失），请确认 Tools\\SkinCore 完整。",
            1400 => "：窗口句柄无效，请重新进入对局。",
            _ => "。"
        };
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        AntdContentTheme.Apply(this, palette);
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        _body.BackColor = palette.Surface;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _foreign.Changed -= ForeignChanged;
            _engines.Changed -= SyncFromEngines;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
