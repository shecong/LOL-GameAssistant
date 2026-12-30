namespace LOL_GameAssistant.Domain.Settings;

/// <summary>快捷换人栏停靠边。偏移按该边剩余可移动长度的千分比保存。</summary>
internal static class BenchDock
{
    internal const string Embedded = "Embedded";
    internal const string Top = "Top";
    internal const string Bottom = "Bottom";
    internal const string Left = "Left";
    internal const string Right = "Right";
    internal const int OffsetMax = 1000;
    internal const int Center = OffsetMax / 2;

    internal static bool IsDetached(string? value) => value is Top or Bottom or Left or Right;
    internal static string Normalize(string? value) => IsDetached(value) ? value! : Embedded;
    internal static int NormalizeOffset(int value) => Math.Clamp(value, 0, OffsetMax);
}
