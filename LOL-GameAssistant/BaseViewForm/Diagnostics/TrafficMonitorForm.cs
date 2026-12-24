using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public sealed class TrafficMonitorForm : UserControl, IThemeAware
{
    private readonly NetworkTrafficService _traffic;
    private readonly IApplicationSettingsStore _settings;
    private readonly AntdUI.Switch _monitoring = new() { Name = "TrafficMonitoringEnabled", Width = 52, Height = 30 };
    private bool _updatingMonitoring;

    private readonly AntdUI.Table _grid = new()
    {
        Name = "networkTrafficTable",
        Dock = DockStyle.Fill,
        Bordered = true,
        FixedHeader = true,
        RowHeight = 48,
        RowHeightHeader = 38
    };

    private readonly TrafficRow[] _rows = NetworkTrafficService.Modules.Select(info => new TrafficRow(info)).ToArray();
    private readonly AntdUI.Label _summary = new() { Dock = DockStyle.Top, Height = 58, TextMultiLine = true, Padding = new Padding(8, 0, 8, 0) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Dictionary<NetworkModule, (long Up, long Down)> _previous = [];
    private long _lastTick = Environment.TickCount64;
    private bool _refreshing;

    public TrafficMonitorForm() : this(NetworkTrafficService.Shared)
    {
    }

    public TrafficMonitorForm(NetworkTrafficService traffic, IApplicationSettingsStore? settings = null)
    {
        _traffic = traffic;
        _settings = settings ?? LOL_GameAssistant.Bootstrap.AppCompositionRoot.ApplicationSettingsStore;
        _monitoring.Checked = _settings.Load().TrafficMonitoringEnabled;
        _traffic.SetMonitoringEnabled(_monitoring.Checked);
        Dock = DockStyle.Fill;
        Font = new Font(UiMetrics.FontFamily, 9F);
        Padding = new Padding(8);
        var hint = new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 100,
            TextMultiLine = true,
            Padding = new Padding(8),
            Text = "流量监控与网络管控\n流量监控默认关闭，仅统计开启期间的流量。表格中的“允许联网”开关独立控制访问权限。\n统计 HTTP / WebSocket 正文，不含协议开销；本机通信单独列出，不代表游戏客户端自身的公网流量。"
        };
        var actions = new FlowLayoutPanel { Name = "networkTrafficActions", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(4), WrapContents = true };
        var weak = new AntdUI.Button { Text = "弱网模式（关闭可选公网）", AutoSize = true };
        weak.Click += (_, _) => ChangeAll(false, publicOnly: true);
        var restore = new AntdUI.Button { Text = "允许所有模块访问", AutoSize = true };
        restore.Click += (_, _) => ChangeAll(true, publicOnly: false);
        var reset = new AntdUI.Button { Text = "清空本次统计", AutoSize = true };
        reset.Click += (_, _) => { _traffic.ResetCounters(); _previous.Clear(); RefreshSnapshot(); };
        actions.Controls.AddRange([weak, restore, reset]);
        _grid.Columns.Add(new AntdUI.ColumnSwitch("Access", "允许联网") { Width = "88", Fixed = true });
        _grid.Columns.Add(new AntdUI.Column("Name", "模块") { Width = "160" });
        _grid.Columns.Add(new AntdUI.Column("Description", "访问内容 / 影响") { LineBreak = true }
            .SetWidthFill().SetMinWidth(240));
        foreach (var (key, title, width) in new[] {
            ("Requests", "请求 / 连接", "100"), ("Blocked", "已拦截", "85"),
            ("Upload", "上传", "100"), ("Download", "下载", "100"), ("Rate", "上传 / 下载速度", "180") })
            _grid.Columns.Add(new AntdUI.Column(key, title) { Width = width });
        _grid.DataSource = _rows;
        foreach (var row in _rows.Where(row => row.AlwaysEnabled)) _grid.SetRowEnable(row, false, false);
        _grid.CheckedChanged += (_, e) =>
        {
            if (_refreshing || e.Record is not TrafficRow row) return;
            if (row.AlwaysEnabled) { RefreshSnapshot(); return; }
            try { _traffic.SetEnabled(row.Module, e.Value); RefreshSnapshot(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { RefreshSnapshot(); _summary.Text = "保存网络设置失败：" + ex.Message; }
        };
        Controls.Add(_grid);
        Controls.Add(_summary);
        Controls.Add(actions);
        Controls.Add(hint);
        var monitoringRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(8), WrapContents = false };
        monitoringRow.Controls.Add(new AntdUI.Label { Text = "启用流量监控", Width = 140, Height = 30 });
        monitoringRow.Controls.Add(_monitoring);
        Controls.Add(monitoringRow);
        _monitoring.CheckedChanged += (_, _) => ToggleMonitoring();
        _timer.Tick += (_, _) =>
        {
            if (PageActivity.IsActive(this) && FindForm()?.WindowState != FormWindowState.Minimized)
                RefreshSnapshot();
        };
        VisibleChanged += (_, _) => UpdateMonitoringActivity();
        Disposed += (_, _) => _timer.Dispose();
        UpdateMonitoringActivity();
        UiTheme.Apply(this);
    }

    private void ToggleMonitoring()
    {
        if (_updatingMonitoring) return;
        try
        {
            _settings.Update(settings => settings.TrafficMonitoringEnabled = _monitoring.Checked);
            _traffic.SetMonitoringEnabled(_monitoring.Checked);
            UpdateMonitoringActivity();
        }
        catch (Exception error)
        {
            _updatingMonitoring = true;
            try { _monitoring.Checked = _traffic.MonitoringEnabled; } finally { _updatingMonitoring = false; }
            _summary.Text = "保存流量监控设置失败：" + error.Message;
        }
    }

    private void UpdateMonitoringActivity()
    {
        if (IsDisposed || Disposing) return;
        _updatingMonitoring = true;
        try { _monitoring.Checked = _traffic.MonitoringEnabled; }
        finally { _updatingMonitoring = false; }
        _timer.Enabled = Visible && _traffic.MonitoringEnabled;
        _previous.Clear(); _lastTick = Environment.TickCount64;
        RefreshSnapshot();
    }

    private void ChangeAll(bool enabled, bool publicOnly)
    {
        try { foreach (var info in NetworkTrafficService.Modules.Where(m => !m.AlwaysEnabled && (!publicOnly || !m.Local))) _traffic.SetEnabled(info.Module, enabled); RefreshSnapshot(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { RefreshSnapshot(); _summary.Text = "保存网络设置失败：" + ex.Message; }
    }

    private void RefreshSnapshot()
    {
        var snapshots = _traffic.Snapshot();
        long now = Environment.TickCount64;
        double seconds = Math.Max(0.001, (now - _lastTick) / 1000d);
        _lastTick = now;
        _refreshing = true;
        try
        {
            for (int i = 0; i < snapshots.Length; i++)
            {
                var s = snapshots[i]; var row = _rows[i];
                var previous = _previous.GetValueOrDefault(s.Info.Module, (s.Uploaded, s.Downloaded));
                row.Access = s.Enabled;
                row.Requests = s.Requests.ToString("N0");
                row.Blocked = s.Blocked.ToString("N0");
                row.Upload = FormatBytes(s.Uploaded);
                row.Download = FormatBytes(s.Downloaded);
                row.Rate = $"{FormatBytes((long)(Math.Max(0, s.Uploaded - previous.Item1) / seconds))}/s / {FormatBytes((long)(Math.Max(0, s.Downloaded - previous.Item2) / seconds))}/s";
                _previous[s.Info.Module] = (s.Uploaded, s.Downloaded);
            }
            var external = snapshots.Where(s => !s.Info.Local).ToArray();
            _summary.Text = $"公网：↑ {FormatBytes(external.Sum(s => s.Uploaded))}  ↓ {FormatBytes(external.Sum(s => s.Downloaded))}    本机：{FormatBytes(snapshots.Where(s => s.Info.Local).Sum(s => s.Uploaded + s.Downloaded))}    已关闭 {snapshots.Count(s => !s.Enabled)} 个模块    已拦截 {snapshots.Sum(s => s.Blocked):N0} 次";
            if (!_traffic.MonitoringEnabled) _summary.Text = "流量监控已关闭，不统计流量；各模块联网权限仍然生效。";
        }
        finally { _refreshing = false; }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.00} GB",
        >= 1024 * 1024 => $"{bytes / (1024d * 1024):0.00} MB",
        >= 1024 => $"{bytes / 1024d:0.0} KB",
        _ => $"{bytes} B"
    };

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        AntdContentTheme.Apply(_grid, palette);
    }

    private sealed class TrafficRow(NetworkModuleInfo info) : AntdUI.NotifyProperty
    {
        public NetworkModule Module => info.Module;
        public string Name => info.Name;
        public bool AlwaysEnabled => info.AlwaysEnabled;
        public string Description => (info.Local ? "[本机] " : "[公网] ") + info.Description +
            (AlwaysEnabled ? " · " + UiLanguage.T("基础功能，始终开启") : "");
        private bool _access;
        public bool Access { get => _access; set => Set(ref _access, value); }
        private string _requests = "0", _blocked = "0", _upload = "0 B", _download = "0 B", _rate = "0 B/s / 0 B/s";
        public string Requests { get => _requests; set => Set(ref _requests, value); }
        public string Blocked { get => _blocked; set => Set(ref _blocked, value); }
        public string Upload { get => _upload; set => Set(ref _upload, value); }
        public string Download { get => _download; set => Set(ref _download, value); }
        public string Rate { get => _rate; set => Set(ref _rate, value); }

        private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value; OnPropertyChanged(name);
        }
    }
}
