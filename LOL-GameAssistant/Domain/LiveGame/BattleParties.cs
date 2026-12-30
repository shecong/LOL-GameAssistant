using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;

namespace LOL_GameAssistant.Domain.LiveGame;

internal sealed record BattleParty(string Label, int TeamIndex, string[] Puuids,
    bool IsInferred, int Together, int SampleSize);

/// <summary>仅使用本局房间号和面板已有的战绩摘要。未识别的玩家保持未知。</summary>
internal sealed record BattleParties(BattleParty[] Groups)
{
    internal BattleParty? Find(string? puuid) => string.IsNullOrWhiteSpace(puuid)
        ? null : Groups.FirstOrDefault(g => g.Puuids.Contains(puuid));

    internal static BattleParties Build(ActiveGameSnapshot session,
        Func<GameTeamMember, IReadOnlyList<BattleEncounterGame>?> history, DateTimeOffset now)
    {
        var mode = session.GameMode?.Trim();
        if (session.QueueId is 3110 or 3140 || SharedMatch.HasSeparateSquads(session.QueueId, mode) ||
            string.Equals(mode, "ARENA", StringComparison.OrdinalIgnoreCase)) return new([]);

        // 同一 GUID 的大小写、括号差异不代表多个账号。非 GUID 的 PUUID 保持区分大小写。
        var duplicate = session.TeamOne.Concat(session.TeamTwo).GroupBy(p => IdentityKey(p.Puuid))
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        var parties = new List<BattleParty>();
        AddSide(session.TeamOne, session.TeamTwo, 0);
        AddSide(session.TeamTwo, session.TeamOne, 1);

        // 先分配已确认的标识，玩家资料异步到达、分路排序均不改变已确认组的字母。
        return new(parties.OrderBy(g => g.IsInferred).ThenBy(g => g.TeamIndex)
            .ThenBy(g => g.Puuids[0], StringComparer.Ordinal)
            .Select((g, i) => g with { Label = ((char)('A' + i)).ToString() }).ToArray());

        void AddSide(IReadOnlyList<GameTeamMember> team, IReadOnlyList<GameTeamMember> opponents, int side)
        {
            var members = team.Where(p => !p.IsBot && KnownToken(p.Puuid) && !duplicate.Contains(p))
                .OrderBy(p => p.Puuid, StringComparer.Ordinal).ToArray();
            if (members.Length < 2) return;

            // 部分客户端只回传一方或一部分人的房间号。有明确字段的一侧不再用推测补人。
            var identified = team.Where(m => PartyKey(m) != null).ToArray();
            if (identified.Length != 0)
            {
                foreach (var group in identified.GroupBy(PartyKey))
                {
                    // 两边共用的标识可能只是房间占位符，不能断言同队。也不将损坏的小组截短为双排。
                    if (opponents.Any(p => string.Equals(PartyKey(p), group.Key, StringComparison.OrdinalIgnoreCase)) ||
                        !PossibleSize(session.QueueId, group.Count()) || !group.All(members.Contains)) continue;
                    var ids = group.Select(m => m.Puuid).Order(StringComparer.Ordinal).ToArray();
                    parties.Add(new("", side, ids, false, 0, 0));
                }
                return;
            }

            if (members.Length > 6 || Queue(session.QueueId, session.GameMode) == 0) return;
            var candidates = Infer(session, side, members, history, now);
            // 只有全组共享的对局才支撑多人组。两组部分重叠时放弃有歧义的归属。
            var maximal = candidates.Where(g => !candidates.Any(h =>
                h.Puuids.Length > g.Puuids.Length && g.Puuids.All(h.Puuids.Contains))).ToArray();
            foreach (var g in maximal)
                if (PossibleSize(session.QueueId, g.Puuids.Length) &&
                    !maximal.Any(h => h != g && h.Puuids.Any(g.Puuids.Contains))) parties.Add(g);
        }
    }

    internal static string? PartyKey(GameTeamMember member)
    {
        string? value = member.PartyId?.Trim();
        if (!CurrentPartyDetector.IsValidPartyId(value) || !KnownToken(value)) return null;
        return IdentityKey(value);
    }

    internal static string? IdentityKey(string? value) =>
        Guid.TryParse(value, out var id) ? id.ToString("N") : value?.Trim();

