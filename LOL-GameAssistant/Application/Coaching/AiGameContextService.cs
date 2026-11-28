using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.Coaching;
using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Application.Coaching;

/// <summary>
/// 编排客户端阶段、选人阵容与当前玩家实时状态，生成发送给 AI 的最小上下文。
/// 不读取认证信息，也不访问隐藏对局数据。
/// </summary>
public sealed class AiGameContextService : IAiGameContextService
{
    private readonly ILobbyService _lobbyService;
    private readonly IPlayerProfileService _playerProfileService;
    private readonly IChampionSelectService _championSelectService;
    private readonly ILiveClientGameStateService _liveClientGameStateService;
    private readonly ILaneKnowledgeService _laneKnowledgeService;
    private readonly IChampionCatalog _championCatalog;
    private readonly IAugmentReviewService? _augmentReview;
    private DateTimeOffset _liveSessionStarted = DateTimeOffset.MaxValue;
    private bool _wasInProgress;

    /// <summary>初始化 AiGameContextService 的实例状态，并保存传入的依赖或数据。</summary>
    public AiGameContextService(
        ILobbyService lobbyService,
        IPlayerProfileService playerProfileService,
        IChampionSelectService championSelectService,
        ILiveClientGameStateService liveClientGameStateService,
        ILaneKnowledgeService laneKnowledgeService,
        IChampionCatalog championCatalog,
        IAugmentReviewService? augmentReview = null)
    {
        _lobbyService = lobbyService;
        _playerProfileService = playerProfileService;
        _championSelectService = championSelectService;
        _liveClientGameStateService = liveClientGameStateService;
        _laneKnowledgeService = laneKnowledgeService;
        _championCatalog = championCatalog;
        _augmentReview = augmentReview;
    }

    /// <summary>收集当前游戏阶段可用的 AI 建议上下文。</summary>
    public async Task<AiGameContext> CollectAsync(CancellationToken cancellationToken = default)
    {
        string? phase = await _lobbyService.GetGameFlowPhaseAsync(cancellationToken).ConfigureAwait(false);
        string phaseText = string.IsNullOrWhiteSpace(phase) ? "未连接" : phase;
        bool inProgress = phase == "InProgress";
        if (inProgress && !_wasInProgress) _liveSessionStarted = DateTimeOffset.UtcNow;
        _wasInProgress = inProgress;
        string? myPuuid = await GetMyPuuidAsync(cancellationToken).ConfigureAwait(false);

        if (string.Equals(phase, "ChampSelect", StringComparison.OrdinalIgnoreCase))
            return await CollectChampSelectAsync(phaseText, myPuuid, cancellationToken).ConfigureAwait(false);
        if (string.Equals(phase, "InProgress", StringComparison.OrdinalIgnoreCase))
            return await CollectInProgressAsync(phaseText, myPuuid, cancellationToken).ConfigureAwait(false);

        return new AiGameContext
        {
            Phase = phaseText,
            LaneKnowledge = _laneKnowledgeService.GetAdvice("通用", "通用")
        };
    }

