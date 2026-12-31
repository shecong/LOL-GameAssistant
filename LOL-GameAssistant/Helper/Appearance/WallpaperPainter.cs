using System.Drawing.Drawing2D;
using System.Drawing.Imaging.Effects;
using System.Runtime.CompilerServices;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Infrastructure.Settings;

namespace LOL_GameAssistant.Helper;

/// <summary>Draws the same window-relative crop through the layout containers behind each page.</summary>
internal sealed class WallpaperPainter(WallpaperFiles files, bool useGlass = false) : IDisposable
{
    // 清晰底图用于卡片间隙，缩小后的磨砂纹理只绘入面板轮廓。强度滑块只调整蒙层。
    private sealed record Frame(Bitmap Image, TextureBrush? Frost, Size ClientSize, int Dpi, Color Surface) : IDisposable
    {
        internal static Size Reduced(Size size) => new((size.Width + 3) / 4, (size.Height + 3) / 4);

        public void Dispose()
        {
            Frost?.Dispose();
            Image.Dispose();
        }
    }

    private readonly HashSet<Form> _windows = [];
    private readonly HashSet<Form> _glassWindows = [];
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

    internal void Attach(Form window, bool glass = true)
    {
        if (_disposed || !_windows.Add(window)) return;
        if (glass && useGlass) _glassWindows.Add(window);
        SyncBackdrop(window);
        window.SizeChanged += SurfaceMoved;
        window.ResizeBegin += BeginInteractiveResize;
        window.ResizeEnd += EndInteractiveResize;
        window.Disposed += WindowDisposed;
    }

    // 主窗与普通弹窗共享壁纸，但可按窗口分别选择材质。切换后由 UiTheme.Apply 重设控件样式。
    internal void SetGlass(Form window, bool enabled)
    {
        if (!_windows.Contains(window)) return;
        bool changed = enabled && useGlass ? _glassWindows.Add(window) : _glassWindows.Remove(window);
        if (!changed) return;
        if (_frames.Remove(window, out var frame)) frame.Dispose();
        SyncBackdrop(window);
    }

    private void SyncBackdrop(Form window)
    {
        if (_image != null || _glassWindows.Contains(window)) AttachSurface(window);
        else DetachSurface(window);
    }

    internal static bool UsesGlass(Control control) =>
        For(control) is { } painter && control.FindForm() is { } window && painter._glassWindows.Contains(window);

    private void BeginInteractiveResize(object? sender, EventArgs e)
    { if (sender is Form window) _resizing.Add(window); }

    private void EndInteractiveResize(object? sender, EventArgs e)
    {
        if (sender is Form window && _resizing.Remove(window) && _surfaces.Contains(window))
            window.Invalidate(invalidateChildren: true);
    }

    internal void Apply(AssistantSettings settings, bool reloadImage = false)
    {
        string id = settings.WallpaperEnabled ? settings.WallpaperId : "";
        bool changed = reloadImage || !string.Equals(_imageId, id, StringComparison.Ordinal);
        if (changed)
        {
            var image = files.Load(id);
            _image?.Dispose();
            _image = image;
            _imageId = id;
            foreach (var frame in _frames.Values) frame.Dispose();
            _frames.Clear();
            foreach (var window in _windows) SyncBackdrop(window);
        }

        if (changed || _strength != settings.WallpaperStrength)
            PreviewStrength(settings.WallpaperStrength);
    }

    internal void PreviewStrength(int strength)
    {
        _strength = Math.Clamp(strength, 0, 100);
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
        if (_themeDepth == 0 && !control.IsDisposed && WallpaperControlStyle.Apply(control, UsesGlass(control)) is { } restore)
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
        if (sender is Control { IsHandleCreated: true } surface && _surfaces.Contains(surface))
            surface.Invalidate(invalidateChildren: true);
    }

    private void Paint(object? sender, PaintEventArgs e)
    {
        if (sender is not Control surface) return;
        // 纯色状态条、分隔线等小控件本身就是内容，不能用背景图覆盖。
        if (surface.GetType() == typeof(Panel) && !surface.HasChildren && surface.BackColor.A != 0 && UsesGlass(surface)) return;
        DrawSurface(surface, e.Graphics, e.ClipRectangle);
    }

    internal static bool DrawBackdrop(Control control, PaintEventArgs e) =>
        For(control)?.DrawSurface(control, e.Graphics, e.ClipRectangle) == true;

    internal static bool DrawNonClientBackdrop(Control control, Graphics graphics, Rectangle bounds, Point screenOrigin) =>
        control.FindForm() is { } window &&
        For(control)?.DrawWindowRegion(window, graphics, bounds, window.PointToClient(screenOrigin)) == true;

