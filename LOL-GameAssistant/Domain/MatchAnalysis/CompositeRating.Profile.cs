using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.MatchAnalysis;

// 只在对局卡片上使用的轻量快照。与历史列表、评分和公告的模型分离。
internal sealed record ProfileGame(long Id, long Created, int Champion, string Position, bool? Won,
    double? Kda, string? Scoreline, int? Placement, double? Participation, double? Damage,
    double? Taken, double? Control, double? Vision, double? Objectives, double? Heal, double? Gold);

internal sealed record LivePlayerProfile(IReadOnlyList<ProfileGame> Games, int Considered, int Minimum,
    bool IsReference, bool IsArena, bool HasLanes, bool IsStale, long RecentCutoff)
{
    internal const int WindowDays = 90;
    internal const int FreshDays = 30;
    internal const int MinimumDays = 3;
    internal const int CoveragePercent = 70;
    internal int MissingSummaries { get; init; }

    internal ProfileSlice Slice(int champion = 0, string position = "")
    {
        if (champion == 0 && position.Length == 0) return new(this, Games, Considered, MissingSummaries);
        var subset = Games.Where(g => (champion == 0 || g.Champion == champion) &&
            (position.Length == 0 || g.Position == position)).ToArray();
        // 未知英雄、分路或身份的记录可能属于当前范围。只用于保守估算覆盖率，不计入出场和胜负。
        int possible = Games.Count(g => (champion == 0 || g.Champion <= 0 || g.Champion == champion) &&
            (position.Length == 0 || g.Position.Length == 0 || g.Position == position));
        int unknown = MissingSummaries + Considered - Games.Count + possible - subset.Length;
        return new(this, subset, subset.Length, unknown);
    }
}

internal enum ProfileLimit { None, Reference, Cached, TooFew, LowCoverage, SinglePeriod, Outdated }

internal enum TeamPattern { VisionControl, Objectives, FrontlineControl, DamageConversion, Healing }
internal sealed record PatternEvidence(TeamPattern Pattern, int Matches, int Available);

internal sealed class ProfileSlice
{
    internal IReadOnlyList<ProfileGame> Games { get; }
    internal int Total { get; }
    internal int Unclassified { get; }
    internal int Paired { get; }
    internal int Days { get; }
    internal ProfileLimit Limit { get; }
    internal bool CanDescribe => Limit == ProfileLimit.None;
    internal int? Trend { get; }
    internal ProfileComparison? Comparison { get; }
    internal int Required { get; }
    internal IReadOnlyList<PatternEvidence> Patterns { get; } = [];

    // 每个维度还需独立满足覆盖条件。没有字段不表示做出了零贡献。
    internal bool Supports(int count) => CanDescribe && count >= Required;

    // 两个比率相减会留下浮点尾差，例如 32.3 - 27.3 略小于 5。只消除尾差，不按显示精度取整。
    internal static bool Reaches(double difference, double threshold) => difference >= threshold - 1e-12;

