using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.LiveGame;

/// <summary>按玩家身份关联资料，缺失的英雄与分路可由唯一匹配的实时玩家补充。</summary>
internal sealed record BattleBoardRow(GameTeamMember Member, BattleOverlayPlayer? Player,
    LiveScoreboardPlayer? Live, bool Self, string Lane);

internal sealed record BattleBoardTeam(BattleBoardRow[] Rows)
{
    internal bool HasSelf => Rows.Any(row => row.Self);
}

internal sealed record BattleBoard(BattleBoardTeam Blue, BattleBoardTeam Red, bool Aligned, bool SeparateSquads)
{
    private static readonly string[] Lanes = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"];

    internal static bool IsRift(ActiveGameSnapshot session) =>
        session.QueueId is 2 or 4 or 6 or 14 or 41 or 42 or 400 or 410 or 420 or 430 or 440 or 490 or 3110 &&
        (string.IsNullOrWhiteSpace(session.GameMode) || string.Equals(session.GameMode.Trim(), "CLASSIC", StringComparison.OrdinalIgnoreCase));

    internal static bool NeedsSupplement(ActiveGameSnapshot session)
    {
        bool rift = IsRift(session);
        // 名单刚好够排五路时，即使房间和分路已齐，也要给迟到的队伍人数一次确认机会。
        if (rift && session.ExpectedPlayersPerTeam <= 0 &&
            session.TeamOne.Count == Lanes.Length && session.TeamTwo.Count == Lanes.Length) return true;
        return session.TeamOne.Concat(session.TeamTwo).Any(m => !m.IsBot &&
            (BattleParties.PartyKey(m) == null || rift &&
                MatchParticipant.ResolvePosition(m.Position, null, null, null, null, null).Length == 0));
    }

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
        // 旧客户端可能先返回五人名单，下一次才声明每队六人。此时不能继续按完整五人对位。
        int expected = next.ExpectedPlayersPerTeam > 0 && next.ExpectedPlayersPerTeam >= Math.Max(first.Count, second.Count)
            ? next.ExpectedPlayersPerTeam : current.ExpectedPlayersPerTeam;
        if (expected == current.ExpectedPlayersPerTeam &&
            ReferenceEquals(first, current.TeamOne) && ReferenceEquals(second, current.TeamTwo)) return current;
        return new()
        {
            GameId = current.GameId, QueueId = current.QueueId, GameMode = current.GameMode, Phase = current.Phase,
            ExpectedPlayersPerTeam = expected, TeamOne = first, TeamTwo = second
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
        string? mode = session.GameMode?.Trim();
        bool squads = SharedMatch.HasSeparateSquads(session.QueueId, mode) ||
            string.Equals(mode, "ARENA", StringComparison.OrdinalIgnoreCase);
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
            // 两个旧名称可能指向同一个实时槽位。两行都不使用这个槽位的英雄或分路。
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

            return new(rows);
        }
    }
}
