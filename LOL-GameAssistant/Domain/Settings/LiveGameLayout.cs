namespace LOL_GameAssistant.Domain.Settings;

public enum LiveGameLayout
{
    Classic = 0,
    // Values 1–4 belonged to retired layouts. Never reinterpret saved preferences.
    PanoramicCards = 5
}

/// <summary>只控制经典卡片的可视高度，十场战绩及评级样本均独立于此设置。</summary>
internal static class ClassicHistoryRows
{
    internal const int Default = 5;
    internal static ReadOnlySpan<int> Options => [3, Default, 7, 10];
    internal static int Normalize(int rows) => Options.Contains(rows) ? rows : Default;
}
