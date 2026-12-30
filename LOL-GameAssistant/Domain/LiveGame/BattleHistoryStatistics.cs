using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.LiveGame;

/// <summary>浮窗采用同一近50场同模式评级；近期十场胜负另行展示。</summary>
public sealed record BattleHistoryStatistics(
    IReadOnlyList<bool> RecentResults, double? RecentKda,
    int ChampionGames, int ChampionWins, int WindowGames, int ModeGames, int UnknownResults,
    double? AverageKills, double? AverageDeaths, double? AverageAssists, int RecentStreak)
{
    public const int WindowLimit = 500;
    public const int RecentLimit = 10;
    public RecentModePerformanceAssessment? Assessment { get; init; }
    internal LivePlayerProfile? Profile { get; init; }
    internal BattleIntel? Intel { get; init; }
    internal BattlePerformance? Performance { get; init; }
    internal RecentModePerformanceAssessment? OverlayRating { get; init; }
    internal bool HasGaps => UnknownResults > 0 || Profile?.MissingSummaries > 0;
    internal int QueueId { get; init; }
    internal string? Mode { get; init; }
    internal bool MatchesMode(int queueId, string? mode) => Mode == null || mode == null ||
        QueueId == queueId && string.Equals(Mode, mode, StringComparison.OrdinalIgnoreCase);

    internal BattleHistoryStatistics AsCached() => this with
    {
        Profile = Profile is { IsStale: false } profile ? profile with { IsStale = true } : Profile,
        Intel = Intel?.AsCached(),
        Performance = null,
        OverlayRating = null
    };
    public int RecentGames => RecentResults.Count;
    public int RecentWins => RecentResults.Count(win => win);
    public int RecentLosses => RecentGames - RecentWins;
    public double? RecentWinRate => RecentGames == 0 ? null : 100d * RecentWins / RecentGames;
    public int ChampionLosses => ChampionGames - ChampionWins;
    public double? ChampionWinRate => ChampionGames == 0 ? null : 100d * ChampionWins / ChampionGames;
    public static IReadOnlyList<MatchHistoryGame> SelectWindow(IEnumerable<MatchHistoryGame> history) =>
        history.OrderByDescending(game => game.GameCreation).DistinctBy(game => game.GameId > 0 ? (object)game.GameId : game)
            .Take(WindowLimit).ToArray();
    public static BattleHistoryStatistics Analyze(IEnumerable<MatchHistoryGame> history,
        string puuid, int championId, int queueId, string mode, MatchAnalysisPolicy? policy = null) =>
        AnalyzeWindow(SelectWindow(history), puuid, championId, queueId, mode, policy, false, 0);

    internal static BattleHistoryStatistics AnalyzeWindow(IReadOnlyList<MatchHistoryGame> window, string puuid,
        int championId, int queueId, string mode, MatchAnalysisPolicy? policy, bool stale, int missingSummaries)
    {
        var now = DateTimeOffset.UtcNow;
        var modeText = LolGameModeNames.GetModeText(queueId.ToString(), mode);
        var result = MatchStatisticsCalculator.Calculate(window, puuid, queueId, mode, modeText, championId, now, policy);
        // 经典版保留原设置。情报版先截取同模式最近 50 场，再核对身份和字段，
        // 防止用较早的完整记录补齐缺失的场次。旧摘要仅有胜负时也能展示本模式战绩。
        var overlay = result;
        if (result.Games.Count > BattleIntel.Limit || result.Assessment.UsesAllModes)
        {
            var strict = (policy ?? new MatchAnalysisPolicy()) with
            {
                GameLimit = Math.Min(policy?.GameLimit ?? BattleIntel.Limit, BattleIntel.Limit),
                AllowAllModesFallback = false
            };
            var source = result.Assessment.UsesAllModes ? window : result.Games;
            var sameMode = MatchStatisticsCalculator.Calculate(source, puuid, queueId, mode, modeText, championId, now, strict);
            if (sameMode.Games.Count != 0) overlay = sameMode;
        }
        var profile = overlay.Games.Count == 0 && missingSummaries == 0 ? null :
            CompositeRating.Profile(overlay, puuid, queueId, mode, now, stale, missingSummaries);
        var slice = profile?.Slice();
        var intel = BattleIntel.Create(overlay, puuid, championId, profile, window, now, slice);
        bool assess = !stale && !intel.Reference && slice?.CanDescribe == true;
        RecentModePerformanceAssessment? rating = null;
        if (assess)
        {
            // 旧版评分可包含 90 天前的对局。仅在样本不一致时按弹窗口径重新计算，
            // 保留原 Assessment 给经典版使用，不请求任何单场详情。
            var ids = profile!.Games.Select(g => g.Id).ToHashSet();
            rating = ids.Count == overlay.Games.Count ? overlay.Assessment :
                MatchStatisticsCalculator.Calculate(overlay.Games.Where(g => ids.Contains(g.GameId)), puuid, queueId, mode,
                    modeText, championId, now, policy).Assessment;
        }
        return new(result.RecentResults, result.Assessment.SampleSize == 0 ? null : result.Assessment.Kda,
            result.ChampionGames, result.ChampionWins, window.Count, result.Games.Count, result.UnknownResults,
            result.AverageKills, result.AverageDeaths, result.AverageAssists, result.RecentStreak)
        {
            Assessment = result.Assessment, QueueId = queueId, Mode = mode,
            Profile = profile,
            Intel = stale ? intel.AsCached() : intel,
            OverlayRating = rating,
            Performance = assess ? BattlePerformance.Calculate(overlay, puuid, profile, slice) : null
        };
    }
}
