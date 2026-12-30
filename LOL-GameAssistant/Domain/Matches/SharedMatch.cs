namespace LOL_GameAssistant.Domain.Matches;

/// <summary>只保留双方可核实的历史数据。缺失的胜负、战绩和阵营不能当成失败、0/0/0 或对手。</summary>
internal sealed record EncounterPlayer(int Champion, int Team, string? Kda, bool? Won)
{
    internal static EncounterPlayer Read(MatchParticipant? player)
    {
        var s = player?.stats;
        return new(player?.championId ?? 0, player?.teamId ?? 0,
            s is { HasKdaResult: true, kills: >= 0, deaths: >= 0, assists: >= 0 }
                ? $"{s.kills}/{s.deaths}/{s.assists}" : null,
            s is { HasWinResult: true } ? s.Win : null);
    }

    internal EncounterPlayer Fill(EncounterPlayer other) => new(
        Champion > 0 ? Champion : other.Champion, Team > 0 ? Team : other.Team,
        Kda ?? other.Kda, Won ?? other.Won);
}

internal sealed record SharedMatch(long GameId, string Platform, long Created, int Queue, string Mode,
    int Duration, EncounterPlayer Me, EncounterPlayer Peer)
{
    // 斗魂竞技场等模式的大队编号不代表真实小队。不能用相同胜负推断同队。
    internal static bool HasSeparateSquads(int queue, string? mode) =>
        queue is 1700 or 1710 or 1810 or 1820 or 1830 or 1840 ||
        string.Equals(mode, "CHERRY", StringComparison.OrdinalIgnoreCase);

    internal bool? Allies => HasSeparateSquads(Queue, Mode) ||
        Me.Team is not (100 or 200) || Peer.Team is not (100 or 200)
        ? null : Me.Team == Peer.Team;

    internal static bool SamePlatform(string? a, string? b) => string.IsNullOrWhiteSpace(a) ||
        string.IsNullOrWhiteSpace(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal SharedMatch Fill(SharedMatch other)
    {
        if (GameId != other.GameId || !SamePlatform(Platform, other.Platform)) return this;
        return this with
        {
            Me = Me.Fill(other.Me), Peer = Peer.Fill(other.Peer),
            Platform = string.IsNullOrWhiteSpace(Platform) ? other.Platform : Platform,
            Queue = Queue > 0 ? Queue : other.Queue,
            Mode = string.IsNullOrWhiteSpace(Mode) ? other.Mode : Mode,
            Duration = Duration > 0 ? Duration : other.Duration,
            Created = Created > 0 ? Created : other.Created
        };
    }

    // 摘要有时只含一名参赛者，不能因为新摘要缺字段而丢失之前从详情核实的数据。
    internal static SharedMatch[] Merge(IEnumerable<SharedMatch> recent, IEnumerable<SharedMatch> stored)
    {
        var games = new Dictionary<long, SharedMatch>();
        foreach (var game in recent.Concat(stored))
        {
            if (game is not { GameId: > 0, Me: not null, Peer: not null }) continue;
            if (games.TryAdd(game.GameId, game)) continue;
            games[game.GameId] = games[game.GameId].Fill(game);
        }
        return games.Values.OrderByDescending(g => g.Created).ToArray();
    }

    internal static SharedMatch[] Compare(string? self, string? peer,
        IReadOnlyDictionary<long, MatchHistoryGame>? own, IReadOnlyList<MatchHistoryGame>? theirs)
    {
        if (own == null || theirs == null || string.IsNullOrWhiteSpace(self) ||
            string.IsNullOrWhiteSpace(peer) || self == peer) return [];
        var matches = new List<SharedMatch>();
        foreach (var game in theirs)
        {
            if (!own.TryGetValue(game.GameId, out var mine) || !SamePlatform(mine.PlatformId, game.PlatformId)) continue;
            // 单人摘要的唯一参赛者只能归属该摘要的查询对象。用另一份补缺时必须显式匹配身份。
            var a = ReadSummary(mine, self, owner: true).Fill(ReadSummary(game, self, owner: false));
            var b = ReadSummary(game, peer, owner: true).Fill(ReadSummary(mine, peer, owner: false));
            matches.Add(new(game.GameId, string.IsNullOrEmpty(game.PlatformId) ? mine.PlatformId : game.PlatformId,
                game.GameCreation > 0 ? game.GameCreation : mine.GameCreation,
                game.QueueId > 0 ? game.QueueId : mine.QueueId,
                string.IsNullOrEmpty(game.GameMode) ? mine.GameMode : game.GameMode,
                game.GameDuration > 0 ? game.GameDuration : mine.GameDuration, a, b));
        }
        return matches.DistinctBy(g => g.GameId).OrderByDescending(g => g.Created).ToArray();
    }

    private static EncounterPlayer ReadSummary(MatchHistoryGame game, string player, bool owner) =>
        EncounterPlayer.Read(game.VerifiedSummaryParticipant(player, owner));

    internal SharedMatch? TryFillDetail(MatchDetail detail, string self, string peer)
    {
        if (self == peer || detail.GameId != GameId || !SamePlatform(detail.PlatformId, Platform)) return null;
        var slots = detail.participantIdentities?.Where(i => i != null).Select(i => (i.participantId, i.player?.Puuid)) ?? [];
        var me = MatchHistoryGameExtensions.VerifiedParticipant(detail.participants, slots, self);
        var other = MatchHistoryGameExtensions.VerifiedParticipant(detail.participants, slots, peer);
        if (me == null || other == null) return null;
        return this with
        {
            Me = Me.Fill(EncounterPlayer.Read(me)),
            Peer = Peer.Fill(EncounterPlayer.Read(other)),
            Duration = Duration > 0 ? Duration : detail.gameDuration
        };
    }
}
