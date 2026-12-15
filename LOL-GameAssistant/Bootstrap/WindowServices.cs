using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Application.Builds;
using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Coaching;
using LOL_GameAssistant.Application.Files;
using LOL_GameAssistant.Application.Friends;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Insights;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Profiles;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Application.Teams;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Ai;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.Coaching;
using LOL_GameAssistant.Infrastructure.Files;
using LOL_GameAssistant.Infrastructure.GameData;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.LiveGame;
using LOL_GameAssistant.Infrastructure.Players;
using LOL_GameAssistant.Infrastructure.Settings;

namespace LOL_GameAssistant.Bootstrap;

internal sealed record LivePageServices(
    ILiveClientGameStateService LiveClientGameStateService,
    Application.Automation.PostGameAutomation Automation,
    IChampionSelectChatService ChampionSelectChatService,
    IPremadeDetectionService PremadeDetectionService,
    IProfileIconService ProfileIconService,
    IGameAssetService GameAssetService,
    IRankedStatsService RankedStatsService,
    IPenguPluginService PenguPlugin)
{
    internal Action<Infrastructure.Pengu.PenguPlayerStatistics?>? PublishVisualStatistics { get; init; }

    internal static LivePageServices Default { get; } = new LivePageServices(
        AppCompositionRoot.LiveClientGameStateService,
        AppCompositionRoot.Automation,
        AppCompositionRoot.ChampionSelectChatService,
        AppCompositionRoot.PremadeDetectionService,
        AppCompositionRoot.ProfileIconService,
        AppCompositionRoot.GameAssetService,
        AppCompositionRoot.RankedStatsService,
        AppCompositionRoot.PenguPlugin)
    {
        PublishVisualStatistics = AppCompositionRoot.CreateVisualStatisticsPublisher(AppCompositionRoot.PenguPlugin)
    };
}

internal sealed record ShellServices(
    Infrastructure.Pengu.PenguFirstRunSetup PenguFirstRun,
    IPenguLocalLoaderService PenguLocalLoader,
    IPenguPluginService PenguPlugin,
    IUpdateReleaseService UpdateReleaseService,
    ICslolSkinService CslolSkins,
    LOL_GameAssistant.Application.Skins.ISkinCoreService SkinCoreService,
    ISkinEngineCoordinator SkinEngines,
    LOL_GameAssistant.Infrastructure.Skins.SkinIntentAutoApply SkinIntentAutoApply,
    Func<EnemyJungleRouteService> CreateEnemyJungleRouteService,
    IGameOverlayBridge GameOverlay,
    Func<Infrastructure.Lounge.LoungeClient> CreateLoungeClient)
{
    internal static ShellServices Default { get; } = new(
        AppCompositionRoot.PenguFirstRun,
        AppCompositionRoot.PenguLocalLoader,
        AppCompositionRoot.PenguPlugin,
        AppCompositionRoot.UpdateReleaseService,
        AppCompositionRoot.CslolSkins,
        AppCompositionRoot.SkinCoreService,
        AppCompositionRoot.SkinEngines,
        AppCompositionRoot.SkinIntentAutoApply,
        AppCompositionRoot.CreateEnemyJungleRouteService,
        AppCompositionRoot.GameOverlay,
        AppCompositionRoot.CreateLoungeClient);
}

internal sealed record MatchServices(
    IClientCapabilityService ClientCapabilities,
    IOpggBuildApplyService OpggBuildApplyService,
    IPlayerProfileService PlayerProfileService,
    RankedLpTracker RankedLpTracker,
    IChampionCatalog ChampionCatalog)
{
    internal static MatchServices Default { get; } = new(
        AppCompositionRoot.ClientCapabilities,
        AppCompositionRoot.OpggBuildApplyService,
        AppCompositionRoot.PlayerProfileService,
        AppCompositionRoot.RankedLpTracker,
        AppCompositionRoot.ChampionCatalog);
}
