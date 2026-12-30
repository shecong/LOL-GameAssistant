using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;

namespace LOL_GameAssistant.Application.Settings;

// Hot paths read scalars without exposing the mutable settings graph.
internal readonly record struct RuntimeSettings(bool OpggBuildAssistantEnabled, bool AutoApplyRuneBuild,
    bool GameKdaAnnouncementEnabled, bool ChampSelectKdaAnnouncementEnabled, string BattleOverlayHotkey, string CslolGamePath, SkinEngineMode SkinEngineMode,
    int SkinWriteThresholdMs)
{
    internal static RuntimeSettings From(AssistantSettings s) => new(s.OpggBuildAssistantEnabled, s.AutoApplyRuneBuild,
        s.GameKdaAnnouncementEnabled, s.ChampSelectKdaAnnouncementEnabled, s.BattleOverlayHotkey, s.CslolGamePath, s.SkinEngineMode,
        s.SkinWriteThresholdMs);
}

internal interface IRuntimeSettingsProvider { RuntimeSettings Runtime { get; } }

internal static class RuntimeSettingsExtensions
{
    internal static RuntimeSettings ReadRuntime(this IApplicationSettingsStore store) =>
        store is IRuntimeSettingsProvider source ? source.Runtime : RuntimeSettings.From(store.Load());
}

[Flags]
internal enum SettingsChange
{
    None = 0, Appearance = 1, Input = 2, Overlays = 4, Refresh = 8, Announcements = 16,
    Recommendations = 32, Builds = 64, Performance = 128, Rating = 256, All = 511
}

/// <summary>Compare only fields with runtime side effects. Never mutate the caller's settings or log their contents.</summary>
internal sealed class SettingsCoordinator
{
    private AssistantSettings? _last;
    private static object Input(AssistantSettings s) => (s.HoldToTopHotkey, s.HoldToTopOnlyWhenLeagueFocused,
        s.WindowOpacityPercent, s.BattleOverlayEnabled, s.BattleOverlayHotkey, s.EnemyJungleRouteEnabled,
        s.EnemyJungleRouteHotkey, s.SkinCoreEnabled, s.SkinHotkeysEnabled, s.SkinPickerHotkey,
        s.SkinPreviousHotkey, s.SkinNextHotkey, s.GameKdaHotkeyEnabled, s.GameKdaHotkey, s.GameKdaPlayerHotkeysEnabled,
        s.QuickShoutHotkeysEnabled, s.QuickShoutBuiltInHotkey, s.QuickShoutCustomHotkey, s.QuickShoutBatchHotkey);
    private static object Appearance(AssistantSettings s) =>
        (s.LanguageMode, s.ThemeMode, s.WallpaperEnabled, s.WallpaperStrength, s.WallpaperId);
    private static object Overlays(AssistantSettings s) =>
        (s.BattleOverlayEnabled, s.BattleOverlayLayout, s.ChampSelectCompanionEnabled, s.MayhemOverlayEnabled, s.MayhemAutoScanEnabled,
            s.ChampSelectRuneButtonEnabled, s.ChampSelectTeamHoverEnabled, s.ChampSelectBenchEnhanced,
            s.ChampSelectBenchPriorityHighlight, s.ChampSelectCompanionFallbackEnabled,
            s.ChampSelectBenchDock, s.ChampSelectBenchDockOffset);
    private static object Announcements(AssistantSettings s) =>
        (s.ChampSelectKdaAnnouncementEnabled, s.GameKdaAnnouncementEnabled, s.GameKdaPremadeAnnouncementEnabled,
            s.ChampSelectKdaAnnouncementTemplate, s.GameKdaOnePlayerPerLine);
    private static object Advice(CloudAiSettings a) => (a.RecommendationEnabled, a.Provider, a.Model, a.BaseUrl,
        a.EncryptedApiKey, a.DynamicRefreshEnabled, a.DynamicRefreshSeconds, a.MinimumRequestSeconds, a.MatchRequestBudget,
        a.StructuredOutputEnabled, a.ShowRecommendationPopup, a.RecommendationOverlayEnabled, a.RecommendationOverlayPosition,
        a.RecommendationOverlayOffsetX, a.RecommendationOverlayOffsetY, a.RecommendationOverlayDurationSeconds);

    internal SettingsChange Observe(AssistantSettings next)
    {
        var old = _last;
        _last = next.Copy();
        if (old == null) return SettingsChange.All;
        var changes = SettingsChange.None;
        if (!Appearance(old).Equals(Appearance(next))) changes |= SettingsChange.Appearance;
        if (!Input(old).Equals(Input(next))) changes |= SettingsChange.Input;
        if (!Overlays(old).Equals(Overlays(next)) || !old.AramBenchPriorityChampions.SequenceEqual(next.AramBenchPriorityChampions))
            changes |= SettingsChange.Overlays;
        if (old.AutoRefresh != next.AutoRefresh || old.AutoRefreshIntervalSeconds != next.AutoRefreshIntervalSeconds)
            changes |= SettingsChange.Refresh;
        if (!Announcements(old).Equals(Announcements(next))) changes |= SettingsChange.Announcements;
        if (old.UseTraditionalKdaRating != next.UseTraditionalKdaRating ||
            old.RecentPerformanceMinimumGames != next.RecentPerformanceMinimumGames)
            // 评分变更由现有卡片重新发布结果。只有发送开关等实际变化才重取阵容。
            changes |= SettingsChange.Rating;
        if (old.HighPerformanceEnabled != next.HighPerformanceEnabled) changes |= SettingsChange.Performance;
        if (!Advice(old.Ai).Equals(Advice(next.Ai))) changes |= SettingsChange.Recommendations;
        if (old.OpggBuildAssistantEnabled != next.OpggBuildAssistantEnabled || old.AutoApplyRuneBuild != next.AutoApplyRuneBuild)
            changes |= SettingsChange.Builds;
        return changes;
    }
}
