using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.LiveGame
{
    /// <summary>局内六维条只在收到战绩时计算。各项独立判定样本，缺失不补零，也不反向参与综合评级。</summary>
    internal sealed record BattlePerformance(int? Damage, int? Survival, int? Growth, int? Teamfight,
        int? Objectives, int? Stability)
    {
        internal int? this[int index] => index switch
        {
            0 => Damage, 1 => Survival, 2 => Growth, 3 => Teamfight, 4 => Objectives, 5 => Stability,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };

        internal static BattlePerformance? Calculate(PlayerMatchStatistics stats, string puuid, LivePlayerProfile? profile,
            ProfileSlice? slice = null)
        {
            if (profile is not { IsStale: false, IsReference: false } || string.IsNullOrWhiteSpace(puuid) ||
                stats.Assessment is not { HasEnoughSample: true, UsesAllModes: false, IsReferenceOnly: false }) return null;
            // 重试后可能复用同一份对局列表，但缺页数或最低样本门槛已改变。
            if (slice == null || !ReferenceEquals(slice.Games, profile.Games) ||
                slice.Total != profile.Considered || slice.Unclassified != profile.MissingSummaries ||
                slice.Required < profile.Minimum) slice = profile.Slice();
            if (!slice.CanDescribe) return null;

            // Profile 只含当前模式近 90 天内能核对身份的记录。按对局 ID 关联原摘要，不能按序号拼接。
            var summaries = new Dictionary<long, MatchHistoryGame>(stats.Games.Count);
            foreach (var game in stats.Games)
                if (!summaries.TryAdd(game.GameId, game)) return null;
            var damage = new Samples();
            var survival = new Samples();
            var growth = new Samples();
            var teamfight = new Samples();
            var objectives = new Samples();
            var stability = new Samples();
            foreach (var g in slice.Games)
            {
                if (!g.Kda.HasValue || !g.Won.HasValue || !summaries.TryGetValue(g.Id, out var game) ||
                    g.Created != game.GameCreation || game.VerifiedSummaryParticipant(puuid) is not { } player ||
                    player.stats is not { HasWinResult: true, WasAfk: false } s || !MatchStatisticsCalculator.ValidKda(s)) continue;

                // 同一场里可能有多名被查询的玩家，不能把甲的历史份额与乙的 KDA 混算。
                string role = profile.HasLanes
                    ? MatchParticipant.ResolvePosition(player.Position, null, null, null, null, null) : "";
                if (g.Champion != player.championId || g.Won != s.Win || g.Position != role ||
                    g.Kda != ((double)s.kills + s.assists) / Math.Max(1, s.deaths)) return null;

                var form = CompositeRating.BattleForm(game, player, role);
                stability.Add(form.Performance, g.Created);
                if (profile.IsArena || Benchmarks(profile.HasLanes, role) is not { } target) continue;
                teamfight.Add(form.Participation, g.Created);

                // 参照综合评级的高死亡线，折算为每 30 分钟。到达该线为 40 分，无死亡为 100 分。
                if (game.GameDuration > 0)
                    survival.Add(100 - 60d * s.deaths * 1800 / game.GameDuration / target.Deaths, g.Created);
                damage.Add(ShareScore(g.Damage, target.Damage), g.Created);
                growth.Add(ShareScore(g.Gold, target.Gold), g.Created);
                objectives.Add(ShareScore(g.Objectives, target.Objectives), g.Created);
            }
            int? Score(Samples samples) => samples.Score(slice, profile.RecentCutoff);
            if (stability.Consistency(slice, profile.RecentCutoff) is not int stable) return null;
            return new(Score(damage), Score(survival), Score(growth), Score(teamfight), Score(objectives), stable);
        }

        // 前三列各位置参考份额共 100%。沿用团队贡献的 70 分基准，先逐场封顶，再对有效场次取平均。
        // 峡谷未知分路时也不推测死亡基准。大乱斗按队内均分做参考，没有峡谷资源项。
        private static (int Damage, int Gold, int? Objectives, int Deaths)? Benchmarks(bool lanes, string role) => !lanes
            ? (20, 20, null, 19) : role switch
            {
                "TOP" => (20, 21, 20, 11),
                "JUNGLE" => (18, 20, 30, 9),
                "MIDDLE" => (24, 22, 20, 9),
                "BOTTOM" => (26, 23, 25, 9),
                "UTILITY" => (12, 14, 5, 11),
                _ => null
            };

        private static double? ShareScore(double? share, int? target) =>
            share is >= 0 and <= 100 && target > 0 ? 70 * share / target : null;

        private sealed class Samples
        {
            private readonly HashSet<DateTime> _days = [];
            private int _count;
            private long _latest;
            private double _mean, _sumSquaredDeviations;

            internal void Add(double? value, long created)
            {
                if (value is not double points || !double.IsFinite(points)) return;
                if (_days.Count < LivePlayerProfile.MinimumDays)
                    _days.Add(DateTimeOffset.FromUnixTimeMilliseconds(created).UtcDateTime.Date);
                _latest = Math.Max(_latest, created);
                points = Math.Clamp(points, 0, 100);
                double delta = points - _mean;
                _mean += delta / ++_count;
                _sumSquaredDeviations += delta * (points - _mean);
            }

            private bool Ready(ProfileSlice slice, long recentCutoff) =>
                slice.Supports(_count) && _days.Count >= LivePlayerProfile.MinimumDays && _latest >= recentCutoff;

            internal int? Score(ProfileSlice slice, long recentCutoff) =>
                Ready(slice, recentCutoff) ? (int)Math.Round(_mean) : null;

            // 逐局分为 0～100，窗口内总体标准差最大为 50（0 分和 100 分各占一半）。
            // 标准差每增加 1 分扣 2 分。逐局分相同则稳定为 100，持续低分与持续高分都可以很稳定。
            internal int? Consistency(ProfileSlice slice, long recentCutoff) =>
                Ready(slice, recentCutoff)
                    ? (int)Math.Round(100 - 2 * Math.Sqrt(Math.Max(0, _sumSquaredDeviations / _count))) : null;
        }
    }
}

namespace LOL_GameAssistant.Domain.MatchAnalysis
{
    // 只暴露浮窗需要的两个数。复用原评级中的分路参团目标与单场表现，综合评级保持原口径。
    internal static partial class CompositeRating
    {
        internal static (double? Participation, double Performance) BattleForm(MatchHistoryGame game, MatchParticipant player,
            string role)
        {
            var mode = ProfileMode(game.QueueId, game.GameMode);
            // 旧版可能记录为 ADC、SUPPORT 或小写分路。采用画像已规范化的分路，不能改写共享战绩。
            if (mode is Mode.Ranked or Mode.Flex or Mode.Normal && player.Position != role)
                player = new MatchParticipant
                {
                    participantId = player.participantId, teamId = player.teamId, championId = player.championId,
                    Position = role, stats = player.stats
                };
            var form = AnalyzeGame(game, player, mode);
            return (form.ParticipationScore, form.Form);
        }
    }
}