    internal ProfileSlice(LivePlayerProfile source, IReadOnlyList<ProfileGame> games, int total, int unclassified)
    {
        Games = games;
        Total = total;
        Unclassified = unclassified;
        Required = Math.Max(source.Minimum, (int)Math.Ceiling((total + unclassified) * LivePlayerProfile.CoveragePercent / 100d));
        var paired = games.Where(g => g.Kda.HasValue && g.Won.HasValue).ToArray();
        Paired = paired.Length;
        Days = paired.Select(g => DateTimeOffset.FromUnixTimeMilliseconds(g.Created).UtcDateTime.Date).Distinct().Count();
        Limit = source.IsReference ? ProfileLimit.Reference
            : source.IsStale ? ProfileLimit.Cached
            : Paired < source.Minimum ? ProfileLimit.TooFew
            : Paired < Required ? ProfileLimit.LowCoverage
            : Days < LivePlayerProfile.MinimumDays ? ProfileLimit.SinglePeriod
            : paired[0].Created < source.RecentCutoff ? ProfileLimit.Outdated : ProfileLimit.None;
        if (!CanDescribe || source.IsArena) return;
        Patterns = FindPatterns(source.HasLanes);
        if (Paired < 20) return;

        // 固定两个等长窗口，避免一场极端 KDA 或单一胜负信号导致趋势判断。
        var recent = paired[..10];
        var earlier = paired[10..20];
        static string? MainLane(ProfileGame[] block) => block.Where(g => g.Position.Length != 0)
            .GroupBy(g => g.Position).FirstOrDefault(g => g.Count() >= 6)?.Key;
        if (source.HasLanes && MainLane(recent) != MainLane(earlier)) return;
        Comparison = new(Median(recent.Select(g => g.Kda!.Value)), Median(earlier.Select(g => g.Kda!.Value)),
            recent.Count(g => g.Won == true), earlier.Count(g => g.Won == true));
        Trend = Comparison.Direction;
    }

    // 两个指标必须来自同一场。不能拿不同场次的高均值拼成一个特征。
    private PatternEvidence[] FindPatterns(bool lanes)
    {
        var matches = new List<PatternEvidence>();
        void Check(TeamPattern pattern, Func<ProfileGame, double?> left, Func<ProfileGame, double?> right,
            Func<double, double, bool> qualifies)
        {
            int available = 0, hits = 0;
            foreach (var g in Games)
            {
                if (left(g) is not double a || right(g) is not double b) continue;
                available++;
                if (qualifies(a, b)) hits++;
            }
            if (Supports(available) && hits * 5 >= available * 3)
                matches.Add(new(pattern, hits, available));
        }
        if (lanes)
        {
            Check(TeamPattern.VisionControl, g => g.Vision, g => g.Control, (v, c) => v >= 25 && c >= 25);
            Check(TeamPattern.Objectives, g => g.Objectives, g => g.Participation, (o, k) => o >= 30 && k >= 60);
        }
        Check(TeamPattern.FrontlineControl, g => g.Taken, g => g.Control, (t, c) => t >= 25 && c >= 25);
        Check(TeamPattern.DamageConversion, g => g.Damage, g => g.Gold, (d, g) => d >= 25 && Reaches(d - g, 5));
        Check(TeamPattern.Healing, g => g.Heal, g => g.Participation, (h, k) => h >= 30 && k >= 60);
        return matches.OrderByDescending(e => e.Matches).ThenByDescending(e => e.Available).ToArray();
    }

    internal static double Median(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        return (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2;
    }
}

internal sealed record ProfileComparison(double RecentKda, double EarlierKda, int RecentWins, int EarlierWins)
{
    internal int Direction
    {
        get
        {
            double change = RecentKda - EarlierKda;
            int wins = RecentWins - EarlierWins;
            if (!ProfileSlice.Reaches(Math.Abs(change), Math.Max(.5, EarlierKda * .20)) || Math.Abs(wins) < 2) return 0;
            return Math.Sign(change) == Math.Sign(wins) ? Math.Sign(wins) : 0;
        }
    }
}

internal static partial class CompositeRating
{
    // 评分允许宽泛的 CLASSIC 参考，画像必须能区分具体峡谷队列。旧客户端可能仅返回队列号，
    // 或将海克斯大乱斗标为 ARAM，部分端点仍用 450 + KIWI。
    private static Mode ProfileMode(int queue, string? mode)
    {
        if (queue < 0 || queue == 3110 || ExcludedMode(queue, mode)) return Mode.Other;
        var byQueue = GameMode(queue, null);
        var byName = GameMode(0, mode);
        if (queue == 0) return byName is Mode.Aram or Mode.Mayhem or Mode.Arena ? byName : Mode.Other;
        if (byQueue == Mode.Other) return Mode.Other;
        if (byName == Mode.Other)
            return mode?.Trim().ToUpperInvariant() is "URF" or "NEXUS_BLITZ" or "ULTBOOK" or "ONEFORALL"
                ? Mode.Other : byQueue;
        if (byQueue == byName) return byQueue;
        if (byQueue is Mode.Ranked or Mode.Flex && byName == Mode.Normal) return byQueue;
        if (byQueue is Mode.Aram or Mode.Mayhem && byName is Mode.Aram or Mode.Mayhem) return Mode.Mayhem;
        return Mode.Other;
    }

