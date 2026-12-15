using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Infrastructure.Settings;

namespace LOL_GameAssistant.Helper;

/// <summary>Draws the same window-relative crop through the layout containers behind each page.</summary>
internal sealed class WallpaperPainter(WallpaperFiles files) : IDisposable
{
    private sealed record Frame(Bitmap Image, Color Surface);

    private readonly HashSet<Form> _windows = [];
    private readonly HashSet<Form> _resizing = [];
    private readonly Dictionary<Form, Frame> _frames = [];
    private readonly HashSet<Control> _surfaces = [];
    private static readonly ConditionalWeakTable<Control, WallpaperPainter> Owners = new();
    private readonly Dictionary<Control, Action> _restoreStyles = [];
    private int _themeDepth;
    private Bitmap? _image;
    private string? _imageId;
    private int _strength = 30;
    private bool _disposed;

    internal void Attach(Form window)
    {
        if (_disposed || !_windows.Add(window)) return;
        if (_image != null) AttachSurface(window);
        window.SizeChanged += SurfaceMoved;
        window.ResizeBegin += BeginInteractiveResize;
        window.ResizeEnd += EndInteractiveResize;
        window.Disposed += WindowDisposed;
    }

    private void BeginInteractiveResize(object? sender, EventArgs e)
    { if (sender is Form window) _resizing.Add(window); }

    private void EndInteractiveResize(object? sender, EventArgs e)
    {
        if (sender is Form window && _resizing.Remove(window) && _image != null)
            window.Invalidate(invalidateChildren: true);
    }

    internal void Apply(AssistantSettings settings, bool reloadImage = false)
    {
        string id = settings.WallpaperEnabled ? settings.WallpaperId : "";
        bool changed = reloadImage || !string.Equals(_imageId, id, StringComparison.Ordinal);
        if (changed)
        {
            var image = files.Load(id);
            bool wasVisible = _image != null;
            _image?.Dispose();
            _image = image;
            _imageId = id;
            if (wasVisible != (_image != null))
                foreach (var window in _windows)
                {
                    if (_image != null) AttachSurface(window);
                    else DetachSurface(window);
                }
        }

        if (changed || _strength != settings.WallpaperStrength)
            PreviewStrength(settings.WallpaperStrength);
    }

    internal void PreviewStrength(int strength)
    {
        _strength = strength;
        foreach (var frame in _frames.Values) frame.Image.Dispose();
        _frames.Clear();
        foreach (var window in _windows)
            window.Invalidate(invalidateChildren: true);
    }

    internal static WallpaperPainter? For(Control control) => Owners.TryGetValue(control, out var owner) ? owner : null;

    internal static void RefreshTheme<T>(T root) where T : Control, IThemeAware
    {
        var wallpaper = For(root);
        wallpaper?.BeginThemeUpdate(root);
        try { root.ApplyTheme(UiTheme.Palette); }
        finally { wallpaper?.EndThemeUpdate(root); }
    }

    internal void BeginThemeUpdate(Control root)
    {
        if (_themeDepth++ != 0) return;
        VisitSurfaces(root, RestoreStyle);
    }

    internal void EndThemeUpdate(Control root)
    {
        if (--_themeDepth != 0) return;
        VisitSurfaces(root, ApplyStyle);
    }

    private void VisitSurfaces(Control root, Action<Control> visit)
    {
        if (!_surfaces.Contains(root)) return;
        visit(root);
        foreach (Control child in root.Controls.Cast<Control>().ToArray()) VisitSurfaces(child, visit);
    }

    private void ApplyStyle(Control control)
    {
        if (_image != null && _themeDepth == 0 && !control.IsDisposed && WallpaperControlStyle.Apply(control) is { } restore)
            _restoreStyles[control] = restore;
    }

    private void RestoreStyle(Control control)
    {
        if (_restoreStyles.Remove(control, out var restore) && !control.IsDisposed) restore();
    }

    private void AttachSurface(Control surface)
    {
        if (!_surfaces.Add(surface)) return;
        Owners.Add(surface, this);
        if (surface is AntdUI.IControl or ScrollableControl) surface.Paint += Paint;
        ApplyStyle(surface);
        surface.LocationChanged += SurfaceMoved;
        surface.Disposed += SurfaceDisposed;
        surface.ControlAdded += SurfaceAdded;
        surface.ControlRemoved += SurfaceRemoved;
        foreach (Control child in surface.Controls.Cast<Control>().ToArray()) AttachSurface(child);
    }