    private bool DrawSurface(Control surface, Graphics graphics, Rectangle clipRectangle)
    {
        if (!surface.IsHandleCreated || surface.FindForm() is not { } window
            || surface.BackgroundImage != null) return false;
        Point offset = ReferenceEquals(window, surface) ? Point.Empty : window.PointToClient(surface.PointToScreen(Point.Empty));
        return DrawWindowRegion(window, graphics, Rectangle.Intersect(surface.ClientRectangle, clipRectangle), offset, surface);
    }

    private bool DrawWindowRegion(Form window, Graphics graphics, Rectangle clip, Point offset, Control? surface = null)
    {
        bool glass = _glassWindows.Contains(window);
        if (!glass && _image == null) return false;
        Size size = window.ClientSize;
        if (size.Width <= 0 || size.Height <= 0) return false;

        clip.Intersect(new Rectangle(-offset.X, -offset.Y, size.Width, size.Height));
        if (clip.Width <= 0 || clip.Height <= 0) return false;
        var palette = UiTheme.Palette;
        if (!_frames.TryGetValue(window, out var frame) || frame.Surface != palette.Surface ||
            frame.Dpi != window.DeviceDpi || frame.ClientSize != size && !_resizing.Contains(window))
        {
            var next = RenderFrame(size, window.DeviceDpi, palette, glass);
            frame?.Dispose();
            _frames[window] = frame = next;
        }
        float scaleX = frame.Image.Width / (float)size.Width;
        float scaleY = frame.Image.Height / (float)size.Height;
        graphics.DrawImage(frame.Image, clip, (offset.X + clip.X) * scaleX, (offset.Y + clip.Y) * scaleY,
            clip.Width * scaleX, clip.Height * scaleY, GraphicsUnit.Pixel);
        using var shade = _image == null ? null : new SolidBrush(Color.FromArgb(255 * (100 - _strength) / 100, palette.Surface));
        if (shade != null) graphics.FillRectangle(shade, clip);
        if (glass && surface != null)
        {
            if (frame.Frost is { } frost)
            {
                var reduced = Frame.Reduced(frame.ClientSize);
                frost.ResetTransform();
                frost.TranslateTransform(-offset.X, -offset.Y);
                frost.ScaleTransform(size.Width / (float)reduced.Width, size.Height / (float)reduced.Height);
            }
            GlassStyle.Paint(surface, graphics, clip, palette, frame.Frost, shade);
        }
        return true;
    }

    private Frame RenderFrame(Size client, int dpi, ThemePalette palette, bool glass)
    {
        var size = _image == null ? Frame.Reduced(client) : client;
        var frame = new Bitmap(size.Width, size.Height);
        try
        {
            using (var graphics = Graphics.FromImage(frame))
            {
                if (_image is not { } image)
                {
                    GlassStyle.DrawBackground(graphics, size, palette);
                    return new Frame(frame, null, client, dpi, palette.Surface);
                }
                graphics.Clear(palette.Surface);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float scale = Math.Max((float)size.Width / image.Width, (float)size.Height / image.Height);
                float width = image.Width * scale;
                float height = image.Height * scale;
                using var attributes = new System.Drawing.Imaging.ImageAttributes();
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                PointF topLeft = new((size.Width - width) / 2, (size.Height - height) / 2);
                graphics.DrawImage(image, [topLeft, new(topLeft.X + width, topLeft.Y), new(topLeft.X, topLeft.Y + height)],
                    new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
            }
            var frost = glass ? CreateFrost(frame, dpi, palette.IsDark) : null;
            return new Frame(frame, frost, client, dpi, palette.Surface);
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    private static TextureBrush CreateFrost(Bitmap source, int dpi, bool dark)
    {
        using var small = new Bitmap(source, Frame.Reduced(source.Size));
        if (small.Width > 1 && small.Height > 1)
        {
            try
            {
                using var blur = new BlurEffect((dark ? 7f : 6f) * dpi / 96f, false);
                small.ApplyEffect(blur, Rectangle.Empty);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or NotSupportedException)
            {
                RuntimeDiagnostics.Report("界面外观", "模糊效果不可用", $"改用缩小的背景图。{ex.Message}");
            }
        }
        return new TextureBrush(small, WrapMode.TileFlipXY);
    }

    private void WindowDisposed(object? sender, EventArgs e)
    {
        if (sender is Form window) Detach(window);
    }

    private void Detach(Form window)
    {
        _windows.Remove(window);
        _glassWindows.Remove(window);
        if (_frames.Remove(window, out var frame)) frame.Dispose();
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