    // 复用评分已选择的对局和现有的完整队伍校验。传统 KDA、全模式回退均不改变画像的证据门槛。
    internal static LivePlayerProfile Profile(PlayerMatchStatistics stats, string puuid, int queue,
        string? mode, DateTimeOffset now, bool stale = false, int missingSummaries = 0)
    {
        var kind = ProfileMode(queue, mode);
        bool lanes = kind is Mode.Ranked or Mode.Flex or Mode.Normal;
        bool arena = kind == Mode.Arena;
        bool reference = stats.Assessment.UsesAllModes || stats.Assessment.IsReferenceOnly ||
            string.IsNullOrWhiteSpace(puuid) || kind == Mode.Other;
        int minimum = Math.Max(10, stats.Assessment.RequiredSampleSize);
        var games = new List<ProfileGame>();
        int considered = 0;
        LivePlayerProfile Result() => new(games.AsReadOnly(), considered, minimum, reference, arena, lanes, stale,
            now.AddDays(-LivePlayerProfile.FreshDays).ToUnixTimeMilliseconds())
        {
            MissingSummaries = Math.Clamp(missingSummaries, 0, MatchStatisticsCalculator.SummaryWindow)
        };
        if (reference) return Result();
        long since = now.AddDays(-LivePlayerProfile.WindowDays).ToUnixTimeMilliseconds();
        foreach (var game in stats.Games)
        {
            if (game.GameCreation < since || game.GameCreation > now.ToUnixTimeMilliseconds() ||
                game.GameId <= 0 || !game.IsCompletedGame() || game.IsCustomGame() ||
                ProfileMode(game.QueueId, game.GameMode) != kind || !MatchModeComparer.IsSameMode(queue, mode, game)) continue;
            var p = game.VerifiedSummaryParticipant(puuid);
            if (p?.stats?.WasAfk == true) continue;
            considered++;
            if (p?.stats is not { } s) continue;
            bool valid = MatchStatisticsCalculator.ValidKda(s);
            string role = lanes ? MatchParticipant.ResolvePosition(p.Position, null, null, null, null, null) : "";
            var team = !arena && valid ? CompleteTeam(game, p) : null;
            double? Metric(Func<MatchParticipantStats, double?> get) => team == null ? null : Share(team, s, get);
            double totalKills = team?.Sum(member => (double)member.kills) ?? 0;
            double involved = (double)s.kills + s.assists;
            games.Add(new(game.GameId, game.GameCreation, p.championId, role, s.HasWinResult ? s.Win : null,
                valid ? involved / Math.Max(1, s.deaths) : null, valid ? $"{s.kills}/{s.deaths}/{s.assists}" : null,
                arena && s.Placement is >= 1 and <= 8 ? s.Placement : null,
                totalKills > 0 && involved <= totalKills ? 100 * involved / totalKills : null,
                Metric(x => x.HasDamageResult ? x.totalDamageDealtToChampions : null),
                Metric(x => x.HasDamageTakenResult ? x.totalDamageTaken : null),
                Metric(x => x.HasControlResult ? x.totalTimeCrowdControlDealt : null),
                lanes ? Metric(x => x.HasVisionResult ? x.visionScore : null) : null,
                lanes ? Metric(x => x.DamageDealtToObjectives) : null,
                Metric(x => x.HasHealResult ? x.totalHeal : null),
                Metric(x => x.HasGoldResult ? x.goldEarned : null)));
        }
        return Result();
    }
}
