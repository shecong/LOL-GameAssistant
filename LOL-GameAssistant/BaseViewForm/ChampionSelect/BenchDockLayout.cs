using LOL_GameAssistant.Domain.Settings;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>快捷换人条沿客户端边缘定位，偏移量为可移动距离的千分比。</summary>
internal static class BenchDockLayout
{
    internal static bool IsHorizontal(string edge) => edge is BenchDock.Top or BenchDock.Bottom;

    private static int Along(int travel, int offset) =>
        (int)Math.Round(travel * (BenchDock.NormalizeOffset(offset) / (double)BenchDock.OffsetMax));

    // 客户端跨屏时，按换人栏中心对应的客户端边缘选屏。右、下边界不包含在矩形内。
    internal static Point Anchor(Rectangle client, Size size, string edge, int offset)
    {
        if (IsHorizontal(edge))
        {
            int width = Math.Min(size.Width, client.Width);
            return new Point(client.Left + Along(client.Width - width, offset) + width / 2,
                edge == BenchDock.Top ? client.Top : client.Bottom - 1);
        }
        int height = Math.Min(size.Height, client.Height);
        return new Point(edge == BenchDock.Left ? client.Left : client.Right - 1,
            client.Top + Along(client.Height - height, offset) + height / 2);
    }

    internal static Rectangle Place(Rectangle client, Rectangle work, Size size, string edge, int offset, int dpi)
    {
        if (client.Width <= 0 || client.Height <= 0 || work.Width <= 0 || work.Height <= 0 ||
            size.Width <= 0 || size.Height <= 0) return Rectangle.Empty;

        bool horizontal = IsHorizontal(edge);
        int width = Math.Min(size.Width, horizontal ? Math.Min(client.Width, work.Width) : work.Width);
        int height = Math.Min(size.Height, horizontal ? work.Height : Math.Min(client.Height, work.Height));
        int travel = horizontal ? client.Width - width : client.Height - height;
        int along = Along(travel, offset);
        int gap = Px(4, dpi);

        // 优先停在客户端外侧。边缘余量只够放下换人条时，允许缩小间隙。
        int x = edge switch
        {
            BenchDock.Left => client.Left - work.Left >= width ? client.Left - width - gap : client.Left,
            BenchDock.Right => work.Right - client.Right >= width ? client.Right + gap : client.Right - width,
            _ => client.Left + along
        };
        int y = edge switch
        {
            BenchDock.Top => client.Top - work.Top >= height ? client.Top - height - gap : client.Top,
            BenchDock.Bottom => work.Bottom - client.Bottom >= height ? client.Bottom + gap : client.Bottom - height,
            _ => client.Top + along
        };
        // 只裁剪本次显示坐标，窗口重新移回屏幕时应恢复原先的相对位置。
        return new Rectangle(Math.Clamp(x, work.Left, work.Right - width),
            Math.Clamp(y, work.Top, work.Bottom - height), width, height);
    }

    internal static int Offset(Rectangle client, Size size, string edge, Point desiredTopLeft)
    {
        bool horizontal = IsHorizontal(edge);
        int travel = horizontal ? client.Width - size.Width : client.Height - size.Height;
        if (travel <= 0) return BenchDock.Center;
        int distance = horizontal ? desiredTopLeft.X - client.Left : desiredTopLeft.Y - client.Top;
        return (int)Math.Round(Math.Clamp(distance, 0, travel) * (double)BenchDock.OffsetMax / travel);
    }

    internal static string NearestEdge(Rectangle client, Point pointer, string current, int dpi, Rectangle bar = default)
    {
        // 外侧空间不足而贴在内侧时，允许握住标题任意位置一直拖到边的尽头。
        if (IsHorizontal(current) ? pointer.Y >= bar.Top && pointer.Y < bar.Bottom
            : pointer.X >= bar.Left && pointer.X < bar.Right) return current;
        // 有符号距离让指针移到窗口外时仍能选中对应边。拐角附近须明显越过分界线才换边。
        int left = pointer.X - client.Left, right = client.Right - pointer.X;
        int top = pointer.Y - client.Top, bottom = client.Bottom - pointer.Y;
        int nearest = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        int previous = current switch
        {
            BenchDock.Left => left, BenchDock.Right => right, BenchDock.Top => top, BenchDock.Bottom => bottom,
            _ => int.MaxValue
        };
        if (previous <= nearest + Px(12, dpi)) return current;
        if (nearest == left) return BenchDock.Left;
        if (nearest == right) return BenchDock.Right;
        return nearest == top ? BenchDock.Top : BenchDock.Bottom;
    }

    private static int Px(int value, int dpi) => (int)Math.Round(value * (dpi > 0 ? dpi : 96) / 96d);
}
