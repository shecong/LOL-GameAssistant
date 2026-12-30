namespace LOL_GameAssistant.Domain.Matches;

/// <summary>战绩列表的领域读模型。</summary>
public sealed class MatchHistoryResponse
{
    public MatchHistoryGames? Games { get; set; }
    public bool IsCached { get; set; }
    public DateTimeOffset? AcquiredAt { get; set; }
}

/// <summary>战绩分页结果与比赛条目。</summary>
public sealed class MatchHistoryGames
{
    public bool IsTotalKnown { get; set; } = true;
    public bool HasMore { get; set; }
    public bool IsTruncated { get; set; }
    public string Source { get; set; } = "LCU";

    /// <summary>本次原始索引窗口中缺少 SUMMARY 内容的记录数；不参与对局统计。</summary>
    public int MissingSummaryCount { get; set; }

    public string DataWarning => MissingSummaryCount > 0 ? $"已跳过 {MissingSummaryCount} 条缺失内容的历史记录，数据不完整" : "";
    public int GameCount { get; set; }
    public int GameIndexBegin { get; set; }
    public int GameIndexEnd { get; set; }
    public List<MatchHistoryGame> Games { get; set; } = new();
}

/// <summary>列表页展示所需的单场比赛摘要。</summary>
public sealed class MatchHistoryGame
{
    /// <summary>服务端原始分页位置，包含不可读记录；用于安全地对齐增量历史。</summary>
    public int? HistoryIndex { get; set; }

    internal MatchHistoryGame CopyAtHistoryIndex(int index)
    {
        var copy = (MatchHistoryGame)MemberwiseClone();
        copy.HistoryIndex = index;
        return copy;
    }

    public string PlatformId { get; set; } = "";
    public bool IsCrossRegion { get; set; }
    public bool HasFullParticipants { get; set; }
    public long GameId { get; set; }
    public long GameCreation { get; set; }
    public string GameMode { get; set; } = "";
    public string GameType { get; set; } = "";
    public int QueueId { get; set; }
    public int GameDuration { get; set; }
    public string EndOfGameResult { get; set; } = "";
    public bool IsRemake { get; set; }
    public List<MatchIdentity> ParticipantIdentities { get; set; } = new();

    /// <summary>LCU 战绩列表每场只带回被查询玩家本人的参赛数据。</summary>
    public List<MatchParticipant> Participants { get; set; } = new();
}

/// <summary>战绩列表摘要的业务计算。</summary>
public static class MatchHistoryGameExtensions
{
    /// <summary>SGP 摘要已包含所有参赛统计；导出无需再次下载每场相同 SUMMARY。</summary>
    public static MatchDetail ToSummaryDetail(this MatchHistoryGame game) => new()
    {
        PlatformId = game.PlatformId,
        IsCrossRegion = game.IsCrossRegion,
        HasFullParticipants = game.HasFullParticipants,
        GameId = game.GameId,
        gameDuration = game.GameDuration,
        gameMode = game.GameMode,
        queueId = game.QueueId.ToString(),
        _queueId = game.QueueId.ToString(),
        endOfGameResult = game.EndOfGameResult,
        IsRemake = game.IsRemake,
        gameCreationDate = game.GameCreation > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(game.GameCreation).ToString("O") : null,
        participants = game.Participants,
        participantIdentities = game.ParticipantIdentities.Select(p => new MatchParticipantIdentity { participantId = p.ParticipantId, player = p.Player }).ToList()
    };

    public static bool IsCustomGame(this MatchHistoryGame game) =>
        game.GameType.StartsWith("CUSTOM", StringComparison.OrdinalIgnoreCase) || game.QueueId == 3110 ||
        (game.QueueId == 0 && !string.Equals(game.GameType, "MATCHED_GAME", StringComparison.OrdinalIgnoreCase));

    /// <summary>短于该时长且未标记重开的对局按重开处理。</summary>
    private const int MinimumCountedDurationSeconds = 300;

    /// <summary>
    /// 是否计入近期评分：只排除能确认的重开局。
    /// endOfGameResult 为空、gameDuration 为 0 时按可计入处理，
    /// 否则客户端少返回一个字段就会让所有玩家一起退化成“数据不足”。
    /// </summary>
    public static bool IsCompletedGame(this MatchHistoryGame game) =>
        !game.IsRemake &&
        !game.EndOfGameResult.StartsWith("Abort", StringComparison.OrdinalIgnoreCase) &&
        !game.EndOfGameResult.Equals("Remake", StringComparison.OrdinalIgnoreCase) &&
        !game.EndOfGameResult.StartsWith("Remake_", StringComparison.OrdinalIgnoreCase) &&
        !(game.GameDuration is > 0 and < MinimumCountedDurationSeconds);

