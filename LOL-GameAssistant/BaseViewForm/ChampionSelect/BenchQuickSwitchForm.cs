using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using Button = AntdUI.Button;
using Label = AntdUI.Label;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>备战席的独立入口。只负责展示和拖动，交换前仍由选人伴随窗复核本局快照。</summary>
internal sealed class BenchQuickSwitchForm : BorderlessAntdWindow, IThemeAware
{
    private readonly Label _grip = new()
    {
        Name = "benchDockGrip", PrefixSvg = "HolderOutlined", Cursor = Cursors.SizeAll,
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, TextMultiLine = false
    };
    private readonly Label _empty = new() { TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true };
    private readonly Button _previous = new() { Ghost = true, IconSvg = "LeftOutlined" };
    private readonly Button _next = new() { Ghost = true, IconSvg = "RightOutlined" };
    private readonly UiToolTip _tips = new() { ShowAlways = true };
    private readonly Action<string, int> _save;
    private readonly System.Windows.Forms.Panel _items = new();
    private int _page;
    private string _message = "";
    private Rectangle _client;
    private string _edge = BenchDock.Top;
    private int _offset = BenchDock.Center;
    private Point? _pressed;
    private Point _grab;
    private string? _dragEdge;
    private int _dragOffset;
    private bool _horizontal;

