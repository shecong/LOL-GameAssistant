using LOL_GameAssistant.BaseViewForm;
using System.Drawing.Drawing2D;

namespace LOL_GameAssistant.Helper;

/// <summary>明暗主题共用的磨砂底、卡片和边缘反光。只绘制应用内的背景。</summary>
internal static class GlassStyle
{
    internal static Color PanelTop(ThemePalette palette) => palette.IsDark
        ? Color.FromArgb(204, 36, 52, 78) : Color.FromArgb(208, Color.White);

    internal static Color PanelBottom(ThemePalette palette) => palette.IsDark
        ? Color.FromArgb(184, 14, 25, 45) : Color.FromArgb(164, 248, 251, 255);

    internal static Color Rim(ThemePalette palette) => palette.IsDark
        ? Color.FromArgb(59, 199, 224, 255) : Color.FromArgb(230, Color.White);

    // 无壁纸时用低饱和度的蓝、紫色光晕，让玻璃面板下方也有可辨识的色差。
    internal static void DrawBackground(Graphics graphics, Size size, ThemePalette palette)
    {
        bool dark = palette.IsDark;
        var bounds = new Rectangle(Point.Empty, size);
        using var wash = new LinearGradientBrush(bounds,
            dark ? Color.FromArgb(21, 42, 66) : Color.FromArgb(213, 231, 253),
            dark ? Color.FromArgb(11, 18, 34) : Color.FromArgb(235, 241, 251), 54f);
        graphics.FillRectangle(wash, bounds);
        Glow(.06f, .18f, dark ? Color.FromArgb(112, 21, 103, 146) : Color.FromArgb(148, 154, 213, 255));
        Glow(.88f, .03f, dark ? Color.FromArgb(108, 84, 66, 144) : Color.FromArgb(160, 204, 190, 255));
        Glow(.62f, 1f, dark ? Color.FromArgb(80, 23, 78, 106) : Color.FromArgb(126, 167, 227, 236));

        void Glow(float x, float y, Color color)
        {
            using var ellipse = new GraphicsPath();
            ellipse.AddEllipse((x - .55f) * size.Width, (y - .8f) * size.Height, size.Width * 1.1f, size.Height * 1.6f);
            using var brush = new PathGradientBrush(ellipse)
            {
                CenterColor = color,
                SurroundColors = [Color.FromArgb(0, color)]
            };
            graphics.FillPath(brush, ellipse);
        }
    }

    // 子控件独立重画同一张窗口底图，必须在所属面板的坐标系内补上相同的渐变。
    // 只取最近一层，避免连续嵌套的布局容器把背景叠成实色。
    internal static void Paint(Control surface, Graphics graphics, Rectangle clip, ThemePalette palette,
        TextureBrush? frost, SolidBrush? shade)
    {
        var origin = Point.Empty;
        Color rowTint = Color.Empty;
        for (Control? host = surface; host != null; host = host.Parent)
        {
            if (host != surface)
            {
                if (host is RecentMatchRow row) rowTint = row.GlassTint;
                if (host is RecordForm record) rowTint = record.GlassTint;
            }
            if (host is AntdUI.TabPage) break;
            if (host is GradientPanel or AntdUI.PageHeader or AntdUI.Panel or AntdUI.ContainerPanel
                or LiveGameWorkspace or MatchQueryViewport or MatchHistoryListHeader or MatchDetailStatisticsView ||
                host is AntdUI.Tabs && host == surface)
            {
                if (host.BackgroundImage == null)
                    PaintLayer(graphics, clip, host, origin, host == surface, palette, frost, shade);
                break;
            }
            origin.Offset(-host.Left, -host.Top);
        }
        if (!rowTint.IsEmpty)
        {
            using var tint = new SolidBrush(rowTint);
            graphics.FillRectangle(tint, clip);
        }
    }

    private static void PaintLayer(Graphics graphics, Rectangle clip, Control host, Point origin,
        bool paintEdge, ThemePalette palette, TextureBrush? frost, SolidBrush? shade)
    {
        var bounds = new Rectangle(origin, host.ClientSize);
        if (bounds.Width < 2 || bounds.Height < 2) return;
        Color top = PanelTop(palette), bottom = PanelBottom(palette);
        int radius = 0;
        if (host is GradientPanel card)
        {
            radius = card.CornerRadius + 3;
            // 蓝红队标头和排位卡沿用自身的语义色。
            if (card.StartColor.A != 0) top = Color.FromArgb(card.StrongTint ? 245 : top.A, card.StartColor);
            if (card.EndColor.A != 0) bottom = Color.FromArgb(card.StrongTint ? 236 : bottom.A, card.EndColor);
        }
        else if (host is AntdUI.Panel panel)
        {
            radius = panel.Radius;
            if (panel is MatchPlayerCard && panel.BackColor != palette.SurfaceRaised)
            {
                top = Color.FromArgb(236, panel.BackColor);
                bottom = Color.FromArgb(214, panel.BackColor);
            }
        }
        else if (host is AntdUI.PageHeader or AntdUI.Tabs)
        {
            top = Color.FromArgb(palette.IsDark ? 183 : 178, palette.SurfaceRaised);
            bottom = Color.FromArgb(palette.IsDark ? 162 : 149, palette.SurfaceRaised);
        }
        else if (host is LiveGameWorkspace or MatchQueryViewport or MatchDetailStatisticsView)
        {
            // 数据行还会绘制自己的胜负/选中底色，承托层仅略微提亮或压暗。
            top = bottom = Color.FromArgb(68, palette.Surface);
        }

        using var fill = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical);
        if (!paintEdge || radius <= 0)
        {
            if (frost != null)
            {
                graphics.FillRectangle(frost, clip);
                if (shade != null) graphics.FillRectangle(shade, clip);
            }
            graphics.FillRectangle(fill, clip);
            if (paintEdge && host is AntdUI.Tabs tabs && tabs.SelectedIndex >= 0 && tabs.SelectedIndex < tabs.Pages.Count)
            {
                using var divider = new Pen(Rim(palette));
                int y = tabs.Pages[tabs.SelectedIndex].Top - 1;
                graphics.DrawLine(divider, 0, y, bounds.Width, y);
            }
            return;
        }

        bounds.Width--;
        bounds.Height--;
        radius = Math.Min(WindowLayout.Px(host, radius), Math.Min(bounds.Width, bounds.Height) / 2);
        using var path = GradientPanel.RoundedRect(bounds, radius);
        using var edge = new LinearGradientBrush(bounds, Rim(palette),
            palette.IsDark ? Color.FromArgb(20, Color.White) : Color.FromArgb(38, 77, 105, 146),
            LinearGradientMode.Vertical);
        using var pen = new Pen(edge, Math.Max(1f, host.DeviceDpi / 96f));
        var previous = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (frost != null)
        {
            graphics.FillPath(frost, path);
            if (shade != null) graphics.FillPath(shade, path);
        }
        graphics.FillPath(fill, path);
        graphics.DrawPath(pen, path);
        graphics.SmoothingMode = previous;
    }
}
