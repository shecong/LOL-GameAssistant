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

/// <summary>
/// 应用组合根：仅此处允许把应用接口与基础设施实现装配在一起。
/// 领域、应用和表现层均不直接 new LCU 传输对象。
/// </summary>
public static class AppCompositionRoot
{
    internal static Action<Infrastructure.Pengu.PenguPlayerStatistics?> CreateVisualStatisticsPublisher(IPenguPluginService plugin) =>
        new Infrastructure.Pengu.PenguVisualSettingsService(() => plugin.PluginsDirectory).PublishStatistics;
    public static IApplicationSettingsStore ApplicationSettingsStore { get; } = new LegacyApplicationSettingsStore();

    // Capture eligibility before selecting a loader creates the persisted plugin path.
    public static Infrastructure.Pengu.PenguFirstRunSetup PenguFirstRun { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant"),
        InitializePenguAsync);

    private static async Task InitializePenguAsync(CancellationToken cancellationToken)
    {
        var loader = await PenguLocalLoader.InstallFromGiteeAsync(cancellationToken).ConfigureAwait(false);
        PenguPlugin.SelectDirectory(loader.PluginsDirectory);
        PenguPlugin.Install();
        Infrastructure.Pengu.PenguRegionalLoaders.RefreshInstalledPlugins(loader.PluginsDirectory);
        if (!File.Exists(Path.Combine(loader.PluginsDirectory, Infrastructure.Pengu.PenguPluginService.PluginId, "settings.json")))
            new Infrastructure.Pengu.PenguVisualSettingsService(() => loader.PluginsDirectory)
                .Save(Infrastructure.Pengu.PenguFirstRunSetup.VisualDefaults);
        new Infrastructure.Pengu.PenguClientOptionsService(() => Path.Combine(Path.GetDirectoryName(loader.CorePath)!, "config"))
            .Save(Infrastructure.Pengu.PenguFirstRunSetup.ClientDefaults, developerTools: true);
        PenguPlugin.SetEnabled(true);
        // 国服/外服区域 Loader 有启用会话时，加载入口归区域 Loader 管；
        // 这里再调全局视觉 Loader 会把 IFEO 抢回去，导致国服/外服解锁突然失效。
        if (!Infrastructure.Pengu.PenguRegionalLoaders.TryRestoreSessions(out _)) PenguLocalLoader.SetActivated(true);
        else _ = RestartLeagueClientWhenSafeAsync();
    }

    /// <summary>
    /// 让客户端重启以加载插件，但只在安全相位做（条件见 <see cref="Infrastructure.Skins.ClientRestartPolicy"/>）。
    /// </summary>
    private static Task<bool> RestartLeagueClientWhenSafeAsync() =>
        Infrastructure.Skins.ClientRestartPolicy.RestartWhenSafeAsync(
            LcuRequestSender, Infrastructure.Skins.CslolSkinService.IsGameRunning);

