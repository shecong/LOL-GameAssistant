using LOL_GameAssistant.BaseViewForm;
using Microsoft.Win32;
using System.Runtime.CompilerServices;

namespace LOL_GameAssistant.Helper;

/// <summary>Application-level semantic colors and safe runtime theming for WinForms and custom controls.</summary>
public sealed record ThemePalette(
    bool IsDark,
    Color Surface,
    Color SurfaceRaised,
    Color SurfaceMuted,
    Color TextPrimary,
    Color TextSecondary,
    Color Border,
    Color Accent,
    Color BlueHeader,
    Color RedHeader);

/// <summary>允许控件在主题变化后更新自定义绘制颜色。</summary>
public interface IThemeAware
{
    /// <summary>将语义主题颜色应用到当前控件或窗口。</summary>
    void ApplyTheme(ThemePalette palette);
}

/// <summary>新建页面统一使用的基础字体、间距和输入控件高度。</summary>
public static class UiMetrics
{
    public const string FontFamily = "Microsoft YaHei UI";
    public const int SpaceSmall = 8;
    public const int SpaceMedium = 12;
    public const int SpaceLarge = 16;
    public const int ControlHeight = 40;
}

/// <summary>统一维护深浅主题配色，并将主题应用到已有和动态控件。</summary>
public static class UiTheme
{
    /// <summary>控件首次应用主题前的背景、前景及初始模式。</summary>
    private sealed record OriginalColors(Color BackColor, Color ForeColor, bool CapturedDark);
    /// <summary>渐变控件首次应用主题前的颜色和边框配置。</summary>
    private sealed record OriginalGradient(Color StartColor, Color EndColor, Color BorderColor, bool CapturedDark);
    /// <summary>按钮首次应用主题前的背景、边框及初始模式。</summary>
    private sealed record OriginalButtonColors(Color? Back, Color? Border, bool CapturedDark);

    private static readonly ConditionalWeakTable<Control, OriginalColors> Originals = new();
    private static readonly ConditionalWeakTable<GradientPanel, OriginalGradient> OriginalGradients = new();
    private static readonly ConditionalWeakTable<AntdUI.Button, OriginalButtonColors> OriginalButtons = new();
    private static readonly ConditionalWeakTable<Control, object> DynamicControls = new();
    private static string _mode = "System";
    private static readonly ThemePalette LightPalette = CreatePalette(false);
    private static readonly ThemePalette DarkPalette = CreatePalette(true);
    private static readonly object SystemThemeGate = new();
    private static long _nextSystemThemeRead;
    private static bool _systemDark;

    public static event EventHandler? Changed;

    /// <summary>根据当前主题模式返回语义配色。</summary>
    public static ThemePalette Palette => IsDark() ? DarkPalette : LightPalette;

    /// <summary>返回当前保存的主题模式。</summary>
    public static string Mode => _mode;