    /// <summary>从选人会话收集英雄、队友和操作阶段信息。</summary>
    private async Task<AiGameContext> CollectChampSelectAsync(
        string phase,
        string? myPuuid,
        CancellationToken cancellationToken)
    {
        Task<ChampionSelectionSnapshot?> sessionTask = _championSelectService.GetSessionAsync(cancellationToken);
        Task<LobbySnapshot?> lobbyTask = _lobbyService.GetLobbyAsync(cancellationToken);
        Task<ActiveGameSnapshot?> flowTask = _lobbyService.GetCurrentSessionAsync(cancellationToken);
        ChampionSelectionSnapshot? session = await sessionTask.ConfigureAwait(false);
        LobbySnapshot? lobby = await lobbyTask.ConfigureAwait(false);
        ActiveGameSnapshot? flow;
        try { flow = await flowTask.ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { flow = null; }
        string gameMode = !string.IsNullOrWhiteSpace(lobby?.GameMode)
            ? lobby.GameMode : flow?.GameMode ?? "";
        int queueId = lobby?.QueueId is > 0 ? lobby.QueueId : flow?.QueueId ?? 0;
        if (session == null)
        {
            return new AiGameContext
            {
                Phase = phase,
                Mode = "峡谷选人",
                GameMode = gameMode,
                QueueId = queueId,
                LaneKnowledge = _laneKnowledgeService.GetAdvice("通用", "通用")
            };
        }

        ChampionSelectionMember? me = session.MyTeam.FirstOrDefault(member => member.CellId == session.LocalPlayerCellId) ??
                                     session.MyTeam.FirstOrDefault(member => member.Puuid == myPuuid);
        // 选人动作会比 myTeam.championId 更早更新；优先读取本人的 pick 动作，
        // 已完成动作可能是交换前的旧英雄，此时以队伍信息为准；尚未选择时读取预选意图。
        int selectedPickId = GetCurrentMyActionChampion(session);
        int championId = selectedPickId > 0 ? selectedPickId
            : me?.ChampionId > 0 ? me.ChampionId
            : session.Actions.SelectMany(group => group).FirstOrDefault(action =>
                action.ActorCellId == session.LocalPlayerCellId && action.Completed &&
                string.Equals(action.Type, "pick", StringComparison.OrdinalIgnoreCase) && action.ChampionId > 0)?.ChampionId
                ?? me?.ChampionPickIntent ?? 0;
        string champion = _championCatalog.GetDisplayName(championId);
        string role = NormalizeRole(me?.AssignedPosition);
        var enemies = session.TheirTeam.Select(member => _championCatalog.GetDisplayName(member.ChampionId)).Where(IsKnownChampion).ToList();
        var enemyIds = session.TheirTeam.Select(member => member.ChampionId).Where(id => id > 0).ToList();
        var allies = session.MyTeam.Select(member => _championCatalog.GetDisplayName(member.ChampionId)).Where(IsKnownChampion).ToList();
        // 客户端分路仅是分配结果，不能证明实际对线关系；由玩家在建议页确认。
        string matchup = "";

        return new AiGameContext
        {
            Phase = phase,
            Mode = NormalizeLiveMode(gameMode),
            GameMode = gameMode,
            QueueId = queueId,
            MyChampion = champion,
            MyChampionId = championId,
            MyRole = role,
            AlliedChampions = allies,
            EnemyChampions = enemies,
            EnemyChampionIds = enemyIds,
            LaneKnowledge = _laneKnowledgeService.GetAdvice(champion, role, matchup)
        };
    }

    /// <summary>从进行中的对局收集玩家状态及推荐上下文。</summary>
    private async Task<AiGameContext> CollectInProgressAsync(
        string phase,
        string? myPuuid,
        CancellationToken cancellationToken)
    {
        // LCU 队伍信息与 Live Client 快照相互独立，并行读取以减少一次建议刷新的等待。
        Task<ActiveGameSnapshot?> sessionTask = _lobbyService.GetCurrentSessionAsync(cancellationToken);
        Task<Domain.LiveGame.LiveClientGameSnapshot?> liveSnapshotTask = _liveClientGameStateService.GetSnapshotAsync(cancellationToken);
        ActiveGameSnapshot? session = await sessionTask.ConfigureAwait(false);
        Domain.LiveGame.LiveClientGameSnapshot? liveSnapshot = await liveSnapshotTask.ConfigureAwait(false);
        var teamOne = session?.TeamOne ?? Array.Empty<GameTeamMember>();
        var teamTwo = session?.TeamTwo ?? Array.Empty<GameTeamMember>();
        GameTeamMember? me = string.IsNullOrWhiteSpace(myPuuid) ? null :
            teamOne.Concat(teamTwo).FirstOrDefault(member => member.Puuid == myPuuid);
        if (me == null)
            return new AiGameContext
            {
                Phase = phase,
                HasLiveClientData = false,
                LaneKnowledge = _laneKnowledgeService.GetAdvice("通用", "通用")
            };
        bool mineIsTeamOne = me != null && teamOne.Any(member => member.Puuid == me.Puuid);
        var allies = (mineIsTeamOne ? teamOne : teamTwo).Select(member => _championCatalog.GetDisplayName(member.ChampionId)).Where(IsKnownChampion).ToList();
        var enemies = (mineIsTeamOne ? teamTwo : teamOne).Select(member => _championCatalog.GetDisplayName(member.ChampionId)).Where(IsKnownChampion).ToList();
        var (gameMode, queueId, mode) = LiveModeContextResolver.Resolve(session, liveSnapshot?.GameMode);
        string champion = _championCatalog.GetDisplayName(me?.ChampionId ?? 0);
        string role = NormalizeRole(string.IsNullOrWhiteSpace(me?.Position) ? liveSnapshot?.Telemetry?.Self?.Position : me.Position);
        string matchup = "";

        return new AiGameContext
        {
            Phase = phase,
            Mode = mode,
            GameMode = gameMode,
            QueueId = queueId,
            MyChampion = champion,
            MyChampionId = me?.ChampionId ?? 0,
            MyRole = role,
            CurrentGold = liveSnapshot?.CurrentGold ?? 0,
            GameTimeSeconds = liveSnapshot?.GameTimeSeconds ?? 0,
            HasLiveClientData = liveSnapshot != null,
            Telemetry = liveSnapshot?.Telemetry,
            CurrentItems = liveSnapshot?.Items ?? Array.Empty<string>(),
            AlliedChampions = allies,
            EnemyChampions = enemies,
            EnemyChampionIds = (mineIsTeamOne ? teamTwo : teamOne)
                .Select(member => member.ChampionId)
                .Where(id => id > 0)
                .ToList(),
            ConfirmedAugmentOptions = GetConfirmedAugments(mode),
            ConfirmedAugmentDescriptions = GetConfirmedAugments(mode).Select(name =>
                _augmentReview?.Choices.FirstOrDefault(c => c.Name == name && !string.IsNullOrWhiteSpace(c.Description)))
                .Where(c => c != null).Select(c => c!.Name + "：" + c.Description).ToArray(),
            LaneKnowledge = _laneKnowledgeService.GetAdvice(champion, role, matchup)
        };
    }

    private IReadOnlyList<string> GetConfirmedAugments(string mode)
    {
        if (!mode.Contains("海克斯", StringComparison.Ordinal) || _augmentReview?.LastScan is not { } scan ||
            scan.ScannedAt < _liveSessionStarted || DateTimeOffset.UtcNow - scan.ScannedAt > TimeSpan.FromSeconds(45)) return [];
        return scan.Cards.Where(c => c.Corrected && c.Id.HasValue)
            .Select(c => _augmentReview.Choices.FirstOrDefault(choice => choice.Id == c.Id)?.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Cast<string>().Distinct().ToArray();
    }

    /// <summary>从当前玩家的选人动作中确定英雄标识。</summary>
    private static int GetCurrentMyActionChampion(ChampionSelectionSnapshot session) =>
        session.Actions.SelectMany(group => group)
            .FirstOrDefault(action =>
                action.ActorCellId == session.LocalPlayerCellId &&
                string.Equals(action.Type, "pick", StringComparison.OrdinalIgnoreCase) &&
                action.IsInProgress && !action.Completed &&
                action.ChampionId > 0)?.ChampionId ?? 0;

    /// <summary>
    /// 实时客户端在未分配位置时会返回字面量 “NONE”，原样送给模型会变成无意义的位置描述
    /// （界面上就会显示“亚索（NONE）”）。这里统一归成“通用”，与选人阶段的兜底一致。
    /// </summary>
    private static string NormalizeRole(string? position)
    {
        string value = (position ?? "").Trim();
        return value.Length == 0 ||
               value.Equals("NONE", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("UNSELECTED", StringComparison.OrdinalIgnoreCase)
            ? "通用"
            : value;
    }

    /// <summary>读取当前召唤师的唯一标识。</summary>
    private async Task<string?> GetMyPuuidAsync(CancellationToken cancellationToken)
    {
        try
        {
            // 身份随客户端账号变化；不能在服务生命周期内永久缓存。
            return (await _playerProfileService.GetCurrentAsync(cancellationToken).ConfigureAwait(false))?.Puuid;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            // 本地资料端点短暂不可用时保留空身份；AI 时间线会等待下一次完整上下文刷新。
        }
        return null;
    }

    /// <summary>判断英雄标识是否存在于当前英雄目录。</summary>
    private static bool IsKnownChampion(string name) => !string.IsNullOrWhiteSpace(name);

    /// <summary>结合游戏模式和队列信息统一实时模式名称。</summary>
    private static string NormalizeLiveMode(string? mode) => mode?.Trim().ToUpperInvariant() switch
    {
        "ARAM" => "深渊大乱斗",
        string kiwi when kiwi.StartsWith("KIWI", StringComparison.Ordinal) => "海克斯大乱斗",
        "CHERRY" or "ARENA" => "斗魂竞技场",
        "URF" or "ARURF" => "无限火力",
        "NEXUSBLITZ" or "NEXUS_BLITZ" => "极限闪击",
        "CLASSIC" or "CLASSIC SR" => "峡谷对局",
        _ => "峡谷对局"
    };
}