    public static IPenguLocalLoaderService PenguLocalLoader { get; } = new Infrastructure.Pengu.PenguLocalLoaderService(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "pengu-loader-local.json"));

    public static IPenguPluginService PenguPlugin { get; } = new Infrastructure.Pengu.PenguPluginService(
            () => Infrastructure.Pengu.PenguReleaseInstaller.GetPluginDirectory(PenguLocalLoader.SourceDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "pengu-plugin.json"));

    static AppCompositionRoot()
    {
        // 设计器创建嵌套页面时不注册进程级事件，也不执行启动恢复。
        if (UiDesignMode.IsActive()) return;

        System.Windows.Forms.Application.ApplicationExit += (_, _) => TclsLoginLauncher.Cancel();
        System.Windows.Forms.Application.ApplicationExit += (_, _) => RankBorderLoading.Dispose();
        System.Windows.Forms.Application.ApplicationExit += (_, _) => (CslolSkins as IDisposable)?.Dispose();
        System.Windows.Forms.Application.ApplicationExit += (_, _) => SkinIntentAutoApply.Dispose();
        System.Windows.Forms.Application.ApplicationExit += (_, _) => SkinPatch.Dispose();
        System.Windows.Forms.Application.ApplicationExit += (_, _) => (ForeignSkins as IDisposable)?.Dispose();
        System.Windows.Forms.Application.ApplicationExit += (_, _) => ReleaseRegionalLoaders();
        RankBorderLoading.Changed += update => LOL_GameAssistant.Helper.RuntimeDiagnostics.Report("加载边框", update.Status, update.Message);
        SkinPatch.RestoreOnStartup();
        Infrastructure.LeagueClient.ChampionSelectSessionCache.Shared.Changed += () =>
        {
            if (!Infrastructure.LeagueClient.ChampionSelectSessionCache.Shared.TryGetCurrent(out _))
                SkinSelections.Cache.Invalidate();
        };
        MatchAnalysisSettings.Policy = () =>
        {
            var settings = ApplicationSettingsStore.Load();
            return new(50, settings.RecentPerformanceMinimumGames, UseTraditionalKdaRating: settings.UseTraditionalKdaRating);
        };
        PlayerHistoryRepository.For(MatchHistoryService).Diagnostic += detail =>
            LOL_GameAssistant.Helper.RuntimeDiagnostics.Report("战绩共享仓库", "读取", detail);
        MatchHistoryRequestPolicy.Shared.Diagnostic = detail =>
            LOL_GameAssistant.Helper.RuntimeDiagnostics.Report("战绩请求队列", "读取", detail);
        Automation.Changed += step => LOL_GameAssistant.Helper.RuntimeDiagnostics.Report("自动化 · " + step.Name, step.State, step.Detail);
        if (LcuRequestSender is LcuHttpRequestSender requests) requests.RequestCompleted += ClientCapabilities.Observe;
    }

    /// <summary>退出时只还原自己启用的区域 Loader，别的 Loader 占着入口就不动。</summary>
    private static void ReleaseRegionalLoaders()
    {
        foreach (var loader in new[] { Infrastructure.Pengu.PenguRegionalLoaders.China, Infrastructure.Pengu.PenguRegionalLoaders.International })
        {
            try
            {
                if (loader.ReadSession() is null) continue;
                loader.TryDeactivate(out _);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                LOL_GameAssistant.Helper.RuntimeDiagnostics.WriteException(error);
            }
        }
    }

    public static LOL_GameAssistant.Application.Skins.ISkinCoreService SkinCoreService { get; } =
        new LOL_GameAssistant.Infrastructure.Skins.NativeSkinCoreService(
            new LOL_GameAssistant.Infrastructure.Skins.SelectableSkinCoreTransport(
                new LOL_GameAssistant.Infrastructure.Skins.NativeSkinCoreTransport(Path.Combine(AppContext.BaseDirectory, "Tools", "SkinCore"),
                    diagnostic: LOL_GameAssistant.Helper.RuntimeDiagnostics.ReportSkinCoreFailure, diagnosticsEnabled: () => RuntimeDiagnostics.Enabled),
                new LOL_GameAssistant.Infrastructure.Skins.NativeSkinCoreTransport(Path.Combine(AppContext.BaseDirectory, "Tools", "SkinCoreHybrid"), kernelRelay: true,
                    diagnostic: LOL_GameAssistant.Helper.RuntimeDiagnostics.ReportSkinCoreFailure, diagnosticsEnabled: () => RuntimeDiagnostics.Enabled),
                ApplicationSettingsStore.Load().SkinCoreMode),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "SkinCore", "events.jsonl"),
            loggingEnabled: () => RuntimeDiagnostics.Enabled,
            memoryAllowed: () => (ApplicationSettingsStore.Load().SkinEngineMode is LOL_GameAssistant.Domain.Skins.SkinEngineMode.Memory
                or LOL_GameAssistant.Domain.Skins.SkinEngineMode.Foreign) && CslolSkins?.IsRunning != true);

    private static readonly ILcuRequestSender LcuRequestSender = new LcuHttpRequestSender();
    internal static SkinOwnershipBadges StartSkinOwnershipBadges(GameMain main) =>
        new(main, ApplicationSettingsStore, SkinEngines, LeagueClientEventStream,
            new Infrastructure.Skins.SkinOwnershipReader(LcuRequestSender),
            new Infrastructure.Skins.SkinOwnershipBridge(LcuRequestSender, () => PenguPlugin.PluginsDirectory));

    /// <summary>游戏外换肤在应用前核对当前客户端安装目录。</summary>
    public static ICslolSkinService CslolSkins { get; } = new LOL_GameAssistant.Infrastructure.Skins.OptionalCslolSkinService(
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "FileSkinResources"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "Cslol"),
        Path.Combine(LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot, "update-source.json"),
        memoryEnabled: () => SkinCoreService.Enabled || ApplicationSettingsStore.Load().SkinEngineMode != LOL_GameAssistant.Domain.Skins.SkinEngineMode.File)
    {
        ReadClientInstallDirectory = token => ClientInstallDirectory.ReadAsync(LcuRequestSender, token)
    };

    /// <summary>LCU 皮肤目录缓存 + 选择解析（Rose 的 ChampionSkinCache / chroma_id_map）。</summary>
    public static Infrastructure.Skins.SkinSelectionResolver SkinSelections { get; } = new(new Infrastructure.Skins.LcuSkinCache(LcuRequestSender));

    /// <summary>读取选人阶段已确认的实际皮肤槽位（等待未拥有皮肤点击被服务器回退）。</summary>
    public static Task<int?> ReadConfirmedFileSkinSlotAsync(int championId, CancellationToken token) =>
        Infrastructure.Skins.FileSkinSlotSelection.ReadStableSlotAsync(championId,
            ct => LcuRequestSender.GetStringAsync(Infrastructure.Skins.FileSkinSlotSelection.SessionEndpoint, ct), token);

    /// <summary>保留旧调用方的布尔返回值，手动重启统一检查客户端和对局阶段。</summary>
    public static async Task<bool> RestartLeagueClientAsync() =>
        await RequestPenguRestartAsync(CancellationToken.None).ConfigureAwait(false) == Domain.LeagueClient.ClientRestartResult.Requested;

    internal static Task<Domain.LeagueClient.ClientRestartResult> RequestPenguRestartAsync(CancellationToken token) =>
        Infrastructure.Skins.ClientRestartPolicy.RequestAsync(LcuRequestSender,
            Infrastructure.Skins.CslolSkinService.IsGameRunning, Infrastructure.Skins.ClientRestartPolicy.IsClientRunning, token);

    /// <summary>外服换肤：与国服共用落盘引擎，目录单独指向外服安装。</summary>
    public static IForeignSkinService ForeignSkins { get; } =
        new LOL_GameAssistant.Infrastructure.Skins.ForeignSkinPatchService(
            ApplicationSettingsStore, LcuRequestSender,
            LOL_GameAssistant.Infrastructure.Skins.CslolSkinService.IsGameRunning);

    /// <summary>只使用客户端自带皮肤的落盘换肤：写入目标英雄 WAD 的 skin0.bin，游戏退出后还原。</summary>
    public static Infrastructure.Skins.Wad.SkinPatchEngine SkinPatch { get; } = new(
        new Infrastructure.Skins.Wad.SkinPatchStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "SkinPatch")),
        ResolveSelectedGameDirectory,
        Infrastructure.Skins.CslolSkinService.IsGameRunning,
        (championId, token) => Infrastructure.Skins.Wad.SkinPatchEngine.ReadChampionAliasAsync(LcuRequestSender, championId, token),
        SkinSelections.ResolveSlotAsync,
        gameFlowPhase: token => LcuRequestSender.GetStringAsync("/lol-gameflow/v1/gameflow-phase", token));

    public static ISkinEngineCoordinator SkinEngines { get; } = new SkinEngineCoordinator(SkinCoreService, CslolSkins,
        ApplicationSettingsStore, LOL_GameAssistant.Infrastructure.Skins.CslolSkinService.IsGameRunning, ForeignSkins,
        stopPatch: () => SkinPatch.Restore("关闭落盘换肤"));

    /// <summary>选人页皮肤点击意图 → 落盘 WAD 补丁 / 局内内存换肤。</summary>
    public static LOL_GameAssistant.Infrastructure.Skins.SkinIntentAutoApply SkinIntentAutoApply { get; } =
        new(CslolSkins, SkinCoreService, ApplicationSettingsStore, () => Infrastructure.Pengu.PenguRegionalLoaders.ActivePluginsDirectory() ?? PenguPlugin.PluginsDirectory, LcuRequestSender,
            SkinPatch, ForeignSkins);

    /// <summary>当前设置下解析出来的 Game 目录；换肤、物品集和客户端操作共用。</summary>
    private static string? ResolveSelectedGameDirectory()
    {
        var settings = ApplicationSettingsStore.Load();
        return Infrastructure.Skins.CslolSkinService.ResolveGameDirectory(settings.GameClientPath)
            ?? Infrastructure.Skins.CslolSkinService.ResolveGameDirectory(settings.CslolGamePath)
            ?? Infrastructure.Skins.CslolSkinService.ResolveGameDirectory(
                LocalGameClientLauncher.ResolveExecutable(settings.GameClientPath) ?? "");
    }

    public static IFileSkinPreferencesStore FileSkinPreferences { get; } = new LOL_GameAssistant.Infrastructure.Skins.FileSkinPreferencesStore(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "Cslol", "browser.json"));

    public static IFileSkinArtworkService FileSkinArtwork { get; } = new LOL_GameAssistant.Infrastructure.Skins.FileSkinArtworkService(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant", "Cslol", "artwork"));

    public static IClientRegaliaService ClientRegaliaService { get; } = new LcuClientRegaliaService(LcuRequestSender);

    public static IClientIdentityService ClientIdentityService { get; } = new LcuClientIdentityService(LcuRequestSender,
        detail => LOL_GameAssistant.Helper.RuntimeDiagnostics.Report("身份装饰", "诊断", detail));

    private static readonly Infrastructure.Sgp.SgpClient Sgp = new(LcuRequestSender);
    private static readonly PlayerDataCacheScope PlayerCacheScope = new(LcuRequestSender);
    public static IClientCapabilityService ClientCapabilities { get; } = new LcuClientCapabilityService(LcuRequestSender);
    public static IPartyService PartyService { get; } = new LcuPartyService(LcuRequestSender);

    public static LOL_GameAssistant.Application.Skins.IChampionSkinResourceService ChampionSkinResourceService { get; } =
        new LcuChampionSkinResourceService(LcuRequestSender, () => LOL_GameAssistant.LoLApi.Game_Api.gameversion);

    public static LOL_GameAssistant.Application.Skins.ISkinPopularityService SkinPopularityService { get; } =
        new LOL_GameAssistant.Infrastructure.Skins.OpggSkinPopularityService();

    public static Infrastructure.Lounge.LoungeClient CreateLoungeClient() =>
        new(new Infrastructure.Lounge.LoungeLcuReader(LcuRequestSender, MatchHistoryService, RankedStatsService));

    public static LcuQuickShoutService QuickShoutService { get; } = new(LcuRequestSender);

    /// <summary>本地客户端扫描与启动服务。</summary>
    public static IGameClientLauncher GameClientLauncher => TclsLoginLauncher;

    /// <summary>发布版本查询服务。</summary>
    public static IUpdateReleaseService UpdateReleaseService { get; } = new ServerUpdateReleaseService();

    /// <summary>用户明确选择的文本导出服务。</summary>
    public static ITextExportService TextExportService { get; } = new TextExportService();

    public static ICompanionExperienceStore CompanionExperienceStore { get; } = new CompanionExperienceStore();

    private static readonly LeagueClientConnection LeagueClientConnectionImplementation = new();

    /// <summary>LCU 连接探测服务。</summary>
    public static ILeagueClientConnection LeagueClientConnection { get; } = LeagueClientConnectionImplementation;

    /// <summary>LCU 游戏流程事件流；认证和 WebSocket 协议由基础设施处理。</summary>
    public static ILeagueClientEventStream LeagueClientEventStream { get; } =
        new LcuGameFlowEventStream(LeagueClientConnectionImplementation);

    /// <summary>好友观战用例的应用服务实例。</summary>
    public static IFriendSpectateService FriendSpectateService { get; } =
        new LcuFriendSpectateService(LcuRequestSender);

    public static IPlayerSpectateService PlayerSpectateService { get; } =
        new LcuPlayerSpectateService((ILcuResultRequestSender)LcuRequestSender);

    /// <summary>好友列表查询服务。</summary>
    public static IFriendDirectoryService FriendDirectoryService { get; } =
        new LcuFriendDirectoryService(LcuRequestSender);

    /// <summary>玩家头像资源服务。</summary>
    public static IProfileIconService ProfileIconService { get; } =
        new LcuProfileIconService(LcuRequestSender);

    /// <summary>召唤师资料查询服务。</summary>
    public static IPlayerProfileService PlayerProfileService { get; } =
        new CachedPlayerProfileService(new Infrastructure.Sgp.SgpPlayerProfileService(Sgp, new LcuPlayerProfileService(LcuRequestSender)), context: PlayerCacheScope.GetAsync);

    /// <summary>收藏召唤师列表存储。</summary>
    public static IFavoritePlayerStore FavoritePlayerStore { get; } = new LegacyFavoritePlayerStore();

    public static ISettingsSecretProtector SettingsSecretProtector { get; } = new DpapiSettingsSecretProtector();

    public static RankBorderLoadingCoordinator RankBorderLoading { get; } = new(SkinCoreService,
        () => ApplicationSettingsStore.Load(), () =>
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("League of Legends");
            try { return processes.Length == 1 ? processes[0].Id : null; }
            finally { foreach (var process in processes) process.Dispose(); }
        });

    public static ITclsAccountStore TclsAccounts { get; } = new LocalTclsAccountStore();

    public static TclsAutomaticClientLauncher TclsLoginLauncher { get; } = new(new LocalGameClientLauncher(),
        () => ApplicationSettingsStore.Load(), TclsAccounts);

    /// <summary>战绩列表和单局详情查询服务。</summary>
    public static IMatchHistoryService MatchHistoryService { get; } = new CachedMatchHistoryService(
        new LcuFallbackMatchHistoryService(new Infrastructure.Sgp.SgpMatchHistoryService(Sgp), new LegacyMatchHistoryService()),
        context: PlayerCacheScope.GetAsync);

    public static EnemyJungleRouteService CreateEnemyJungleRouteService() =>
        new(LobbyService, PlayerProfileService, MatchHistoryService, new Infrastructure.Sgp.SgpMatchTimelineService(Sgp));

    /// <summary>单双排、灵活组排查询服务。</summary>
    public static IRankedStatsService RankedStatsService { get; } = new CachedRankedStatsService(
        new LcuFallbackRankedStatsService(new Infrastructure.Sgp.SgpRankedStatsService(Sgp), new LegacyRankedStatsService()),
        context: PlayerCacheScope.GetAsync);

    /// <summary>游戏数据版本初始化服务。</summary>
    public static Task EnsureGameDataVersionAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return LOL_GameAssistant.LoLApi.Game_Api.GetGameversion(token);
    }

    private static readonly CachedGameAssetService CachedGameAssets = new(
        new LegacyGameAssetService(), () => LOL_GameAssistant.LoLApi.Game_Api.gameversion);

    /// <summary>英雄、装备和技能等只读游戏资源服务。</summary>
    public static IGameAssetService GameAssetService => CachedGameAssets;

    /// <summary>节能时将两类图标的内存上限降到原来的四分之一，保留磁盘缓存和正在进行的请求。</summary>
    internal static void ConfigurePerformanceCaches(bool highPerformance)
    {
        int divisor = highPerformance ? 1 : 4;
        CachedGameAssets.SetIconCapacity(CachedGameAssetService.DefaultIconCapacity / divisor);
        AugmentCatalog.ConfigurePerformance(AugmentCatalog.DefaultIconBytes / divisor, refreshOnUse: !highPerformance);
    }

    public static IGameOverlayBridge GameOverlay { get; } = new NativeGameOverlayBridge();

    private static readonly AugmentReviewScanner ReviewedAugments = new(new LocalAugmentScanner(GameOverlay),
        () => AugmentCatalog.GetAll().Where(c => c.Id >= 1000).Select(c => new AugmentCatalogChoice(c.Id, c.Name, AugmentCatalog.GetDescription(c.Id))).ToArray());

    public static IAugmentScanner AugmentScanner { get; } = ReviewedAugments;
    public static IAugmentReviewService AugmentReview { get; } = ReviewedAugments;
    public static IAugmentInfoService AugmentInfoService { get; } = new AugmentInfoService();

    /// <summary>英雄 ID 与展示名称目录。</summary>
    public static IChampionCatalog ChampionCatalog { get; } = new LegacyChampionCatalog();

    /// <summary>外置版 OP.GG 英雄 T 级与 ARAM 平衡修正公开数据。</summary>
    public static IChampionInsightsService ChampionInsightsService { get; } =
        new OpggChampionInsightsService(ChampionCatalog);

    /// <summary>大厅、匹配确认与游戏流程服务。</summary>
    public static ILobbyService LobbyService { get; } = new LegacyLobbyService();

    internal static Infrastructure.Companion.CompanionMatchController CreateCompanionMatches(
        ILobbyService lobby, IClientFeatureService features,
        Func<(long Revision, Domain.LeagueClient.GameFlowPhase Phase)> readPhase,
        Func<string, long, CancellationToken, Task<bool>> beforeAction) =>
        new(lobby, features, LcuRequestSender, readPhase, beforeAction);

    internal static RankedLpTracker RankedLpTracker { get; } = new(LobbyService,
        new LcuPlayerProfileService(LcuRequestSender), new LegacyRankedStatsService(),
        new Infrastructure.Sgp.SgpMatchHistoryService(Sgp), RankedLpStore.Shared);

    /// <summary>选人读取和自动禁用、选用服务。</summary>
    public static IChampionSelectService ChampionSelectService { get; } = new LegacyChampionSelectService();

    /// <summary>向 LCU 当前英雄选择聊天会话发送一条消息。</summary>
    public static IChampionSelectChatService ChampionSelectChatService { get; } =
        new LcuChampionSelectChatService(LcuRequestSender);

    public static ICurrentRegionService CurrentRegionService { get; } = new LcuCurrentRegionService(LcuRequestSender);

    /// <summary>回放、奖励、赛后、社交与快捷大厅等外置客户端增强功能。</summary>
    public static IClientFeatureService ClientFeatureService { get; } =
        new LcuClientFeatureService(LcuRequestSender, ClientCapabilities);

    /// <summary>OP.GG 公开推荐到本机 LCU 符文页和自定义物品集的一键配置。</summary>
    public static IOpggBuildApplyService OpggBuildApplyService { get; } = CreateBuildApplyService();

    private static IOpggBuildApplyService CreateBuildApplyService()
    {
        var itemSetCache = new GameItemSetCache(LcuRequestSender, ResolveSelectedGameDirectory);
        var apply = new OpggBuildApplyService(LcuRequestSender, ChampionCatalog, RememberAppliedRune, itemSetCache);
        return new VerifiedBuildApplyService(new CachedOpggBuildApplyService(apply,
            () => LOL_GameAssistant.LoLApi.Game_Api.gameversion), LcuRequestSender, itemSetCache: itemSetCache);
    }

    private static void RememberAppliedRune(LOL_GameAssistant.Domain.Builds.PersonalRunePreset applied)
    {
        ApplicationSettingsStore.Update(settings =>
        {
            var existing = settings.PersonalRunePresets.FirstOrDefault(preset => preset.ChampionId == applied.ChampionId &&
                preset.Mode == applied.Mode && preset.Position == applied.Position && preset.PrimaryStyleId == applied.PrimaryStyleId &&
                preset.SubStyleId == applied.SubStyleId && preset.RunePerkIds.SequenceEqual(applied.RunePerkIds));
            if (existing == null) settings.PersonalRunePresets.Add(applied);
            else { existing.LastAppliedAt = applied.LastAppliedAt; existing.ItemBlocks = applied.ItemBlocks; }
        });
    }

    /// <summary>仅读取本机当前玩家实时状态的服务。</summary>
    public static ILiveClientGameStateService LiveClientGameStateService { get; } = new LiveClientGameStateService();

    public static LOL_GameAssistant.Application.LiveGame.BattleOverlayService BattleOverlayService { get; } =
        new(PlayerProfileService, RankedStatsService, MatchHistoryService);

    public static ILocalCacheManagementService LocalCacheManagementService { get; } = new LocalCacheManagementService(matchCaches:
        [(PlayerHistoryRepository.MeasureAll, PlayerHistoryRepository.ClearAll)]);

    private static readonly ILaneKnowledgeService LaneKnowledgeService = new FileLaneKnowledgeService();

    private static readonly IAiGameContextService AiGameContextService = new AiGameContextService(
        LobbyService,
        PlayerProfileService,
        ChampionSelectService,
        LiveClientGameStateService,
        LaneKnowledgeService,
        ChampionCatalog, AugmentReview);

    /// <summary>近期同队关系的开黑检测服务。</summary>
    public static IPremadeDetectionService PremadeDetectionService { get; } = new LegacyPremadeDetectionService(MatchHistoryService);

    public static IRegionalPlayerQueryFactory RegionalPlayerQueries { get; } = new Infrastructure.Sgp.SgpRegionalPlayerQueryFactory(
        LcuRequestSender, new(PlayerProfileService, MatchHistoryService, RankedStatsService, PremadeDetectionService));

    /// <summary>本机上下文与云端 AI 建议服务。</summary>
    public static IAiCoachingService AiCoachingService { get; } = new LegacyAiCoachingService(AiGameContextService);

    /// <summary>云端 AI 共用的 HTTP 客户端：单实例复用连接，避免每次建议都重新握手。</summary>
    // 禁止重定向，避免自定义服务把带 API Key 的请求转发到另一个地址。
    private static readonly HttpClient AiHttpClient = new(LOL_GameAssistant.Helper.NetworkTrafficService.Handler(LOL_GameAssistant.Helper.NetworkModule.Ai, new HttpClientHandler { AllowAutoRedirect = false }))
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    /// <summary>根据当前可见对局数据生成时间线建议的 AI 适配器。</summary>
    public static IAiRecommendationProvider AiRecommendationProvider { get; } =
        new CloudAiRecommendationProvider(new CloudAiRecommendationService(AiHttpClient));

    /// <summary>独立于页面生命周期的局内建议调度器。</summary>
    public static IRecommendationCoordinator RecommendationCoordinator { get; } =
        new RecommendationCoordinator(AiCoachingService, AiRecommendationProvider, laneKnowledge: LaneKnowledgeService);

    public static Application.Automation.PostGameAutomation Automation { get; } = new(ClientFeatureService, PartyService);
}
