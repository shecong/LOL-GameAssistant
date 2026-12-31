using LOL_GameAssistant.BaseViewForm;

namespace LOL_GameAssistant.Helper;

internal static class WallpaperControlStyle
{
    internal static Action? Apply(Control control, bool useGlass)
    {
        // 玻璃只替换背景层。保留按钮的主次、菜单选中态和表格原有的高对比度样式。
        if (useGlass && control is not (AntdUI.Panel or AntdUI.ContainerPanel or AntdUI.PageHeader
            or AntdUI.Button or AntdUI.Input or Label or PictureBox)) return null;

        List<Action> restore = [];
        void Override<T>(T original, T value, Action<T> set)
        {
            if (EqualityComparer<T>.Default.Equals(original, value)) return;
            restore.Add(() => set(original));
            set(value);
        }

        var transparent = Color.Transparent;
        switch (control)
        {
            case AntdUI.Input input when useGlass && input.BackgroundImage == null:
                Override(input.BackColor, Color.FromArgb(206, UiTheme.Palette.SurfaceRaised), value => input.BackColor = value);
                break;
            case AntdUI.Button button when useGlass:
                if (button.Type == AntdUI.TTypeMini.Default && !button.Ghost && button.BackgroundImage == null)
                {
                    var palette = UiTheme.Palette;
                    Override(button.DefaultBack, Color.FromArgb(170, palette.SurfaceRaised), value => button.DefaultBack = value);
                    Override(button.DefaultBorderColor, GlassStyle.Rim(palette), value => button.DefaultBorderColor = value);
                }
                break;
            case AntdUI.Input input when input.BackgroundImage == null:
                Override(input.BackColor, transparent, value => input.BackColor = value);
                Override(input.BackExtend, null, value => input.BackExtend = value);
                break;
            case AntdUI.Button button when button.BackgroundImage == null:
                Override(button.Ghost, true, value => button.Ghost = value);
                if (button.BorderWidth == 0 && !string.IsNullOrEmpty(button.Text))
                    Override(button.BorderWidth, 1f, value => button.BorderWidth = value);
                break;
            case AntdUI.Segmented segmented:
                Override(segmented.BackColor, transparent, value => segmented.BackColor = value);
                Override(segmented.BackHover, transparent, value => segmented.BackHover = value);
                Override(segmented.BackActive, transparent, value => segmented.BackActive = value);
                Override(segmented.ForeActive, UiTheme.Palette.Accent, value => segmented.ForeActive = value);
                break;
            case AntdUI.Menu menu:
                Override(menu.BackHover, transparent, value => menu.BackHover = value);
                Override(menu.BackActive, transparent, value => menu.BackActive = value);
                Override(menu.ForeActive, UiTheme.Palette.Accent, value => menu.ForeActive = value);
                Override(menu.ShowSubBack, false, value => menu.ShowSubBack = value);
                Override(menu.ScrollBar.Back, false, value => menu.ScrollBar.Back = value);
                break;
            case AntdUI.Table table:
                Override(table.Back, transparent, value => table.Back = value);
                Override(table.ColumnBack, transparent, value => table.ColumnBack = value);
                var accent = UiTheme.Palette.Accent;
                Override(table.RowSelectedBg, Color.FromArgb(36, accent), value => table.RowSelectedBg = value);
                Override(table.RowHoverBg, Color.FromArgb(20, accent), value => table.RowHoverBg = value);
                Override(table.CellFocusedBg, Color.FromArgb(28, accent), value => table.CellFocusedBg = value);
                Override(table.ScrollBar.Back, false, value => table.ScrollBar.Back = value);
                break;
            case AntdUI.Chat.ChatList chat:
                Override(chat.BackBubble, transparent, value => chat.BackBubble = value);
                Override(chat.BackActiveBubble, Color.FromArgb(24, UiTheme.Palette.Accent), value => chat.BackActiveBubble = value);
                Override(chat.BackBubbleMe, transparent, value => chat.BackBubbleMe = value);
                Override(chat.BackActiveBubbleMe, Color.FromArgb(24, UiTheme.Palette.Accent), value => chat.BackActiveBubbleMe = value);
                Override(chat.ForeBubbleMe, UiTheme.Palette.TextPrimary, value => chat.ForeBubbleMe = value);
                Override(chat.ScrollBar.Back, false, value => chat.ScrollBar.Back = value);
                break;
            case AntdUI.Progress progress:
                Override(progress.Back, Color.FromArgb(40, UiTheme.Palette.TextSecondary), value => progress.Back = value);
                break;
            case AntdUI.YScrollBar scroll:
                Override(scroll.Back, false, value => scroll.Back = value);
                break;
            case AntdUI.XScrollBar scroll:
                Override(scroll.Back, false, value => scroll.Back = value);
                break;
            case AntdUI.Panel panel when panel.BackgroundImage == null:
                Override(panel.Back, transparent, value => panel.Back = value);
                Override(panel.BackExtend, null, value => panel.BackExtend = value);
                break;
            case AntdUI.ContainerPanel container when container.BackgroundImage == null:
                Override(container.Back, transparent, value => container.Back = value);
                Override(container.BackExtend, null, value => container.BackExtend = value);
                break;
            case AntdUI.PageHeader header:
                Override(header.BackExtend, null, value => header.BackExtend = value);
                break;
            case AntdUI.Avatar avatar:
                Override(avatar.BackColor, transparent, value => avatar.BackColor = value);
                break;
            case AntdUI.Tag tag when tag.BackgroundImage == null:
                Override(tag.BackColor, transparent, value => tag.BackColor = value);
                break;
            case GradientPanel gradient:
                Override(gradient.StartColor, transparent, value => gradient.StartColor = value);
                Override(gradient.EndColor, transparent, value => gradient.EndColor = value);
                break;
            case Label or PictureBox:
                Override(control.BackColor, transparent, value => control.BackColor = value);
                break;
        }

        return restore.Count == 0 ? null : () =>
        {
            foreach (Action restoreProperty in restore) restoreProperty();
        };
    }
}