    internal BenchQuickSwitchForm(Action<string, int> save)
    {
        _save = save;
        AntdWindowChrome.Configure(this, fitWorkingArea: false);
        EnableHitTest = false;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font(UiMetrics.FontFamily, 9);
        Controls.AddRange([_grip, _previous, _next, _items, _empty]);
        _previous.Click += (_, _) => { _page--; Arrange(); };
        _next.Click += (_, _) => { _page++; Arrange(); };
        _grip.MouseDown += BeginDrag;
        _grip.MouseMove += MoveDrag;
        _grip.MouseUp += EndDrag;
        _grip.MouseCaptureChanged += (_, _) => { if (!_grip.Capture) CancelDrag(); };
        ClientSizeChanged += (_, _) => Arrange();
        VisibleChanged += (_, _) => { if (!Visible) CancelDrag(); };
        Disposed += (_, _) => _tips.Dispose();
        UiTheme.Apply(this);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            return parameters;
        }
    }

    internal Control Choices => _items;

    internal Rectangle AvailableArea(Rectangle work)
    {
        int gap = LogicalToDeviceUnits(4);
        var area = (_dragEdge ?? _edge) switch
        {
            BenchDock.Left => Rectangle.FromLTRB(Right + gap, work.Top, work.Right, work.Bottom),
            BenchDock.Right => Rectangle.FromLTRB(work.Left, work.Top, Left - gap, work.Bottom),
            BenchDock.Top => Rectangle.FromLTRB(work.Left, Bottom + gap, work.Right, work.Bottom),
            _ => Rectangle.FromLTRB(work.Left, work.Top, work.Right, Top - gap)
        };
        return area.Width > 0 && area.Height > 0 ? area : work;
    }

    internal void UpdateChoices(string message)
    {
        _message = message;
        bool en = UiLanguage.IsEnglish;
        Text = en ? "Quick swap" : UiLanguage.T("快捷换人");
        _empty.Text = en ? "No champions available" : UiLanguage.T("暂无可交换英雄");
        _previous.AccessibleName = en ? "Previous page" : UiLanguage.T("上一页");
        _next.AccessibleName = en ? "Next page" : UiLanguage.T("下一页");
        _grip.AccessibleName = en ? "Drag to dock on a client edge" : UiLanguage.T("拖动标题栏，吸附到客户端四边");
        _tips.SetToolTip(_grip, string.IsNullOrEmpty(message) ? _grip.AccessibleName : $"{message}\n{_grip.AccessibleName}");
        foreach (Control button in _items.Controls) _tips.SetToolTip(button, button.Text);
        Arrange();
    }

    internal void Follow(Rectangle client, string edge, int offset)
    {
        if (_edge != edge || _offset != offset) CancelDrag();
        _client = client;
        _edge = edge;
        _offset = offset;
        PositionBar(_dragEdge ?? edge, _dragEdge == null ? offset : _dragOffset);
    }

    private Size BarSize(string edge)
    {
        // 上下排成一行，侧边排成一列。预留沿边移动的空间，英雄较多时就地翻页。
        int count = _items.Controls.Count;
        if (BenchDockLayout.IsHorizontal(edge))
            return new(Math.Min(_client.Width * 4 / 5, LogicalToDeviceUnits(12 + 84 * Math.Clamp(count, 3, 6))),
                LogicalToDeviceUnits(72));
        return new(LogicalToDeviceUnits(146),
            Math.Min(_client.Height * 4 / 5, LogicalToDeviceUnits(34 + 36 * Math.Clamp(count, 1, 8))));
    }

    private Rectangle DockBounds(string edge, int offset)
    {
        var size = BarSize(edge);
        var monitor = Screen.FromPoint(BenchDockLayout.Anchor(_client, size, edge, offset));
        return BenchDockLayout.Place(_client, monitor.WorkingArea, size, edge, offset, DeviceDpi);
    }

    private void PositionBar(string edge, int offset)
    {
        var target = DockBounds(edge, offset);
        if (target.IsEmpty) return;
        bool changed = _horizontal != BenchDockLayout.IsHorizontal(edge);
        _horizontal = BenchDockLayout.IsHorizontal(edge);
        if (Bounds != target) Bounds = target;
        if (changed) Arrange();
    }

    private void Arrange()
    {
        if (IsDisposed || Disposing) return;
        int gap = LogicalToDeviceUnits(5);
        int header = LogicalToDeviceUnits(28);
        int w = Math.Max(1, ClientSize.Width - 2 * gap);
        int h = Math.Max(1, ClientSize.Height - header - gap);
        int count = _items.Controls.Count;
        int capacity = _horizontal ? w / LogicalToDeviceUnits(80) : h / LogicalToDeviceUnits(35);
        int slots = Math.Max(1, Math.Min(count, capacity));
        int pages = Math.Max(1, (count + slots - 1) / slots);
        _page = Math.Clamp(_page, 0, pages - 1);
        _previous.Visible = _next.Visible = pages > 1;
        _previous.Enabled = _page > 0;
        _next.Enabled = _page + 1 < pages;
        _previous.SetBounds(ClientSize.Width - gap - header * 2, 0, header, header);
        _next.SetBounds(ClientSize.Width - gap - header, 0, header, header);
        _grip.SetBounds(gap, 0, Math.Max(1, w - (pages > 1 ? header * 2 : 0)), header);
        string hint = UiLanguage.IsEnglish ? "Drag to dock" : UiLanguage.T("拖动吸附");
        string caption = _horizontal ? $"{Text} · {count}    {hint}" : Text;
        _grip.Text = _dragEdge != null ? EdgeName(_dragEdge) : _message.Length > 0 ? _message : caption;
        _empty.Visible = count == 0;
        _items.Visible = count > 0;
        _empty.SetBounds(gap, header, w, h);
        _items.SetBounds(gap, header, w, h);
        for (int i = 0; i < count; i++)
        {
            Control button = _items.Controls[i];
            int index = i - _page * slots;
            button.Visible = index >= 0 && index < slots;
            if (index < 0 || index >= slots) continue;
            if (_horizontal) button.SetBounds(index * w / slots, 0, (index + 1) * w / slots - index * w / slots, h);
            else button.SetBounds(0, index * h / slots, w, (index + 1) * h / slots - index * h / slots);
        }
    }

    private static string EdgeName(string edge) => UiLanguage.IsEnglish ? edge : UiLanguage.T(edge switch
    {
        BenchDock.Left => "左侧", BenchDock.Right => "右侧", BenchDock.Top => "上方", _ => "下方"
    });

    private void BeginDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _client.IsEmpty) return;
        _pressed = _grip.PointToScreen(e.Location);
        _grab = PointToClient(_pressed.Value);
        _grip.Capture = true;
    }

    private void MoveDrag(object? sender, MouseEventArgs e)
    {
        if (!_pressed.HasValue || !_grip.Capture || e.Button != MouseButtons.Left) return;
        UpdateDrag(_grip.PointToScreen(e.Location));
    }

    private void UpdateDrag(Point pointer)
    {
        if (_pressed is not Point start) return;
        int threshold = LogicalToDeviceUnits(4);
        if (_dragEdge == null && Math.Abs(pointer.X - start.X) < threshold &&
            Math.Abs(pointer.Y - start.Y) < threshold) return;
        string edge = BenchDockLayout.NearestEdge(_client, pointer, _dragEdge ?? _edge, DeviceDpi, Bounds);
        var origin = new Point(pointer.X - _grab.X, pointer.Y - _grab.Y);
        // 原位置可能已被屏幕边界裁剪，垂直于停靠边的移动不能倒推出新的沿边偏移。
        bool sameAlong = BenchDockLayout.IsHorizontal(edge) ? pointer.X == start.X : pointer.Y == start.Y;
        _dragOffset = edge == _edge && sameAlong ? _offset : BenchDockLayout.Offset(_client, BarSize(edge), edge, origin);
        bool changed = _dragEdge != edge;
        _dragEdge = edge;
        PositionBar(edge, _dragOffset);
        if (changed) Arrange();
    }

    private void EndDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !_pressed.HasValue) return;
        // Windows 可能合并移动消息。以松手点完成最后一次吸附，不依赖上一次预览。
        UpdateDrag(_grip.PointToScreen(e.Location));
        string? edge = _dragEdge;
        int offset = _dragOffset;
        if (edge != null)
        {
            // 缩放、裁剪和像素舍入后位置未变时保留原设置，否则以实际显示的位置为准。
            offset = edge == _edge && Bounds == DockBounds(edge, _offset)
                ? _offset : BenchDockLayout.Offset(_client, Size, edge, Location);
        }
        _pressed = null;
        _dragEdge = null;
        _grip.Capture = false;
        Arrange();
        if (edge != null && (edge != _edge || offset != _offset)) _save(edge, offset);
    }

    private void CancelDrag()
    {
        if (!_pressed.HasValue) return;
        _pressed = null;
        _dragEdge = null;
        _grip.Capture = false;
        if (IsDisposed || Disposing) return;
        PositionBar(_edge, _offset);
        Arrange();
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = _items.BackColor = _empty.BackColor = _grip.BackColor = palette.Surface;
        _grip.PrefixColor = palette.Accent;
        _grip.ForeColor = palette.TextPrimary;
        _empty.ForeColor = palette.TextSecondary;
        foreach (var button in _items.Controls.OfType<Button>())
        {
            button.DefaultBack = button.BackColor = palette.SurfaceMuted;
            button.DefaultBorderColor = palette.Border;
            button.ForeColor = palette.TextPrimary;
        }
    }
}
