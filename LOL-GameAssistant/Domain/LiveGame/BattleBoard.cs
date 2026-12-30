using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.LiveGame;

/// <summary>只为本帧已经成功匹配到的实时玩家计算队伍数据。缺一个字段只影响该列。</summary>
internal sealed record BattleBoardRow(GameTeamMember Member, BattleOverlayPlayer? Player,
    LiveScoreboardPlayer? Live, bool Self, string Lane)
{
    internal double? Participation(long? teamKills)
    {
        if (teamKills is not > 0 || Live is not { Kills: >= 0, Assists: >= 0 }) return null;
        long involved = (long)Live.Kills.Value + Live.Assists.Value;
        return involved <= teamKills ? involved * 100d / teamKills : null;
    }
}

internal sealed record BattleBoardTeam(BattleBoardRow[] Rows, long? Kills, long? Cs, double? Vision, int? Alive)
{
    internal bool HasSelf => Rows.Any(row => row.Self);
}

internal sealed record BattleBoard(BattleBoardTeam Blue, BattleBoardTeam Red, bool Aligned, bool SeparateSquads)
{
    private static readonly string[] Lanes = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"];

    internal static bool IsRift(ActiveGameSnapshot session) =>
        session.QueueId is 2 or 4 or 6 or 14 or 41 or 42 or 400 or 410 or 420 or 430 or 440 or 490 or 3110 &&
        (string.IsNullOrWhiteSpace(session.GameMode) || string.Equals(session.GameMode.Trim(), "CLASSIC", StringComparison.OrdinalIgnoreCase));

    internal static bool NeedsSupplement(ActiveGameSnapshot session) =>
        session.TeamOne.Concat(session.TeamTwo).Any(m => !m.IsBot &&
            (BattleParties.PartyKey(m) == null || IsRift(session) &&
                MatchParticipant.ResolvePosition(m.Position, null, null, null, null, null).Length == 0));

    // 只补同一局、同一边、同一个账号的缺项。旧客户端偶尔在完整阵容之后返回空房间号或匿名成员。
    internal static ActiveGameSnapshot Supplement(ActiveGameSnapshot current, ActiveGameSnapshot? next)
    {
        if (next == null) return current;
        if (current.GameId != next.GameId) return next.GameId > 0 ? next : current;
        if (next.QueueId > 0 && current.QueueId != next.QueueId ||
            !string.IsNullOrWhiteSpace(next.GameMode) &&
            !string.Equals(current.GameMode.Trim(), next.GameMode.Trim(), StringComparison.OrdinalIgnoreCase)) return next;
        var first = Merge(current.TeamOne, next.TeamOne);
        var second = Merge(current.TeamTwo, next.TeamTwo);
        if (ReferenceEquals(first, current.TeamOne) && ReferenceEquals(second, current.TeamTwo)) return current;
        return new()
        {
            GameId = current.GameId, QueueId = current.QueueId, GameMode = current.GameMode, Phase = current.Phase,
            ExpectedPlayersPerTeam = current.ExpectedPlayersPerTeam, TeamOne = first, TeamTwo = second
        };

        static IReadOnlyList<GameTeamMember> Merge(IReadOnlyList<GameTeamMember> previous, IReadOnlyList<GameTeamMember> updated)
        {
            if (previous.Count != updated.Count ||
                !previous.Select(m => (m.Puuid, m.ChampionId, m.IsBot)).ToHashSet()
                    .SetEquals(updated.Select(m => (m.Puuid, m.ChampionId, m.IsBot)))) return previous;
            // 同侧有玩家换了房间号时，不能将旧房间号补给本次缺失的玩家，避免拼出从未同时出现的小队。
            bool roomsChanged = previous.Any(before => BattleParties.PartyKey(before) is string oldRoom &&
                updated.Any(after => after.Puuid == before.Puuid &&
                    BattleParties.PartyKey(after) is string newRoom && oldRoom != newRoom));
            GameTeamMember[]? result = null;
            for (int i = 0; i < previous.Count; i++)
            {
                var before = previous[i];
                if (before.IsBot || string.IsNullOrWhiteSpace(before.Puuid) ||
                    updated.Count(m => m.Puuid == before.Puuid) != 1) continue;
                var after = updated.First(m => m.Puuid == before.Puuid);
                string party = BattleParties.PartyKey(after) != null ? after.PartyId : roomsChanged ? "" : before.PartyId;
                string lane = MatchParticipant.ResolvePosition(after.Position, null, null, null, null, null);
                if (lane.Length == 0) lane = before.Position;
                if (party == before.PartyId && lane == before.Position) continue;
                result ??= previous.ToArray();
                result[i] = new()
                {
                    Puuid = before.Puuid, ChampionId = before.ChampionId, SummonerName = before.SummonerName,
                    IsBot = before.IsBot, TeamParticipantId = before.TeamParticipantId,
                    SecondaryPosition = before.SecondaryPosition, Position = lane, PartyId = party
                };
            }
            return result ?? previous;
        }
    }

