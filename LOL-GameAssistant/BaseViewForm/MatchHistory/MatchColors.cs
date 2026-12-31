using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal static class MatchColors
{
    internal static Color Win(ThemePalette palette) =>
        palette.IsDark ? Color.FromArgb(107, 221, 184) : Color.FromArgb(8, 119, 94);

    internal static Color Loss(ThemePalette palette) =>
        palette.IsDark ? Color.FromArgb(255, 164, 175) : Color.FromArgb(177, 63, 80);
}