    private static bool KnownToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var id = value.Trim();
        if (Guid.TryParse(id, out var guid)) return guid != Guid.Empty;
        return id.ToUpperInvariant() is not ("-1" or "NULL" or "NONE" or "UNKNOWN" or "UNDEFINED" or
            "FALSE" or "TRUE" or "N/A") && id.Any(c => c != '0' && char.IsLetterOrDigit(c));
    }

    private static bool PossibleSize(int queue, int size) => queue switch
    {
        4 or 6 or 41 or 42 or 410 or 420 => size == 2,
        440 => size is 2 or 3 or 5,
        _ => size is >= 2 and <= 6
    };

    // 旧客户端将海克斯大乱斗记为 450 + KIWI，不能与普通大乱斗合并。
    internal static int Queue(int id, string? mode)
    {
        string key = mode?.Trim().ToUpperInvariant() ?? "";
        if (id is 2400 or 3270 && (key is "" or "ARAM" || key.StartsWith("KIWI", StringComparison.Ordinal))) return 2400;
        if (id is 65 or 67 or 450)
        {
            if (key.StartsWith("KIWI", StringComparison.Ordinal)) return 2400;
            return key is "" or "ARAM" ? 450 : 0;
        }
        return id is 2 or 4 or 6 or 14 or 41 or 42 or 400 or 410 or 420 or 430 or 440 or 490 &&
            key is "" or "CLASSIC" ? id : 0;
    }

    private static List<BattleParty> Infer(ActiveGameSnapshot session, int side, GameTeamMember[] members,
        Func<GameTeamMember, IReadOnlyList<BattleEncounterGame>?> history, DateTimeOffset now)
    {
        int queue = Queue(session.QueueId, session.GameMode);
        bool aram = queue is 450 or 2400;
        int minimum = aram ? 4 : 3;
        long end = now.ToUnixTimeMilliseconds(), start = end - 30L * 86_400_000;
        var windows = members.Select(m => (history(m) ?? [])
            .Where(g => g.GameId > 0 && g.GameId != session.GameId && g.Created >= start && g.Created <= end &&
                Queue(g.Queue, g.Mode) == queue)
            .GroupBy(g => g.GameId).Where(g => g.Distinct().Take(2).Count() == 1)
            .Select(g => g.First()).OrderByDescending(g => g.Created).ThenByDescending(g => g.GameId)
            .Take(20).ToDictionary(g => g.GameId)).ToArray();
        if (windows.Count(w => w.Count >= minimum) < 2) return [];
        var found = new List<BattleParty>();
        var pairs = new HashSet<(int Mask, string Platform)>();
        // 同一侧最多 6 人，枚举至多 63 个子集。逐组、逐局核对，不拼接两两相识的玩家。
        for (int mask = 1; mask < 1 << members.Length; mask++)
        {
            if ((mask & (mask - 1)) == 0) continue;
            int[] slots = Enumerable.Range(0, members.Length).Where(i => (mask & (1 << i)) != 0).ToArray();
            if (slots.Any(i => windows[i].Count < minimum)) continue;
            int sample = slots.Max(i => windows[i].Count);
            var evidence = new Dictionary<string, (int Together, int Met)>(StringComparer.OrdinalIgnoreCase);
            foreach (var match in windows[slots[0]].Values)
            {
                if (!KnownToken(match.Platform) || match.Owner.Team is not (100 or 200)) continue;
                bool complete = true, same = true;
                bool? won = match.Owner.Won;
                long created = match.Created;
                for (int i = 1; i < slots.Length; i++)
                {
                    if (!windows[slots[i]].TryGetValue(match.GameId, out var other) ||
                        !string.Equals(other.Platform?.Trim(), match.Platform.Trim(), StringComparison.OrdinalIgnoreCase) ||
                        !SameStart(other.Created, created) || other.Owner.Team is not (100 or 200))
                    {
                        complete = false;
                        break;
                    }
                    if (other.Owner.Team != match.Owner.Team || won.HasValue && other.Owner.Won.HasValue && other.Owner.Won != won)
                        same = false;
                    // 首人只提供整秒时，后续所有毫秒精度的摘要之间仍需一致。
                    if (created % 1000 == 0) created = other.Created;
                    won ??= other.Owner.Won;
                }
                if (!complete) continue;
                var platform = match.Platform.Trim();
                var (hits, encounters) = evidence.GetValueOrDefault(platform);
                evidence[platform] = (same ? hits + 1 : hits, encounters + 1);
            }
            // 不叠加跨区同队次数。使用组内最大窗口作分母，防止某人只返回少量记录时夸大比例。
            int best = 0;
            foreach (var (server, (together, met)) in evidence)
            {
                if (together < minimum || together * 100 < sample * (aram ? 40 : 25) || together * 4 < met * 3)
                    continue;
                string platform = server.ToUpperInvariant();
                if (slots.Length == 2) pairs.Add((mask, platform));
                // 子集的掩码一定更小，已先完成计算。多人同框不能掩盖组内两人经常互为对手的证据。
                else if (slots.Any(a => slots.Any(b => b > a && !pairs.Contains(((1 << a) | (1 << b), platform)))))
                    continue;
                best = Math.Max(best, together);
            }
            if (best > 0)
                found.Add(new("", side, slots.Select(i => members[i].Puuid).ToArray(), true, best, sample));
        }
        return found;
    }

    // 旧摘要可能仅以整秒返回开局时间；两边均有毫秒时仍要求精确一致。
    internal static bool SameStart(long a, long b) =>
        a == b || a / 1000 == b / 1000 && (a % 1000 == 0 || b % 1000 == 0);
}