    /// <summary>根据玩家身份找到对应的参赛者统计。</summary>
    public static MatchParticipant? GetParticipant(this MatchHistoryGame game, string? puuid)
    {
        if (string.IsNullOrWhiteSpace(puuid)) return null;
        int? participantId = game.ParticipantIdentities
            .FirstOrDefault(item => item.Player?.Puuid == puuid)?.ParticipantId;
        // 部分 LCU 战绩摘要只返回被查询者本人一条 participant，却省略身份列表。
        // 该情况下仍可安全地用唯一的参赛数据；多人摘要绝不猜测身份。
        if (participantId is null && game.ParticipantIdentities.Count == 0 && game.Participants.Count == 1)
            return game.Participants[0];
        return participantId is null
            ? null
            : game.Participants.FirstOrDefault(item => item.participantId == participantId.Value);
    }

    // 单人摘要可能没有身份表，多人摘要必须能唯一核对身份和成绩。
    internal static MatchParticipant? VerifiedSummaryParticipant(this MatchHistoryGame game, string player, bool owner = true)
    {
        var ids = game.ParticipantIdentities;
        if (owner && game.Participants is [var only] && (ids is { Count: 0 } ||
            ids is [{ ParticipantId: 0 } identity] && identity.Player?.Puuid == player && only?.participantId == 0))
            return only;
        var slots = ids?.Where(i => i != null).Select(i => (i.ParticipantId, i.Player?.Puuid)) ?? [];
        return VerifiedParticipant(game.Participants, slots, player);
    }

    // 损坏的多人记录可能把多个人的编号都置成 0。只有身份和成绩一一对应才能补齐双方。
    internal static MatchParticipant? VerifiedParticipant(IReadOnlyList<MatchParticipant>? players,
        IEnumerable<(int Id, string? Puuid)> identities, string player)
    {
        if (players == null) return null;
        var matches = identities.Where(i => i.Puuid == player).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Id <= 0) return null;
        int slot = matches[0].Id;
        if (identities.Count(i => i.Id == slot) != 1) return null;
        var rows = players.Where(p => p?.participantId == slot).Take(2).ToArray();
        return rows.Length == 1 ? rows[0] : null;
    }

    /// <summary>将队列和游戏模式统一转换为玩法名称。</summary>
    public static string GetModeText(this MatchHistoryGame game) =>
        LolGameModeNames.GetModeText(game.QueueId.ToString(), game.GameMode);
}

