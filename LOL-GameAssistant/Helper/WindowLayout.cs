namespace LOL_GameAssistant.Helper;

internal static class WindowLayout
{
    internal static readonly string[] ResolutionPresets = ["1280x720", "1366x768", "1600x900", "1920x1080", "2560x1440", "3840x2160"];
    private sealed record SizeLimits(Size Minimum, Size Maximum, int Dpi);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, SizeLimits> OriginalLimits = new();

    internal static int Px(Control control, int logicalPixels) => control.LogicalToDeviceUnits(logicalPixels);

    internal static int LogicalWidth(Control control) => control.ClientSize.Width * 96 / control.DeviceDpi;

    internal static void ConfigureDpi(ContainerControl control)
    {
        control.SuspendLayout();
        control.AutoScaleMode = AutoScaleMode.Dpi;
        control.AutoScaleDimensions = new SizeF(96, 96);
        control.ResumeLayout(false);
    }

    internal static void FitToWorkingArea(Form window)
    {
        if (window.IsDisposed || window.WindowState != FormWindowState.Normal) return;
        FitToWorkingArea(window, Screen.FromControl(window).WorkingArea, window.DeviceDpi);
    }

    internal static void ApplyMainResolution(GameMain window, string resolution, bool center = false)
    {
        if (window.IsDisposed || !ResolutionPresets.Contains(resolution)) return;
        if (window.WindowState != FormWindowState.Normal)
        {
            if (center) return;
            window.WindowState = FormWindowState.Normal;
        }
        // 预设是主窗口的实际像素尺寸。先限制在当前屏幕内，避免大预设将窗口推到另一块屏幕。
        var parts = resolution.Split('x');
        var requested = new Size(int.Parse(parts[0]), int.Parse(parts[1]));
        FitToWorkingArea(window, Screen.FromControl(window).WorkingArea, window.DeviceDpi, requested, center);
    }

    internal static void PlaceForOpening(Form window)
    {
        if (window.IsDisposed || window.WindowState != FormWindowState.Normal) return;
        if (window.StartPosition != FormStartPosition.CenterParent) { FitToWorkingArea(window); return; }
        // WinForms only applies CenterParent automatically for modal dialogs.
        var owner = window.Owner;
        bool hasOwner = owner is { IsDisposed: false, Visible: true, WindowState: not FormWindowState.Minimized };
        Rectangle area = hasOwner ? Screen.FromControl(owner!).WorkingArea : Screen.FromControl(window).WorkingArea;
        FitToWorkingArea(window, area, window.DeviceDpi);
        Rectangle anchor = hasOwner ? owner!.Bounds : area;
        window.Location = new Point(anchor.Left + (anchor.Width - window.Width) / 2,
            anchor.Top + (anchor.Height - window.Height) / 2);
        FitToWorkingArea(window, area, window.DeviceDpi);
    }

    internal static void FitToWorkingArea(Form window, Rectangle area, int dpi, Size? requested = null, bool center = false)
    {
        if (window.IsDisposed || window.WindowState != FormWindowState.Normal) return;
        int margin = Math.Max(8, 16 * dpi / 96);
        area.Inflate(-margin, -margin);
        if (area.Width <= 0 || area.Height <= 0) return;
        var original = OriginalLimits.GetValue(window, value => new(value.MinimumSize, value.MaximumSize, dpi));
        // Restore the designed minimum when returning from a smaller monitor.
        var minimum = new Size(Math.Min(original.Minimum.Width * dpi / original.Dpi, area.Width),
            Math.Min(original.Minimum.Height * dpi / original.Dpi, area.Height));
        int maxWidth = original.Maximum.Width == 0 ? area.Width : Math.Min(area.Width, original.Maximum.Width * dpi / original.Dpi);
        int maxHeight = original.Maximum.Height == 0 ? area.Height : Math.Min(area.Height, original.Maximum.Height * dpi / original.Dpi);
        var maximum = new Size(maxWidth, maxHeight);
        if (window.MaximumSize != maximum) window.MaximumSize = Size.Empty;
        if (window.MinimumSize != minimum) window.MinimumSize = minimum;
        if (window.MaximumSize != maximum) window.MaximumSize = maximum;
        var target = requested ?? window.Size;
        var size = new Size(Math.Clamp(target.Width, minimum.Width, maxWidth),
            Math.Clamp(target.Height, minimum.Height, maxHeight));
        var location = center
            ? new Point(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2)
            : new Point(Math.Clamp(window.Left, area.Left, area.Right - size.Width),
                Math.Clamp(window.Top, area.Top, area.Bottom - size.Height));
        var bounds = new Rectangle(location, size);
        if (window.Bounds != bounds) window.Bounds = bounds;
    }
}