    /// <summary>切换当前显示模式并通知相关订阅者。</summary>
    public static void SetMode(string? mode)
    {
        string normalized = mode is "Light" or "Dark" or "System" ? mode : "System";
        if (string.Equals(_mode, normalized, StringComparison.Ordinal)) return;
        _mode = normalized;
        Interlocked.Exchange(ref _nextSystemThemeRead, 0);
        RuntimeDiagnostics.Report("界面主题", normalized, IsDark() ? "深色主题已生效" : "浅色主题已生效");
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>递归更新控件主题、调用自定义主题接口，并监听后续添加的控件。</summary>
    public static void Apply(Control root)
    {
        if (root.IsDisposed) return;
        ThemePalette palette = Palette;
        var wallpaper = WallpaperPainter.For(root);
        root.SuspendLayout();
        wallpaper?.BeginThemeUpdate(root);
        try
        {
            ApplyCore(root, palette);
            AntdContentTheme.Apply(root, palette);
            ApplyThemeAware(root, palette);
            WatchNewControls(root);
        }
        finally
        {
            wallpaper?.EndThemeUpdate(root);
            root.ResumeLayout(true);
            root.Invalidate(true);
        }
    }

    /// <summary>递归应用基础主题颜色，并保留原始颜色用于主题切换。</summary>
    private static void ApplyCore(Control control, ThemePalette palette)
    {
        OriginalColors original = Originals.GetValue(control, key => new OriginalColors(key.BackColor, key.ForeColor, palette.IsDark));
        if (!palette.IsDark)
        {
            control.BackColor = original.CapturedDark && IsDarkNeutral(original.BackColor)
                ? control is AntdUI.Panel or TextBox or ListBox or ComboBox ? palette.SurfaceRaised : palette.Surface
                : original.BackColor;
            control.ForeColor = original.CapturedDark && original.ForeColor.A > 0 &&
                original.ForeColor.GetBrightness() > .6f && IsNeutral(original.ForeColor)
                ? palette.TextPrimary
                : original.ForeColor;
        }
        else
        {
            // 每次从原始值重新计算。初次在深色模式创建的控件，其原始背景
            // 可能是 SurfaceRaised（亮度高于 IsVeryDarkNeutral 的阈值）；
            // 浅色切回深色时若不先恢复，就会保留上一次的浅色背景。
            control.BackColor = original.BackColor;
            control.ForeColor = original.ForeColor;
            if (IsLightNeutral(original.BackColor))
                control.BackColor = IsNearlyWhite(original.BackColor) ? palette.SurfaceRaised : palette.Surface;
            else if (!original.CapturedDark && IsVeryDarkNeutral(original.BackColor))
                control.BackColor = palette.SurfaceMuted;

            if (IsDarkNeutral(original.ForeColor))
                control.ForeColor = original.ForeColor.GetBrightness() < .42f ? palette.TextPrimary : palette.TextSecondary;
            else if (original.ForeColor.A > 0 && original.ForeColor.GetBrightness() < .55f)
                control.ForeColor = ControlPaint.Light(original.ForeColor, .55f);
        }

        if (original.ForeColor.ToArgb() == Color.DimGray.ToArgb() ||
            original.ForeColor.ToArgb() == Color.Gray.ToArgb())
            control.ForeColor = palette.TextSecondary;

        if (control is GradientPanel gradient)
        {
            OriginalGradient originalGradient = OriginalGradients.GetValue(
                gradient,
                panel => new OriginalGradient(panel.StartColor, panel.EndColor, panel.BorderColor, palette.IsDark));
            if (!palette.IsDark)
            {
                bool fromDark = originalGradient.CapturedDark &&
                    (IsDarkNeutral(originalGradient.StartColor) || IsDarkNeutral(originalGradient.EndColor));
                gradient.StartColor = fromDark ? palette.SurfaceRaised : originalGradient.StartColor;
                gradient.EndColor = fromDark ? palette.SurfaceMuted : originalGradient.EndColor;
                gradient.BorderColor = fromDark && originalGradient.BorderColor.A > 0
                    ? palette.Border : originalGradient.BorderColor;
            }
            else if (IsLightSurface(originalGradient.StartColor) || IsLightSurface(originalGradient.EndColor))
            {
                gradient.StartColor = palette.SurfaceRaised;
                gradient.EndColor = palette.SurfaceMuted;
                if (originalGradient.BorderColor.A > 0) gradient.BorderColor = palette.Border;
            }
            else
            {
                gradient.StartColor = originalGradient.StartColor;
                gradient.EndColor = originalGradient.EndColor;
                gradient.BorderColor = originalGradient.BorderColor;
            }
        }

        if (control is AntdUI.Button button && button.Type.ToString() != "Primary")
        {
            OriginalButtonColors colors = OriginalButtons.GetValue(button,
                key => new OriginalButtonColors(key.DefaultBack, key.DefaultBorderColor, palette.IsDark));
            button.DefaultBack = palette.IsDark ? palette.SurfaceMuted
                : colors.CapturedDark && colors.Back is Color back && IsDarkNeutral(back)
                    ? palette.SurfaceRaised : colors.Back;
            button.DefaultBorderColor = palette.IsDark ? palette.Border
                : colors.CapturedDark && colors.Border is Color border && IsDarkNeutral(border)
                    ? palette.Border : colors.Border;
            button.ForeColor = palette.TextPrimary;
            if (palette.IsDark)
            {
                button.BackColor = palette.SurfaceMuted;
            }
        }

        if (control is ComboBox combo && combo.DropDownStyle == ComboBoxStyle.DropDownList &&
            combo.DrawMode == DrawMode.Normal)
        {
            combo.DrawMode = DrawMode.OwnerDrawFixed;
            combo.FlatStyle = FlatStyle.Flat;
            combo.DrawItem += DrawComboItem;
        }

        if (control is ScrollableControl { AutoScroll: true } scrollable)
            NativeScrollBarTheme.Apply(scrollable, palette);

        foreach (Control child in control.Controls)
            ApplyCore(child, palette);
    }

    /// <summary>按当前主题绘制下拉选择项。</summary>
    private static void DrawComboItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox combo || e.Index < 0) return;
        ThemePalette palette = Palette;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color background = selected
            ? palette.IsDark ? Color.FromArgb(57, 90, 125) : Color.FromArgb(218, 234, 250)
            : palette.SurfaceRaised;
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, e.Bounds);
        TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font,
            e.Bounds, palette.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis);
        e.DrawFocusRectangle();
    }

    /// <summary>递归通知支持主题接口的控件更新自身样式。</summary>
    private static void ApplyThemeAware(Control control, ThemePalette palette)
    {
        if (control is IThemeAware aware) aware.ApplyTheme(palette);
        foreach (Control child in control.Controls)
            ApplyThemeAware(child, palette);
    }

    /// <summary>监听后续添加的动态控件并同步主题。</summary>
    private static void WatchNewControls(Control control)
    {
        if (!DynamicControls.TryGetValue(control, out _))
        {
            DynamicControls.Add(control, new object());
            control.ControlAdded += (_, args) => { if (args.Control != null) Apply(args.Control); };
        }
        foreach (Control child in control.Controls) WatchNewControls(child);
    }

    /// <summary>根据当前模式确定是否使用深色主题。</summary>
    private static bool IsDark() => _mode switch
    {
        "Dark" => true,
        "Light" => false,
        _ => IsSystemDark()
    };

    /// <summary>读取 Windows 当前主题偏好。</summary>
    private static bool IsSystemDark()
    {
        // Paint and hover callbacks request the palette repeatedly. Never open the registry
        // and allocate a palette for every control in every animation frame.
        long now = Environment.TickCount64;
        lock (SystemThemeGate)
        {
            if (now >= _nextSystemThemeRead)
            {
                _systemDark = ReadSystemDark();
                _nextSystemThemeRead = now + 1000;
            }
            return _systemDark;
        }
    }

    private static bool ReadSystemDark()
    {
        try
        {
            object? value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            return value is int number && number == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>构建深色或浅色主题使用的语义颜色集合。</summary>
    private static ThemePalette CreatePalette(bool dark) => dark
        ? new ThemePalette(true,
            Color.FromArgb(7, 17, 34), Color.FromArgb(13, 29, 50), Color.FromArgb(18, 38, 62),
            Color.FromArgb(235, 244, 255), Color.FromArgb(149, 176, 206), Color.FromArgb(41, 75, 110),
            Color.FromArgb(35, 193, 255), Color.FromArgb(16, 91, 154), Color.FromArgb(133, 43, 65))
        : new ThemePalette(false,
            Color.FromArgb(240, 243, 248), Color.White, Color.FromArgb(246, 248, 251),
            Color.FromArgb(35, 45, 55), Color.FromArgb(88, 99, 110), Color.FromArgb(210, 218, 228),
            Color.FromArgb(25, 118, 210), Color.FromArgb(25, 118, 210), Color.FromArgb(198, 40, 40));

    /// <summary>判断颜色是否属于浅色中性色。</summary>
    private static bool IsLightNeutral(Color color) =>
        color.A > 0 && color.GetBrightness() > .76f && IsNeutral(color);

    /// <summary>判断颜色是否接近白色。</summary>
    private static bool IsNearlyWhite(Color color) => color.GetBrightness() > .93f && IsNeutral(color);

    /// <summary>判断颜色是否属于深色中性色。</summary>
    private static bool IsDarkNeutral(Color color) =>
        color.A > 0 && color.GetBrightness() < .62f && IsNeutral(color);

    /// <summary>判断颜色是否属于较暗的中性色。</summary>
    private static bool IsVeryDarkNeutral(Color color) =>
        color.A > 0 && color.GetBrightness() < .2f && IsNeutral(color);

    /// <summary>判断颜色是否适合作为浅色背景。</summary>
    private static bool IsLightSurface(Color color) =>
        color.A > 0 && color.GetBrightness() > .76f &&
        Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) < 36;

    /// <summary>判断颜色是否接近灰阶中性色。</summary>
    private static bool IsNeutral(Color color) =>
        Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) < 42;
}
