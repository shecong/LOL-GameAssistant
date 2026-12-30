using LOL_GameAssistant.Entity;
using System.Collections.Concurrent;

namespace LOL_GameAssistant.LoLApi
{
    /// <summary>
    /// 开黑（预组队）检测器：
    /// 通过每位玩家最近 20 场对局的战绩摘要，统计“与当前对局其他玩家同队”的次数，
    /// 整组共同同队 ≥ 2 次时标记为疑似开黑，不作本局组队断言。
    /// 算法参考社区项目（rank-analysis / Yuumi）的做法，无需拉取对局详情。
    /// </summary>
    public static class PremadeDetector
    {
        /// <summary>最近战绩拉取场数（足够覆盖近几天的开黑记录）。</summary>
        private const int HistoryCount = 20;

        /// <summary>判定为开黑的“同队场次”阈值。</summary>
        private const int SameTeamThreshold = 2;

        /// <summary>单玩家战绩摘要缓存（5 分钟），避免自动刷新时重复请求。</summary>
        private static readonly ConcurrentDictionary<string, (DateTime Time, GameHeadModel.MatchHistoryResponse? Data)>
            HistoryCache = new();

        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

        /// <summary>
        /// 开黑小组信息。
        /// </summary>
        public class PremadeGroupInfo
        {
            /// <summary>组编号（从 1 开始，仅用于展示区分）。</summary>
            public int Index { get; set; }

            /// <summary>组内玩家 puuid。</summary>
            public List<string> Puuids { get; set; } = new();

            /// <summary>组内玩家名称。</summary>
            public List<string> Names { get; set; } = new();

            /// <summary>所在队伍（0=蓝方，1=红方）。</summary>
            public int TeamIndex { get; set; }

            // 与分组条件共用整组同队判据，同一局多份摘要只保留一条。
            internal IReadOnlyList<(long GameId, int TeamId)> SharedGames { get; init; } = [];
        }

        /// <summary>
        /// 开黑检测结果。
        /// </summary>
        public class PremadeResult
        {
            /// <summary>全部开黑小组（按队伍分组排序）。</summary>
            public List<PremadeGroupInfo> Groups { get; set; } = new();

            /// <summary>puuid → 开黑小组（不在任何小组的玩家无记录）。</summary>
            public Dictionary<string, PremadeGroupInfo> GroupByPuuid { get; set; } = new();
        }

        /// <summary>
        /// 检测两支队伍的玩家开黑情况。
        /// </summary>
        /// <param name="team1">蓝方玩家 (puuid, 名称)。</param>
        /// <param name="team2">红方玩家 (puuid, 名称)。</param>
        public static async Task<PremadeResult> DetectAsync(
            List<(string Puuid, string Name)> team1,
            List<(string Puuid, string Name)> team2)
        {
            var histories = await FetchHistoriesAsync(
                team1.Concat(team2)
                    .Where(p => !string.IsNullOrEmpty(p.Puuid))
                    .DistinctBy(p => p.Puuid)
                    .Select(p => p.Puuid)
                    .ToList()).ConfigureAwait(false);
            return DetectCore(team1, team2, histories);
        }

