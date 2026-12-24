using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class MatchHistoryListHeader : Control, IThemeAware
{
    private readonly Func<int>? _contentWidth;

    internal MatchHistoryListHeader(Func<int>? contentWidth = null)
    { _contentWidth = contentWidth; DoubleBuffered = true; Height = 32; Font = new Font(UiMetrics.FontFamily, 9.5F); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        WallpaperPainter.DrawBackdrop(this, e);
        e.Graphics.TranslateTransform(4, 0);
        foreach (var column in MatchListColumns.Get(Math.Max(0, Math.Min(Width, _contentWidth?.Invoke() ?? Width) - 8), Height, DeviceDpi))
            MatchListColumns.Text(e.Graphics, UiLanguage.T(column.Title), Font, UiTheme.Palette.TextSecondary, column.Bounds);
    }

    public void ApplyTheme(ThemePalette palette)
    { BackColor = palette.SurfaceRaised; Invalidate(); }
}

internal readonly record struct MatchListColumn(string Title, Rectangle Bounds);

internal static class MatchListColumns
{
    internal static MatchListColumn[] Get(int width, int height, int dpi)
    {
        int S(int n) => n * dpi / 96;
        bool wide = width >= S(1120), medium = width >= S(680), small = width < S(480);
        int x = S(14), end = Math.Max(x, width - S(26));
        int result = S(small ? 46 : 70), kda = S(small ? 95 : 120), duration = S(65), time = S(112);
        int mode = medium ? S(145) : 0, items = wide ? S(207) : 0;
        int hero = Math.Max(S(70), end - x - result - kda - (small ? 0 : duration + time) - mode - items);
        if (wide && hero > S(300))
        {
            int spare = hero - S(300); hero = S(300);
            mode += spare / 4; kda += spare / 4; items += spare / 3; time += spare - spare / 4 * 2 - spare / 3;
        }
        var columns = new List<MatchListColumn>();
        void Add(string title, int size) { if (size > 0) { columns.Add(new(title, new Rectangle(x, 0, size, height))); x += size; } }
        Add("结果", result); Add("英雄", hero); Add("模式", mode); Add("K / D / A", kda);
        Add("出装", items); Add("时长", small ? 0 : duration); Add("时间", small ? 0 : time);
        return columns.ToArray();
    }

    internal static void Text(Graphics graphics, string text, Font font, Color color, Rectangle area, TextFormatFlags extra = 0) =>
        TextRenderer.DrawText(graphics, text, font, area, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | extra);
}
