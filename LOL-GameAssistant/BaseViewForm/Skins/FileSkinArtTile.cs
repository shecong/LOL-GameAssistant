using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>A bounded, keyboard-accessible tile; each tile owns only its displayed bitmap.</summary>
internal sealed class FileSkinArtTile : Control, IThemeAware
{
    private Image? _image;
    private Action? _requestArtwork;
    private ThemePalette _palette = UiTheme.Palette;
    [System.ComponentModel.DefaultValue("")] public string Caption { get; set; } = "";
    [System.ComponentModel.DefaultValue("")] public string Badge { get; set; } = "";
    [System.ComponentModel.DefaultValue(SkinQuality.Unknown)] public SkinQuality Quality { get; init; }
    [System.ComponentModel.DefaultValue(false)] public bool Selected { get; set; }
    [System.ComponentModel.DefaultValue(false)] public bool Favorite { get; set; }
    [System.ComponentModel.DefaultValue(false)] public bool Compact { get; init; }
    internal bool HasArtwork => _image != null;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Owned { get; set; }

    public event Action? SelectedByUser;

    public event Action? FavoriteByUser;

    public FileSkinArtTile()
    {
        DoubleBuffered = true; TabStop = true; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        AccessibleRole = AccessibleRole.CheckButton;
    }

    public void SetArtwork(Image image)
    {
        if (IsDisposed) { image.Dispose(); return; }
        _image?.Dispose(); _image = image; Invalidate();
    }

    internal void DeferArtwork(Action read)
    {
        _requestArtwork = read;
        Invalidate();
    }

    internal void RequestArtwork()
    {
        var read = _requestArtwork;
        _requestArtwork = null;
        if (!IsDisposed && !HasArtwork) read?.Invoke();
    }

    public void ApplyTheme(ThemePalette palette)
    { _palette = palette; BackColor = palette.Surface; Invalidate(); }