        /// <summary>
        /// 纯算法入口：给定两支队伍与每人战绩摘要，计算开黑小组（便于单元验证）。
        /// </summary>
        public static PremadeResult DetectCore(
            List<(string Puuid, string Name)> team1,
            List<(string Puuid, string Name)> team2,
            IEnumerable<(string Puuid, GameHeadModel.MatchHistoryResponse? Data)> histories)
        {
            var result = new PremadeResult();
            var allPlayers = team1.Concat(team2)
                .Where(p => !string.IsNullOrEmpty(p.Puuid))
                .DistinctBy(p => p.Puuid)
                .ToList();
            if (allPlayers.Count < 2) return result;

            // puuid → 当前队伍索引（0=蓝方，1=红方）
            var teamOf = new Dictionary<string, int>();
            foreach (var p in team1.Where(p => !string.IsNullOrEmpty(p.Puuid)))
                teamOf[p.Puuid] = 0;
            foreach (var p in team2.Where(p => !string.IsNullOrEmpty(p.Puuid)))
                teamOf[p.Puuid] = 1;

            // 先把每个战绩摘要中可见的当前玩家合并到对应对局。
            // 同一局会出现在多名玩家的战绩里，而不同摘要返回的身份信息并不总是完整：
            // 不能在读到第一份摘要后就跳过该局，否则会漏掉另一组双排（例如 2+2）。
            var summaries = histories.SelectMany(history => (history.Data?.Games?.Games ?? [])
                .Where(game => game is { GameId: > 0 })
                .Select(game => (history.Puuid, Game: game, Platform: string.IsNullOrWhiteSpace(game.PlatformId)
                    ? history.Data?.PlatformId : game.PlatformId)));
            var playersByGame = new Dictionary<long, Dictionary<string, int>>();
            foreach (var records in summaries.GroupBy(row => row.Game.GameId))
            {
                // 斗魂竞技场等模式的 teamId 不能确认玩家处于同一小队。
                if (records.Any(row => Domain.Matches.SharedMatch.HasSeparateSquads(row.Game.QueueId, row.Game.GameMode))) continue;
                // 旧摘要可能缺少平台。只有实际出现跨区同号冲突时才放弃该局，避免串用同队关系和胜负。
                if (records.Select(row => row.Platform?.Trim()).Where(id => !string.IsNullOrEmpty(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()) continue;

                // 同一玩家若在不同摘要中分属两队，不能由返回顺序决定队伍。
                var playersInGame = records.SelectMany(row => ReadTeams(row.Puuid, row.Game))
                    .Where(player => teamOf.ContainsKey(player.Puuid))
                    .GroupBy(player => player.Puuid)
                    .Where(player => player.All(p => p.TeamId == player.First().TeamId))
                    .ToDictionary(player => player.Key, player => player.First().TeamId);
                if (playersInGame.Count >= 2) playersByGame.Add(records.Key, playersInGame);
            }

            static bool Together(List<string> group, Dictionary<string, int> game) =>
                game.TryGetValue(group[0], out int side) &&
                group.All(puuid => game.TryGetValue(puuid, out int team) && team == side);

            // 选取共同同队次数达标的完整小组，不能用关系链传递合并成三排或四排。
            var candidateGroups = new List<List<string>>();
            foreach (int side in new[] { 0, 1 })
            {
                string[] members = allPlayers.Where(player => teamOf[player.Puuid] == side)
                    .Select(player => player.Puuid).OrderBy(puuid => puuid, StringComparer.Ordinal).ToArray();
                if (members.Length > 10) continue;
                var remaining = members.ToHashSet(StringComparer.Ordinal);
                while (remaining.Count >= 2)
                {
                    List<string>? best = Enumerable.Range(1, (1 << members.Length) - 1)
                        .Select(mask => members.Where((_, index) => (mask & (1 << index)) != 0).ToList())
                        .Where(group => group.Count >= 2 && group.All(remaining.Contains))
                        .Where(group => playersByGame.Values.Count(game => Together(group, game)) >= SameTeamThreshold)
                        .OrderByDescending(group => group.Count)
                        .ThenBy(group => string.Join(",", group), StringComparer.Ordinal).FirstOrDefault();
                    if (best == null) break;
                    candidateGroups.Add(best);
                    foreach (string puuid in best) remaining.Remove(puuid);
                }
            }

            int groupIndex = 0;
            foreach (var list in candidateGroups
                         .Where(g => g.Count >= 2)
                         .OrderBy(g => teamOf[g[0]])
                         .ThenBy(g => g[0], StringComparer.Ordinal))
            {
                var names = list
                    .Select(p => allPlayers.First(x => x.Puuid == p).Name)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToList();
                var info = new PremadeGroupInfo
                {
                    Index = ++groupIndex,
                    Puuids = list,
                    Names = names,
                    TeamIndex = teamOf[list[0]],
                    SharedGames = playersByGame.Where(pair => Together(list, pair.Value))
                        .Select(pair => (pair.Key, pair.Value[list[0]])).ToArray()
                };
                result.Groups.Add(info);
                foreach (var puuid in list)
                    result.GroupByPuuid[puuid] = info;
            }

            return result;
        }

        private static IEnumerable<(string Puuid, int TeamId)> ReadTeams(string owner, GameHeadModel.GameInfo game)
        {
            if (game.Participants == null || game.ParticipantIdentities == null) yield break;

            // 部分旧客户端的单人摘要两侧均无编号，此时仅允许显式身份与查询本人一致。
            if (!string.IsNullOrWhiteSpace(owner) && game.Participants is [{ ParticipantId: 0, TeamId: > 0 } solo] &&
                game.ParticipantIdentities is [{ ParticipantId: 0 } identity] && identity.Player?.Puuid == owner)
            {
                yield return (owner, solo.TeamId);
                yield break;
            }

            // 编号仅在单份摘要内有效。缺失或重复的槽位不能牵连该局其他可核实的参赛者。
            var identities = game.ParticipantIdentities.Where(i => i is { ParticipantId: > 0 })
                .ToLookup(i => i.ParticipantId);
            foreach (var slot in game.Participants.Where(p => p is { ParticipantId: > 0 }).GroupBy(p => p.ParticipantId))
            {
                if (slot.Count() != 1 || identities[slot.Key].Count() != 1) continue;
                string? puuid = identities[slot.Key].Single().Player?.Puuid;
                int teamId = slot.Single().TeamId;
                if (!string.IsNullOrWhiteSpace(puuid) && teamId > 0) yield return (puuid, teamId);
            }
        }

        /// <summary>
        /// 并发获取多玩家战绩摘要（带 5 分钟缓存与并发限制）。
        /// </summary>
        private static async Task<(string Puuid, GameHeadModel.MatchHistoryResponse? Data)[]> FetchHistoriesAsync(
            List<string> puuids)
        {
            using var gate = new SemaphoreSlim(6, 6);
            var tasks = puuids.Select(async puuid =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (HistoryCache.TryGetValue(puuid, out var cached) &&
                        DateTime.Now - cached.Time < CacheTtl)
                    {
                        return (puuid, cached.Data);
                    }

                    var data = await Game_Api.GetUserGame(puuid, "0", (HistoryCount - 1).ToString()).ConfigureAwait(false);
                    HistoryCache[puuid] = (DateTime.Now, data);
                    return (puuid, data);
                }
                catch
                {
                    return (puuid, (GameHeadModel.MatchHistoryResponse?)null);
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            return await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }
}