    internal static BattleBoard Build(ActiveGameSnapshot session, IReadOnlyList<LiveScoreboardPlayer>? scores,
        string? account, Func<GameTeamMember, BattleOverlayPlayer?> lookup)
    {
        bool squads = SharedMatch.HasSeparateSquads(session.QueueId, session.GameMode) ||
            string.Equals(session.GameMode, "ARENA", StringComparison.OrdinalIgnoreCase);
        bool rift = IsRift(session);
        bool knownSelf = !string.IsNullOrWhiteSpace(account) &&
            session.TeamOne.Concat(session.TeamTwo).Count(m => m.Puuid == account) == 1;
        var blue = Team(session.TeamOne, "ORDER");
        var red = Team(session.TeamTwo, "CHAOS");

        // 仅当两队五个位置都唯一时才改变客户端的行序。未分配、补位、重复分路都保留原序。
        bool aligned = rift && (session.ExpectedPlayersPerTeam <= 0 || session.ExpectedPlayersPerTeam == Lanes.Length) &&
            CompletePositions(blue) && CompletePositions(red);
        if (aligned)
        {
            Sort(blue.Rows);
            Sort(red.Rows);
        }
        return new(blue, red, aligned, squads);

        static bool CompletePositions(BattleBoardTeam team) =>
            team.Rows.Length == Lanes.Length && Lanes.All(lane => team.Rows.Any(row => row.Lane == lane));
        static void Sort(BattleBoardRow[] rows) => Array.Sort(rows,
            (a, b) => Array.IndexOf(Lanes, a.Lane).CompareTo(Array.IndexOf(Lanes, b.Lane)));

        BattleBoardTeam Team(IReadOnlyList<GameTeamMember> members, string side)
        {
            var rows = new BattleBoardRow[members.Count];
            for (int i = 0; i < members.Count; ++i)
            {
                var m = members[i];
                var player = lookup(m);
                string name = m.SummonerName ?? "";
                var live = BattleScoreboardMatcher.Find(scores, player?.Name ?? name, name, side);
                rows[i] = new(m, player, live, knownSelf && m.Puuid == account && !m.IsBot, "");
            }
            // 两个旧名称可能指向同一个实时槽位。两行都留空，不能将同一人的击杀计入两遍。
            var conflicts = rows.Where(row => row.Live != null).GroupBy(row => row.Live!, ReferenceEqualityComparer.Instance)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < rows.Length; ++i)
            {
                var row = rows[i];
                var live = row.Live != null && conflicts.Contains(row.Live) ? null : row.Live;
                string lane = "";
                if (rift)
                {
                    string selected = MatchParticipant.ResolvePosition(row.Member.Position, null, null, null, null, null);
                    string reported = MatchParticipant.ResolvePosition(live?.Position, null, null, null, null, null);
                    // 选人位置与实时位置有冲突时，不能仅凭其中一个重新排列双方。
                    lane = selected.Length == 0 ? reported : reported.Length == 0 || reported == selected ? selected : "";
                }
                rows[i] = row with { Live = live, Lane = lane };
            }

            // 旧接口没有预计人数时，仅认完整的标准五人队。斗魂竞技场的大队编号不能代表同一小队。
            int expected = session.ExpectedPlayersPerTeam > 0 ? session.ExpectedPlayersPerTeam : 5;
            if (squads || rows.Length != expected || scores?.Count(p => p.Team == side) != expected ||
                rows.Any(row => row.Live == null)) return new(rows, null, null, null, null);
            var liveRows = rows.Select(row => row.Live!).ToArray();
            return new(rows,
                liveRows.All(p => p.Kills >= 0) ? liveRows.Sum(p => (long)p.Kills!.Value) : null,
                liveRows.All(p => p.CreepScore >= 0) ? liveRows.Sum(p => (long)p.CreepScore!.Value) : null,
                liveRows.All(p => p.VisionScore is >= 0 and < double.PositiveInfinity) ? liveRows.Sum(p => p.VisionScore!.Value) : null,
                liveRows.All(p => p.IsDead.HasValue) ? liveRows.Count(p => p.IsDead == false) : null);
        }
    }
}