    private void DetachSurface(Control surface)
    {
        if (!_surfaces.Remove(surface)) return;
        surface.Paint -= Paint;
        RestoreStyle(surface);
        Owners.Remove(surface);
        surface.LocationChanged -= SurfaceMoved;
        surface.Disposed -= SurfaceDisposed;
        surface.ControlAdded -= SurfaceAdded;
        surface.ControlRemoved -= SurfaceRemoved;
        foreach (Control child in surface.Controls.Cast<Control>().ToArray()) DetachSurface(child);
    }

    private void SurfaceAdded(object? sender, ControlEventArgs e)
    {
        if (e.Control is { } child) AttachSurface(child);
    }

    private void SurfaceRemoved(object? sender, ControlEventArgs e)
    {
        if (e.Control is { } child) DetachSurface(child);
    }

    private void SurfaceDisposed(object? sender, EventArgs e)
    {
        if (sender is Control surface) DetachSurface(surface);
    }

    private void SurfaceMoved(object? sender, EventArgs e)
    {
        if (_image != null && sender is Control { IsHandleCreated: true } surface)
            surface.Invalidate(invalidateChildren: true);
    }

    private void Paint(object? sender, PaintEventArgs e)
    {
        if (sender is Control surface) DrawSurface(surface, e.Graphics, e.ClipRectangle);
    }

    internal static bool DrawBackdrop(Control control, PaintEventArgs e) =>
        For(control)?.DrawSurface(control, e.Graphics, e.ClipRectangle) == true;

    internal static bool DrawNonClientBackdrop(Control control, Graphics graphics, Rectangle bounds, Point screenOrigin) =>
        control.FindForm() is { } window &&
        For(control)?.DrawWindowRegion(window, graphics, bounds, window.PointToClient(screenOrigin)) == true;

    private bool DrawSurface(Control surface, Graphics graphics, Rectangle clipRectangle)
    {
        if (_image == null || !surface.IsHandleCreated || surface.FindForm() is not { } window
            || surface.BackgroundImage != null) return false;
        Point offset = ReferenceEquals(window, surface) ? Point.Empty : window.PointToClient(surface.PointToScreen(Point.Empty));
        return DrawWindowRegion(window, graphics, Rectangle.Intersect(surface.ClientRectangle, clipRectangle), offset);
    }

    private bool DrawWindowRegion(Form window, Graphics graphics, Rectangle clip, Point offset)
    {
        if (_image is not { } image) return false;
        Size size = window.ClientSize;
        if (size.Width <= 0 || size.Height <= 0) return false;

        clip.Intersect(new Rectangle(-offset.X, -offset.Y, size.Width, size.Height));
        if (clip.Width <= 0 || clip.Height <= 0) return false;
        Color background = UiTheme.Palette.Surface;
        if (!_frames.TryGetValue(window, out var frame) || frame.Surface != background ||
            frame.Image.Size != size && !_resizing.Contains(window))
        {
            var next = new Frame(RenderFrame(image, size, background), background);
            frame?.Image.Dispose();
            _frames[window] = frame = next;
        }
        float scaleX = frame.Image.Width / (float)size.Width;
        float scaleY = frame.Image.Height / (float)size.Height;
        graphics.DrawImage(frame.Image, clip, (offset.X + clip.X) * scaleX, (offset.Y + clip.Y) * scaleY,
            clip.Width * scaleX, clip.Height * scaleY, GraphicsUnit.Pixel);
        return true;
    }

    private Bitmap RenderFrame(Image image, Size size, Color background)
    {
        var frame = new Bitmap(size.Width, size.Height);
        try
        {
            using var graphics = Graphics.FromImage(frame);
            graphics.Clear(background);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            float scale = Math.Max((float)size.Width / image.Width, (float)size.Height / image.Height);
            float width = image.Width * scale;
            float height = image.Height * scale;
            using var attributes = new System.Drawing.Imaging.ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            PointF topLeft = new((size.Width - width) / 2, (size.Height - height) / 2);
            graphics.DrawImage(image, [topLeft, new(topLeft.X + width, topLeft.Y), new(topLeft.X, topLeft.Y + height)],
                new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
            using var shade = new SolidBrush(Color.FromArgb(255 * (100 - _strength) / 100, background));
            graphics.FillRectangle(shade, new Rectangle(Point.Empty, size));
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    private void WindowDisposed(object? sender, EventArgs e)
    {
        if (sender is Form window) Detach(window);
    }

    private void Detach(Form window)
    {
        _windows.Remove(window);
        if (_frames.Remove(window, out var frame)) frame.Image.Dispose();
        window.SizeChanged -= SurfaceMoved;
        window.ResizeBegin -= BeginInteractiveResize;
        window.ResizeEnd -= EndInteractiveResize;
        _resizing.Remove(window);
        window.Disposed -= WindowDisposed;
        DetachSurface(window);
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var window in _windows.ToArray()) Detach(window);
        _image?.Dispose();
        _image = null;
    }
}