    private int Scale(int size) => size * DeviceDpi / 96;
    internal Rectangle ArtworkBounds => new(4, 4, Width - 8, Height - Scale(47));
    private Rectangle FavoriteBounds => new(Width - Scale(64), Height - Scale(35), Scale(27), Scale(27));
    private Rectangle SelectionBounds => new(Width - Scale(33), Height - Scale(35), Scale(27), Scale(27));

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e); Focus();
        if (!Compact && FavoriteBounds.Contains(e.Location)) FavoriteByUser?.Invoke(); else SelectedByUser?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter) { e.Handled = true; SelectedByUser?.Invoke(); }
        if (!Compact && e.KeyCode == Keys.F) { e.Handled = true; FavoriteByUser?.Invoke(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        bool hasWallpaper = WallpaperPainter.DrawBackdrop(this, e);
        if (Width < 20 || Height <= (Compact ? 24 : Scale(55))) return;
        if (_requestArtwork != null && Visible && e.ClipRectangle.IntersectsWith(ClientRectangle))
            RequestArtwork();
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(2, 2, Width - 5, Height - 5);
        using var background = new SolidBrush(Selected ? Color.FromArgb(25, _palette.Accent)
            : hasWallpaper ? Color.Transparent : _palette.SurfaceRaised);
        using var border = new Pen(Selected ? _palette.Accent : _palette.Border, Selected ? 2 : 1);
        using var shape = Rounded(bounds, Compact ? 10 : 15);
        g.FillPath(background, shape);
        if (Compact)
        {
            int size = Math.Min(44, Width - 16); var image = new Rectangle((Width - size) / 2, 9, size, size);
            using var circle = new GraphicsPath(); circle.AddEllipse(image);
            var clip = g.Save(); g.SetClip(circle);
            DrawArt(g, image, hasWallpaper); g.Restore(clip);
            TextRenderer.DrawText(g, Caption, Font, new Rectangle(2, size + 15, Width - 4, 24), Selected ? _palette.Accent : _palette.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        else
        {
            var art = ArtworkBounds;
            var clip = g.Save(); g.SetClip(shape); g.SetClip(art, CombineMode.Intersect); DrawArt(g, art, hasWallpaper); g.Restore(clip);
            if (Owned) DrawOwnedBadge(g, art);
            using var heartFont = new Font("Segoe UI Symbol", 13);
            var actionFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
            g.DrawEllipse(border, FavoriteBounds);
            g.DrawEllipse(border, SelectionBounds);
            TextRenderer.DrawText(g, Favorite ? "♥" : "♡", heartFont, FavoriteBounds,
                Favorite ? Color.Coral : _palette.TextPrimary, actionFlags);
            TextRenderer.DrawText(g, Selected ? "✓" : "+", Font, SelectionBounds,
                Selected ? _palette.Accent : _palette.TextPrimary, actionFlags);
            DrawCaption(g, art.Bottom);
        }
        if (hasWallpaper || Selected || Focused) g.DrawPath(border, shape);
    }

    private void DrawOwnedBadge(Graphics graphics, Rectangle art)
    {
        string label = UiLanguage.T("已拥有");
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var size = TextRenderer.MeasureText(graphics, label, Font, Size.Empty, flags);
        var badge = new Rectangle(art.Left + Scale(8), art.Top + Scale(8), size.Width + Scale(14), size.Height + Scale(6));
        if (!art.Contains(badge)) return;
        using var shape = Rounded(badge, Scale(6));
        using var background = new SolidBrush(Color.FromArgb(225, 15, 89, 68));
        graphics.FillPath(background, shape);
        TextRenderer.DrawText(graphics, label, Font, badge, Color.White,
            flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawCaption(Graphics graphics, int top)
    {
        const TextFormatFlags textFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int left = Scale(10);
        int width = FavoriteBounds.Left - Scale(4) - left;
        if (width <= 0) return;

        var quality = SkinQualityStyle.Label(Quality);
        int gap = Scale(6);
        var unconstrained = new Size(int.MaxValue, int.MaxValue);
        int qualityWidth = Math.Min(TextRenderer.MeasureText(graphics, quality, Font, unconstrained, textFlags).Width, width);
        int nameWidth = Math.Min(TextRenderer.MeasureText(graphics, Caption, Font, unconstrained, textFlags).Width,
            Math.Max(0, width - gap - qualityWidth));
        var drawFlags = textFlags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        int height = Scale(38);
        if (nameWidth > 0)
            TextRenderer.DrawText(graphics, Caption, Font, new Rectangle(left, top, nameWidth, height), _palette.TextPrimary, drawFlags);
        int qualityLeft = left + (nameWidth > 0 ? nameWidth + gap : 0);
        TextRenderer.DrawText(graphics, quality, Font, new Rectangle(qualityLeft, top, qualityWidth, height),
            SkinQualityStyle.Foreground(Quality, _palette), drawFlags);
    }

    private void DrawArt(Graphics g, Rectangle bounds, bool hasWallpaper)
    {
        if (!hasWallpaper)
        {
            using var gradient = new LinearGradientBrush(bounds, _palette.SurfaceMuted, Color.FromArgb(65, 77, 104), 70);
            g.FillRectangle(gradient, bounds);
        }
        if (_image is null)
        {
            using var font = new Font(UiMetrics.FontFamily, Compact ? 14 : 26, FontStyle.Bold);
            TextRenderer.DrawText(g, (Badge.Length == 0 ? Caption : Badge)[..Math.Min(2, (Badge.Length == 0 ? Caption : Badge).Length)], font, bounds,
                _palette.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        float scale = Compact
            ? Math.Max((float)bounds.Width / _image.Width, (float)bounds.Height / _image.Height)
            : Math.Min((float)bounds.Width / _image.Width, (float)bounds.Height / _image.Height);
        int width = (int)(_image.Width * scale), height = (int)(_image.Height * scale);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(_image, new Rectangle(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height));
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath(); int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90); path.CloseFigure(); return path;
    }

    protected override void Dispose(bool disposing)
    { if (disposing) _image?.Dispose(); base.Dispose(disposing); }
}
