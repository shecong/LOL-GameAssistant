namespace LOL_GameAssistant.Helper;

/// <summary>战绩列表使用固定虚拟坐标，重排时保留正在阅读的记录。</summary>
internal static class MatchListScrolling
{
    /// <summary>按容器宽度排列战绩行并维护滚动区域。</summary>
    public static void LayoutRows(Panel panel, IReadOnlyList<Control> rows, int inset, int gap)
    {
        if (panel.IsDisposed || panel.ClientSize.Width <= 0) return;
        int previousOffset = -panel.AutoScrollPosition.Y;
        Control? anchor = rows.FirstOrDefault(row => row.Top <= 0 && row.Bottom > 0)
            ?? rows.FirstOrDefault(row => row.Top >= 0);
        int anchorTop = anchor?.Top ?? 0;
        panel.SuspendLayout();
        try
        {
            // ClientSize 已扣除可见滚动条，不再重复减去滚动条宽度。
            int width = Math.Max(1, LayoutWidth(panel) - inset * 2);
            foreach (Control row in rows) if (row.Width != width) row.Width = width;
            int contentHeight = inset + rows.Sum(row => row.Height + gap);
            var extent = new Size(0, contentHeight);
            if (panel.AutoScrollMinSize != extent) panel.AutoScrollMinSize = extent;
            int settledWidth = Math.Max(1, LayoutWidth(panel) - inset * 2);
            if (width != settledWidth)
            {
                foreach (Control row in rows) if (row.Width != settledWidth) row.Width = settledWidth;
                contentHeight = inset + rows.Sum(row => row.Height + gap);
                extent = new Size(0, contentHeight);
                if (panel.AutoScrollMinSize != extent) panel.AutoScrollMinSize = extent;
            }

            int anchorY = inset;
            foreach (Control row in rows)
            {
                if (row == anchor) break;
                anchorY += row.Height + gap;
            }
            int targetOffset = previousOffset == 0 || anchor == null ? previousOffset : anchorY - anchorTop;
            targetOffset = Math.Clamp(targetOffset, 0, Math.Max(0, contentHeight - panel.ClientSize.Height));
            if (panel.AutoScrollPosition.Y != -targetOffset)
                panel.AutoScrollPosition = new Point(0, targetOffset);
            int y = inset + panel.AutoScrollPosition.Y;
            foreach (Control row in rows)
            {
                var location = new Point(inset, y);
                if (row.Location != location) row.Location = location;
                y += row.Height + gap;
            }
        }
        finally { panel.ResumeLayout(true); }
    }

    private static int LayoutWidth(Panel panel) => panel is MatchScrollPanel list
        ? list.ViewportWidth : panel.ClientSize.Width;

    /// <summary>处理鼠标滚轮并在适用时向外层滚动区域传递剩余滚动。</summary>
    public static void ScrollWheel(ScrollableControl panel, MouseEventArgs e, ref int remainder)
    {
        if (e is HandledMouseEventArgs { Handled: true }) return;
        int maximum = panel.VerticalScroll.Visible
            ? Math.Max(0, panel.VerticalScroll.Maximum - panel.VerticalScroll.LargeChange + 1) : 0;
        if (maximum == 0)
        {
            // 卡片内记录已全部显示时，让队伍列表接收滚轮。
            for (Control? parent = panel.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is ScrollableControl { AutoScroll: true, VerticalScroll.Visible: true } outer)
                {
                    ScrollWheel(outer, e, ref remainder);
                    return;
                }
            }
        }
        // 在列表边界消费滚轮，避免继续滚动外层队伍面板。
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        int lines = SystemInformation.MouseWheelScrollLines;
        if (lines == 0) return;
        int step = lines < 0 ? panel.ClientSize.Height : Math.Min(lines * 24, panel.ClientSize.Height);
        remainder += e.Delta * step;
        int pixels = remainder / SystemInformation.MouseWheelScrollDelta;
        if (pixels == 0) return;
        remainder %= SystemInformation.MouseWheelScrollDelta;
        int offset = -panel.AutoScrollPosition.Y;
        int next = Math.Clamp(offset - pixels, 0, maximum);
        if (next == offset) return;
        panel.AutoScrollPosition = new Point(0, next);
        if (panel is MatchFlowPanel team) team.RevealScrollBar();
    }
}

