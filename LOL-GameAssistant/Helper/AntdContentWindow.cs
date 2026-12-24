namespace LOL_GameAssistant.Helper;

internal sealed class AntdContentWindow : BorderlessAntdWindow, IThemeAware
{
    public void ApplyTheme(ThemePalette palette) => AntdContentTheme.Apply(this, palette);
}
