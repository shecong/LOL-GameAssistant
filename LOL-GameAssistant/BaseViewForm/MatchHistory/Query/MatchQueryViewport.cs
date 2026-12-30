using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Keeps the native scrollbar outside the clipped list; the theme-aware
/// thumb occupies a fixed gutter and cannot resize match rows when it appears.</summary>
internal sealed class MatchQueryViewport : Panel, IThemeAware
{
    private readonly MatchScrollPanel _list;
    private readonly Panel _clip = new() { Dock = DockStyle.Fill };
    private readonly Thumb _thumb;
    private readonly bool _compact;

    internal MatchQueryViewport(MatchScrollPanel list, bool compact = false)
    {
        _compact = compact;
        _list = list;
        _thumb = new Thumb(list) { Dock = DockStyle.Right };
        Controls.Add(_clip);
        Controls.Add(_thumb);
        _list.Dock = DockStyle.None;
        _list.ClippedLayoutWidth = () => _clip.ClientSize.Width;
        _clip.Controls.Add(_list);
        _clip.ClientSizeChanged += (_, _) => ResizeList();
        _list.Scroll += (_, _) => RefreshThumb();
        DpiChangedAfterParent += (_, _) => ResizeList();
        ResizeList();
    }

    private void ResizeList()
    {
        _thumb.Width = Math.Max(8, (_compact ? 8 : 12) * DeviceDpi / 96);
        int nativeWidth = SystemInformation.GetVerticalScrollBarWidthForDpi(_clip.DeviceDpi);
        _list.SetBounds(0, 0, _clip.ClientSize.Width + nativeWidth, _clip.ClientSize.Height);
        RefreshThumb();
    }

    internal void RefreshThumb() => _thumb.Invalidate();

    public void ApplyTheme(ThemePalette palette)
    {
        _thumb.BackColor = palette.Surface;
        RefreshThumb();
    }

    private sealed class Thumb(MatchScrollPanel list) : Panel
    {
        private int _dragOffset;
        private bool _dragging;
        private int Range => list.VerticalScroll.Visible
            ? Math.Max(0, list.VerticalScroll.Maximum - list.VerticalScroll.LargeChange + 1) : 0;

        private Rectangle ThumbBounds
        {
            get
            {
                int h = ClientSize.Height, range = Range;
                if (range == 0 || h < 2) return Rectangle.Empty;
                int size = Math.Min(h, Math.Max(20 * DeviceDpi / 96, (int)((long)h * h / (range + (long)h))));
                int y = (int)((long)(h - size) * Math.Clamp(-list.AutoScrollPosition.Y, 0, range) / range);
                return new Rectangle(2, y, Math.Max(1, Width - 4), size);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var rect = ThumbBounds;
            if (rect.IsEmpty) return;
            var palette = UiTheme.Palette;
            using var brush = new SolidBrush(Color.FromArgb(145, palette.TextSecondary));
            e.Graphics.FillRectangle(brush, rect);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var rect = ThumbBounds;
            if (e.Button != MouseButtons.Left || rect.IsEmpty) return;
            _dragOffset = rect.Contains(e.Location) ? e.Y - rect.Top : rect.Height / 2;
            _dragging = true;
            Capture = true;
            MoveThumb(e.Y);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) MoveThumb(e.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) _dragging = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e) => list.ScrollFromViewport(e);

        private void MoveThumb(int y)
        {
            int travel = ClientSize.Height - ThumbBounds.Height;
            if (travel <= 0) return;
            list.SetViewportOffset((int)((long)Math.Clamp(y - _dragOffset, 0, travel) * Range / travel));
        }
    }
}