/// <summary>支持嵌套滚轮传递的战绩滚动容器。</summary>
internal class MatchScrollPanel : Panel
{
    private int _wheelRemainder;

    /// <summary>初始化 MatchScrollPanel 的实例状态。</summary>
    public MatchScrollPanel() => DoubleBuffered = true;

    internal Func<int>? ClippedLayoutWidth;
    internal int ViewportWidth => ClippedLayoutWidth?.Invoke() ?? ClientSize.Width;
    internal void ScrollFromViewport(MouseEventArgs e) => OnMouseWheel(e);

    internal void SetViewportOffset(int value)
    {
        int previous = -AutoScrollPosition.Y;
        AutoScrollPosition = new Point(0, value);
        int current = -AutoScrollPosition.Y;
        if (current != previous)
            OnScroll(new ScrollEventArgs(ScrollEventType.ThumbPosition, previous, current, ScrollOrientation.VerticalScroll));
    }

    /// <summary>将滚轮输入交给战绩区域的滚动规则处理。</summary>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int previous = -AutoScrollPosition.Y;
        MatchListScrolling.ScrollWheel(this, e, ref _wheelRemainder);
        int current = -AutoScrollPosition.Y;
        if (current != previous)
            OnScroll(new ScrollEventArgs(ScrollEventType.ThumbPosition, previous, current, ScrollOrientation.VerticalScroll));
    }
}

/// <summary>支持嵌套滚轮传递的战绩流式布局容器。</summary>
internal class MatchFlowPanel : FlowLayoutPanel
{
    private int _wheelRemainder;

    private readonly System.Windows.Forms.Timer _idle = new() { Interval = 700 };
    internal bool ScrollIndicatorVisible => _idle.Enabled && VerticalScroll.Visible;

    public MatchFlowPanel()
    {
        DoubleBuffered = true;
        _idle.Tick += (_, _) => { _idle.Stop(); InvalidateIndicator(); };
        Scroll += (_, e) =>
        {
            if (e.Type != ScrollEventType.EndScroll) RevealScrollBar();
        };
    }

    // Keep the OS scrollbar outside the viewport. The overlay never changes the
    // available width, so showing it cannot rewrap cards or reset the scroll offset.
    internal void InstallViewport()
    {
        var column = Parent!;
        int index = column.Controls.GetChildIndex(this);
        var viewport = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        column.SuspendLayout();
        try
        {
            Dock = DockStyle.None;
            viewport.Controls.Add(this);
            viewport.SizeChanged += (_, _) =>
            {
                int bar = SystemInformation.GetVerticalScrollBarWidthForDpi(viewport.DeviceDpi);
                SetBounds(0, 0, viewport.ClientSize.Width + bar, viewport.ClientSize.Height);
                _idle.Stop();
            };
            column.Controls.Add(viewport);
            column.Controls.SetChildIndex(viewport, index);
        }
        finally { column.ResumeLayout(true); }
    }

    internal void RevealScrollBar()
    {
        if (IsDisposed || !VerticalScroll.Visible || UiDesignMode.IsActive(this)) return;
        _idle.Stop();
        _idle.Start();
        InvalidateIndicator();
    }

    private void InvalidateIndicator() =>
        Invalidate(new Rectangle(Math.Max(0, ClientSize.Width - 4), 0, 4, ClientSize.Height));

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!ScrollIndicatorVisible) return;
        int track = ClientSize.Height;
        int range = VerticalScroll.Maximum - VerticalScroll.LargeChange + 1;
        if (range <= 0 || track < 24) return;
        int height = Math.Max(20, (int)((long)track * track / (range + track)));
        int top = (int)((long)(track - height) * -AutoScrollPosition.Y / range);
        using var brush = new SolidBrush(UiTheme.Palette.TextSecondary);
        e.Graphics.FillRectangle(brush, ClientSize.Width - 4, top, 3, height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _idle.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>将滚轮输入交给战绩区域的滚动规则处理。</summary>
    protected override void OnMouseWheel(MouseEventArgs e) =>
        MatchListScrolling.ScrollWheel(this, e, ref _wheelRemainder);
}