/// <summary>实时对局与战绩摘要的模式匹配，兼容 KIWI 队列字段在不同端点缺失的情况。</summary>
public static class MatchModeComparer
{
    /// <summary>比较实时模式与历史对局模式是否一致。</summary>
    public static bool IsSameMode(int currentQueueId, string? currentMode, MatchHistoryGame history)
    {
        bool currentKiwi = currentQueueId is 2400 or 3270 || IsKiwi(currentMode);
        bool historyKiwi = history.QueueId is 2400 or 3270 || IsKiwi(history.GameMode);
        if (currentKiwi || historyKiwi) return currentKiwi && historyKiwi;

        // 国服自定义峡谷房间使用 3110；历史排位/匹配使用各自队列号。
        // 房间本身没有排位类型，以峡谷 PvP 作为参考，排除人机及轮换玩法。
        if (currentQueueId == 3110 &&
            (string.IsNullOrWhiteSpace(currentMode) || string.Equals(currentMode.Trim(), "CLASSIC", StringComparison.OrdinalIgnoreCase)))
            return history.QueueId is 0 or 2 or 4 or 6 or 14 or 400 or 410 or 420 or 430 or 440 or 490 or 3110 &&
                (string.IsNullOrWhiteSpace(history.GameMode) || string.Equals(history.GameMode.Trim(), "CLASSIC", StringComparison.OrdinalIgnoreCase));

        if (currentQueueId > 0 && history.QueueId > 0)
            return currentQueueId == history.QueueId;
        if (string.IsNullOrWhiteSpace(currentMode) ||
            string.IsNullOrWhiteSpace(history.GameMode)) return false;
        return string.Equals(currentMode, history.GameMode, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>识别海克斯大乱斗使用的 KIWI 模式标识。</summary>
    private static bool IsKiwi(string? mode) =>
        (mode ?? "").Trim().StartsWith("KIWI", StringComparison.OrdinalIgnoreCase);
}

/// <summary>战绩摘要中的参赛者身份。</summary>
public sealed class MatchIdentity
{
    public int ParticipantId { get; set; }
    public MatchPlayer? Player { get; set; }
}

/// <summary>单局比赛的领域读模型。</summary>
public sealed class MatchDetail
{
    public bool HasFullParticipants { get; set; }
    public string PlatformId { get; set; } = "";
    public bool IsCrossRegion { get; set; }
    public string endOfGameResult { get; set; } = "";
    public bool IsRemake { get; set; }
    public long GameId { get; set; }
    public string? gameCreationDate { get; set; }
    public int gameDuration { get; set; }
    public string gameMode { get; set; } = "";
    public string queueId { get; set; } = "";
    public string _queueId { get; set; } = "";
    public List<MatchParticipantIdentity> participantIdentities { get; set; } = new();
    public List<MatchParticipant> participants { get; set; } = new();
    public List<MatchTeam> teams { get; set; } = new();
}

/// <summary>领域对局详情中的队伍及禁用英雄信息。</summary>
public sealed class MatchTeam
{
    public int TeamId { get; set; }
    public List<int> BannedChampionIds { get; set; } = new();
}

/// <summary>单局内的玩家身份。</summary>
public sealed class MatchParticipantIdentity
{
    public int participantId { get; set; }
    public MatchPlayer? player { get; set; }
}

/// <summary>对局中的召唤师标识。</summary>
public sealed class MatchPlayer
{
    public string Puuid { get; set; } = "";
    public string GameName { get; set; } = "";
    public string SummonerName { get; set; } = "";
    public string TagLine { get; set; } = "";

    // 单局详情的既有 UI 使用 LCU 小写字段；在读模型内保留同义访问器，
    // 避免展示层重新了解 LCU 字段差异。
    public string puuid { get => Puuid; set => Puuid = value ?? ""; }

    /// <summary>兼容旧展示层的小写游戏名字段，并写入统一属性。</summary>
    public string gameName { get => GameName; set => GameName = value ?? ""; }

    /// <summary>兼容旧展示层的小写召唤师名称字段，并写入统一属性。</summary>
    public string summonerName { get => SummonerName; set => SummonerName = value ?? ""; }
}

/// <summary>单局中一名玩家的英雄、召唤师技能与统计。</summary>
public sealed class MatchParticipant
{
    public int championId { get; set; }
    public int participantId { get; set; }
    public int Spell1Id { get; set; }
    public int Spell2Id { get; set; }
    public int teamId { get; set; }
    /// <summary>该场历史对局的分路。来源不明时留空，不按英雄或召唤师技能猜测。</summary>
    public string Position { get; set; } = "";
    public MatchParticipantStats? stats { get; set; }

    internal static string ResolvePosition(string? teamPosition, string? individualPosition, string? lane, string? role,
        string? timelineLane, string? timelineRole)
    {
        static string Direct(string? value) => value?.Trim().ToUpperInvariant() switch
        {
            "TOP" => "TOP",
            "JUNGLE" => "JUNGLE",
            "MIDDLE" or "MID" => "MIDDLE",
            "BOTTOM" or "BOT" or "ADC" => "BOTTOM",
            "UTILITY" or "SUPPORT" => "UTILITY",
            _ => ""
        };

        // 旧时间线以 BOTTOM 表示整条下路，必须有角色字段才能区分双人组。
        static string FromLane(string? lane, string? role) => (lane?.Trim().ToUpperInvariant(), role?.Trim().ToUpperInvariant()) switch
        {
            ("TOP", "SOLO") => "TOP",
            ("MID" or "MIDDLE", "SOLO") => "MIDDLE",
            ("JUNGLE", "NONE" or "JUNGLE" or "SOLO") => "JUNGLE",
            ("BOT" or "BOTTOM", "DUO_CARRY" or "ADC") => "BOTTOM",
            ("BOT" or "BOTTOM" or "SUPPORT", "DUO_SUPPORT" or "SUPPORT" or "UTILITY") => "UTILITY",
            _ => ""
        };
        string position = Direct(teamPosition);
        if (position.Length == 0) position = Direct(individualPosition);
        if (position.Length == 0) position = FromLane(lane, role);
        return position.Length == 0 ? FromLane(timelineLane, timelineRole) : position;
    }
}

/// <summary>本项目战绩展示和评测所需的稳定统计字段。</summary>
public sealed class MatchParticipantStats
{
    public int largestKillingSpree { get; set; }
    public int assists { get; set; }
    public int champLevel { get; set; }
    public int deaths { get; set; }
    public int doubleKills { get; set; }
    public int goldEarned { get; set; }
    public int item0 { get; set; }
    public int item1 { get; set; }
    public int item2 { get; set; }
    public int item3 { get; set; }
    public int item4 { get; set; }
    public int item5 { get; set; }
    public int item6 { get; set; }
    public int kills { get; set; }
    public int neutralMinionsKilled { get; set; }
    public int pentaKills { get; set; }
    public int quadraKills { get; set; }
    public int totalDamageDealtToChampions { get; set; }
    public int totalDamageTaken { get; set; }
    public int totalHeal { get; set; }
    public int totalMinionsKilled { get; set; }
    public int totalTimeCrowdControlDealt { get; set; }
    public int tripleKills { get; set; }
    public int visionScore { get; set; }
    public bool Win { get; set; }

    /// <summary>缺失胜负字段的摘要不能按失败计入胜率。</summary>
    public bool HasWinResult { get; set; } = true;

    /// <summary>Missing KDA fields must not be treated as confirmed zero values.</summary>
    public bool HasKdaResult { get; set; } = true;

    public bool HasFarmResult { get; set; }
    public bool HasDamageResult { get; set; }
    public bool HasVisionResult { get; set; }
    public bool HasDamageTakenResult { get; set; }
    public bool HasHealResult { get; set; }
    public bool HasControlResult { get; set; }
    public bool HasGoldResult { get; set; }
    /// <summary>仅认参赛者本人的明确离开或挂机标记，不能从低 KDA 或队伍投降推断。</summary>
    public bool WasAfk { get; set; }
    /// <summary>斗魂竞技场小队名次，0 和未提供均无效。</summary>
    public int? Placement { get; set; }
    /// <summary>对地图目标的伤害。缺失与明确返回零分开保存。</summary>
    public int? DamageDealtToObjectives { get; set; }
    public List<int> AugmentIds { get; set; } = new();
    public List<int> RuneIds { get; set; } = new();

    internal void SetContributionStats(int? damageTaken, int? heal, int? control, int? gold, int? objectiveDamage,
        int? subteamPlacement, int? placement)
    {
        HasDamageTakenResult = damageTaken >= 0;
        HasHealResult = heal >= 0;
        HasControlResult = control >= 0;
        HasGoldResult = gold >= 0;
        totalDamageTaken = HasDamageTakenResult ? damageTaken.GetValueOrDefault() : 0;
        totalHeal = HasHealResult ? heal.GetValueOrDefault() : 0;
        totalTimeCrowdControlDealt = HasControlResult ? control.GetValueOrDefault() : 0;
        goldEarned = HasGoldResult ? gold.GetValueOrDefault() : 0;
        DamageDealtToObjectives = objectiveDamage >= 0 ? objectiveDamage : null;
        Placement = subteamPlacement > 0 ? subteamPlacement : placement > 0 ? placement : null;
    }
}

/// <summary>战绩读模型的业务计算与模式名称规则。</summary>
public static class MatchDetailExtensions
{
    /// <summary>判断对局中是否存在强化选择数据。</summary>
    public static bool HasAugments(this MatchDetail game) =>
        game.participants.Any(p => p.stats?.AugmentIds.Count > 0);

    /// <summary>结合队列、模式和强化数据识别海克斯大乱斗。</summary>
    public static bool IsAugmentAram(this MatchDetail game) =>
        (game.queueId is "2400" or "3270" || game._queueId is "2400" or "3270") ||
        (game.HasAugments() &&
        (string.Equals(game.gameMode, "ARAM", StringComparison.OrdinalIgnoreCase) ||
         game.gameMode.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase) ||
         LolGameModeNames.GetModeText(string.IsNullOrWhiteSpace(game.queueId) ? game._queueId : game.queueId, game.gameMode).Contains("大乱斗", StringComparison.Ordinal)));

    /// <summary>返回指定队伍按禁用顺序排列的英雄标识。</summary>
    public static IReadOnlyList<int> GetBannedChampionIds(this MatchDetail game, int teamId) =>
        game.teams.FirstOrDefault(team => team.TeamId == teamId)?.BannedChampionIds ?? [];

    /// <summary>按 PUUID 查找对局中的玩家身份。</summary>
    public static MatchPlayer? GetPlayerIdentity(this MatchDetail game, string? puuid) =>
        string.IsNullOrWhiteSpace(puuid)
            ? null
            : game.participantIdentities.FirstOrDefault(item => item.player?.puuid == puuid)?.player;

    /// <summary>根据玩家身份找到对应的参赛者统计。</summary>
    public static MatchParticipant? GetParticipant(this MatchDetail game, string? puuid)
    {
        if (string.IsNullOrWhiteSpace(puuid)) return null;
        int? participantId = game.participantIdentities
            .FirstOrDefault(item => item.player?.puuid == puuid)?.participantId;
        return participantId is null
            ? null
            : game.participants.FirstOrDefault(item => item.participantId == participantId.Value);
    }

    /// <summary>判断当前参赛者是否获胜。</summary>
    public static bool IsWin(this MatchParticipant? participant) => participant?.stats?.Win == true;

    /// <summary>将击杀、死亡和助攻格式化为 KDA 文本。</summary>
    public static string GetKdaText(this MatchParticipant? participant) => participant?.stats is { } stats
        ? $"{stats.kills}/{stats.deaths}/{stats.assists}"
        : "0/0/0";

    /// <summary>计算玩家的 KDA 比值，并处理零死亡情况。</summary>
    public static double GetKdaRatio(this MatchParticipant? participant)
    {
        if (participant?.stats is not { } stats) return 0;
        return stats.deaths > 0
            ? Math.Round((double)(stats.kills + stats.assists) / stats.deaths, 2)
            : stats.kills + stats.assists;
    }

    /// <summary>将对局持续秒数格式化为分钟和秒。</summary>
    public static string GetDurationText(this MatchDetail? game)
    {
        int seconds = Math.Max(0, game?.gameDuration ?? 0);
        return $"{seconds / 60}:{seconds % 60:D2}";
    }

    /// <summary>对局记录只显示玩法模式名称，不使用地图名作为模式名。</summary>
    public static string GetModeText(this MatchDetail? game) =>
        game == null ? "未知模式" : game.IsAugmentAram()
            ? "海克斯大乱斗"
            : LolGameModeNames.GetModeText(string.IsNullOrWhiteSpace(game.queueId) ? game._queueId : game.queueId, game.gameMode);
}

/// <summary>
/// 队列与玩法模式到展示名称的唯一映射：战绩列表摘要与对局详情共用同一套名称，
/// 避免同一队列在不同页面各自维护成不同叫法。
/// </summary>
public static class LolGameModeNames
{
    /// <summary>将队列和游戏模式统一转换为玩法名称。</summary>
    public static string GetModeText(string? queueId, string? gameMode)
    {
        string queue = (queueId ?? "").Trim();
        if ((gameMode ?? "").Trim().StartsWith("KIWI", StringComparison.OrdinalIgnoreCase))
            return "海克斯大乱斗";
        if (int.TryParse(queue, out int id))
        {
            string? name = id switch
            {
                0 => "自定义对局",
                2 or 14 or 400 => "峡谷匹配",
                4 or 6 or 41 or 42 or 410 or 420 => "峡谷单双排",
                7 or 31 or 32 or 33 or 52 or 53 or 61 or 68 or 83 or 830 or 840 or 850 => "人机对战",
                65 or 67 or 450 => "深渊大乱斗",
                2400 or 3270 => "海克斯大乱斗",
                70 or 1020 => "克隆大作战",
                76 or 900 or 1900 => "无限火力",
                1300 => "极限闪击",
                1400 => "终极魔典",
                1700 or 1710 or 1810 or 1820 or 1830 or 1840 => "斗魂竞技场",
                430 => "峡谷匹配（盲选）",
                440 => "峡谷灵活组排",
                490 => "峡谷快速游戏",
                3110 => "自定义峡谷",
                3140 => "训练营",
                _ => null
            };
            if (!string.IsNullOrEmpty(name)) return name;
        }

        return (gameMode ?? "").Trim().ToUpperInvariant() switch
        {
            "CLASSIC" => "峡谷对局",
            "ARAM" => "深渊大乱斗",
            string kiwi when kiwi.StartsWith("KIWI", StringComparison.Ordinal) => "海克斯大乱斗",
            "CHERRY" => "斗魂竞技场",
            "URF" => "无限火力",
            "NEXUS_BLITZ" => "极限闪击",
            "ULTBOOK" => "终极魔典",
            "TFT" => "云顶之弈",
            "PRACTICETOOL" or "PRACTICE_TOOL" => "训练营",
            _ when !string.IsNullOrEmpty(queue) => $"队列 {queue}",
            _ => "其他模式"
        };
    }
}
