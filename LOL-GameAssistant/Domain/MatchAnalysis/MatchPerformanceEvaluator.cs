namespace LOL_GameAssistant.Domain.MatchAnalysis;

/// <summary>
/// 已结束对局中单个玩家的可比较数据快照。
/// 领域对象不依赖 LCU DTO 或 WinForms，数据来源可以是本地缓存或远端接口。
/// </summary>
public sealed record MatchPerformanceSnapshot(
    string PlayerId,
    int TeamId,
    bool IsWin,
    int Kills,
    int Deaths,
    int Assists,
    int ChampionDamage,
    int GoldEarned,
    int VisionScore);

/// <summary>表现分层仅有三档，表现层负责映射到“上等马 / 中等马 / 下等马”文本。</summary>
public enum MatchPerformanceTier
{
    Upper,
    Medium,
    Lower
}

/// <summary>选人、对局和战绩页共用的近期评级。</summary>
public enum RecentPerformanceLabel
{
    InsufficientData,
    Upper,
    Medium,
    Lower,
    Human
}

/// <summary>领域评估结果，可供战绩列表、详情和导出功能复用。</summary>
public sealed record MatchPerformanceAssessment(
    MatchPerformanceTier Tier,
    int Score,
    string Detail,
    int Kills = 0,
    int Deaths = 0,
    int Assists = 0);

/// <summary>
/// 同一模式最近对局的表现汇总。它不是段位或胜负预测，而是用于当前对局中提示玩家近况。
/// </summary>
public sealed record RecentModePerformanceAssessment(
    MatchPerformanceTier Tier,
    int Score,
    int SampleSize,
    double WinRate,
    string Detail,
    double Kda = 0,
    bool HasEnoughSample = false,
    RecentPerformanceLabel Label = RecentPerformanceLabel.InsufficientData)
{
    public bool UsesAllModes { get; init; }
    public int? WinSampleSize { get; init; }
    public string? NoKdaSampleReason { get; init; }
    public int RequiredSampleSize { get; init; } = RecentModePerformanceEvaluator.RequiredSampleSize;
    public bool HasWinRate => (WinSampleSize ?? SampleSize) > 0;
    public bool IsComposite { get; init; }
    public bool IsReferenceOnly { get; init; }
    public string TrendText { get; init; } = "";
    public string ChampionSummary { get; init; } = "";
    public string EnglishChampionSummary { get; init; } = "";
    public string EnglishDetail { get; init; } = "";
    public string Confidence { get; init; } = "";
    public double? ParticipationRate { get; init; }
    public double? DamageShare { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<RatingComponent> Components { get; init; } = [];

    // 仅用于本机展示，不改变 Tags 或已发布的统计数据格式。
    internal IReadOnlyList<RatingTagEvidence> TagEvidence { get; init; } = [];

    public string GetTagExplanation(string tag, bool english = false)
    {
        foreach (var evidence in TagEvidence)
            if (evidence.Name == tag)
                return english ? evidence.English : evidence.Chinese;
        return "";
    }
}

internal sealed record RatingTagEvidence(string Name, string Chinese, string English);

/// <summary>实际参与评分的项目，权重已按数据覆盖率换算到百分制。</summary>
public sealed record RatingComponent(string Name, double Points, double Weight, int Samples);

/// <summary>将近期表现评估转换为界面使用的档位文本。</summary>
public static class RecentPerformanceLabelFormatter
{
    /// <summary>将近期表现档位转换为上等马、中等马等界面标签。</summary>
    public static string GetText(RecentModePerformanceAssessment assessment) =>
        assessment.IsReferenceOnly ? "仅供参考" : GetText(assessment.Label);

    /// <summary>将近期表现档位转换为上等马、中等马等界面标签。</summary>
    public static string GetText(RecentPerformanceLabel label) => label switch
    {
        RecentPerformanceLabel.Upper => "上等马",
        RecentPerformanceLabel.Medium => "中等马",
        RecentPerformanceLabel.Lower => "下等马",
        RecentPerformanceLabel.Human => "纯牛马",
        _ => "数据不足"
    };
}

/// <summary>
/// 赛后表现领域服务。
/// 只比较同一已结束对局内的同队可见数据，不读取选人或进行中的历史战绩。
/// </summary>
public static class MatchPerformanceEvaluator
{
    /// <summary>基于 KDA、伤害、金币、视野和胜负计算相对队内表现。</summary>
    public static MatchPerformanceAssessment Evaluate(
        MatchPerformanceSnapshot? player,
        IEnumerable<MatchPerformanceSnapshot> allParticipants)
    {
        if (player == null)
            return new MatchPerformanceAssessment(MatchPerformanceTier.Medium, 50, "本局数据不足，暂不参与近期 KDA 判定。");

        var team = allParticipants.Where(item => item.TeamId == player.TeamId).ToList();
        if (team.Count == 0)
            return new MatchPerformanceAssessment(MatchPerformanceTier.Medium, 50, "未找到可比较的本局队伍数据。", player.Kills, player.Deaths, player.Assists);

        double playerKda = Kda(player);
        double avgKda = team.Average(Kda);
        double avgDamage = Math.Max(1, team.Average(item => item.ChampionDamage));
        double avgGold = Math.Max(1, team.Average(item => item.GoldEarned));
        double avgVision = Math.Max(1, team.Average(item => item.VisionScore));

        // 单场解释分不直接决定近期标签。
        double score = 50 + (Relative(playerKda, Math.Max(.5, avgKda)) - 1) * 45;
        int rounded = Math.Clamp((int)Math.Round(score), 0, 100);
        MatchPerformanceTier tier = playerKda >= avgKda * 1.2
            ? MatchPerformanceTier.Upper
            : playerKda < avgKda * .75 ? MatchPerformanceTier.Lower : MatchPerformanceTier.Medium;
        var reasons = new List<string>
        {
            $"KDA {playerKda:F1}（队内均值 {avgKda:F1}）",
            $"对英雄伤害 {player.ChampionDamage:N0}（队内均值 {avgDamage:N0}）",
            $"金币 {player.GoldEarned:N0}（队内均值 {avgGold:N0}）"
        };
        if (player.VisionScore > 0 || avgVision > 1)
            reasons.Add($"视野 {player.VisionScore}（队内均值 {avgVision:F0}）");

        return new MatchPerformanceAssessment(tier, rounded, string.Join("；", reasons), player.Kills, player.Deaths, player.Assists);
    }

    /// <summary>使用至少一次死亡作为分母，计算可参与比较的 KDA。</summary>
    private static double Kda(MatchPerformanceSnapshot participant) =>
        (participant.Kills + participant.Assists) / (double)Math.Max(1, participant.Deaths);

    /// <summary>将指标与参考均值的比值限制在 0 到 1.5，避免单项异常值过度影响评分。</summary>
    private static double Relative(double value, double average) => Math.Clamp(value / average, 0, 1.5);
}

/// <summary>
/// 传统 KDA 模式。用同一模式的近期已结束对局判定“上/中/下等马”。
/// 标签只由汇总 KDA 决定；伤害、金币、视野和胜率只保留在详情中，避免它们改变 KDA 标签。
/// 调用方负责筛出同一队列且非重开的对局，本类只做汇总。
/// </summary>
public static class RecentModePerformanceEvaluator
{
    /// <summary>默认样本下限；选人公告等场景可传入更大的样本数。</summary>
    public const int RequiredSampleSize = 1;

    /// <summary>下等马档位的分数上限。</summary>
    public const int LowerTierMaxScore = 59;

    public const double HumanKdaThreshold = 1.5;
    public const double LowerKdaThreshold = 2.2;
    public const double UpperKdaThreshold = 4.5;

    /// <summary>根据输入数据计算玩家表现评估结果。</summary>
    public static RecentModePerformanceAssessment Evaluate(
        string mode,
        IEnumerable<MatchPerformanceAssessment> performances,
        IEnumerable<bool> wins,
        int requiredSampleSize = RequiredSampleSize,
        int? maximumSampleSize = null)
    {
        int? takeCount = maximumSampleSize is int maximum ? Math.Max(requiredSampleSize, maximum) : null;
        var performanceList = (takeCount is int count ? performances.Take(count) : performances).ToList();
        var resultList = (takeCount is int resultCount ? wins.Take(resultCount) : wins).ToList();
        int sampleSize = Math.Min(performanceList.Count, resultList.Count);
        if (sampleSize == 0)
        {
            return new RecentModePerformanceAssessment(
                MatchPerformanceTier.Medium, 50, 0, 0,
                $"最近没有可用于分析的{mode}已结束对局，暂不贴表现标签。", 0, false,
                RecentPerformanceLabel.InsufficientData);
        }

        performanceList = performanceList.Take(sampleSize).ToList();
        resultList = resultList.Take(sampleSize).ToList();
        double winRate = resultList.Count(item => item) * 100D / sampleSize;
        long totalKills = performanceList.Sum(item => (long)item.Kills);
        long totalDeaths = performanceList.Sum(item => (long)item.Deaths);
        long totalAssists = performanceList.Sum(item => (long)item.Assists);
        return EvaluateTotals(mode, sampleSize, totalKills, totalDeaths, totalAssists, winRate, requiredSampleSize);
    }

    internal static RecentModePerformanceAssessment EvaluateTotals(string mode, int sampleSize,
        long totalKills, long totalDeaths, long totalAssists, double winRate, int requiredSampleSize)
    {
        if (sampleSize == 0) return new(MatchPerformanceTier.Medium, 50, 0, winRate, "");
        double kda = (totalKills + totalAssists) / (double)Math.Max(1, totalDeaths);
        bool hasEnoughSample = sampleSize >= requiredSampleSize;
        int score = GetStrictScore(kda);

        if (!hasEnoughSample)
        {
            return new RecentModePerformanceAssessment(
                MatchPerformanceTier.Medium, score, sampleSize, winRate,
                $"最近仅 {sampleSize} 场{mode}，不足 {requiredSampleSize} 场，样本偏少；累计 KDA {kda:F2}。",
                kda, false, RecentPerformanceLabel.InsufficientData);
        }

        RecentPerformanceLabel label = kda < HumanKdaThreshold
            ? RecentPerformanceLabel.Human
            : kda < LowerKdaThreshold
                ? RecentPerformanceLabel.Lower
                : kda < UpperKdaThreshold
                    ? RecentPerformanceLabel.Medium
                    : RecentPerformanceLabel.Upper;
        MatchPerformanceTier tier = label switch
        {
            RecentPerformanceLabel.Upper => MatchPerformanceTier.Upper,
            RecentPerformanceLabel.Medium => MatchPerformanceTier.Medium,
            _ => MatchPerformanceTier.Lower
        };
        string detail = $"最近 {sampleSize} 场{mode}：累计 {totalKills}/{totalDeaths}/{totalAssists} · KDA {kda:F2} · 胜率 {winRate:F0}% · {RecentPerformanceLabelFormatter.GetText(label)} {score} 分";
        return new RecentModePerformanceAssessment(tier, score, sampleSize, winRate, detail, kda, true, label);
    }

    /// <summary>按严格的评分规则计算表现分数。</summary>
    internal static int GetStrictScore(double kda)
    {
        if (kda < HumanKdaThreshold)
            return Math.Clamp((int)Math.Round(kda / HumanKdaThreshold * 29), 0, 29);
        if (kda < LowerKdaThreshold)
            return Math.Clamp(30 + (int)Math.Round((kda - HumanKdaThreshold) / (LowerKdaThreshold - HumanKdaThreshold) * 29), 30, LowerTierMaxScore);
        if (kda < UpperKdaThreshold)
            return Math.Clamp(60 + (int)Math.Round((kda - LowerKdaThreshold) / (UpperKdaThreshold - LowerKdaThreshold) * 24), 60, 84);
        return Math.Clamp(85 + (int)Math.Round(Math.Min(2.5, kda - UpperKdaThreshold) / 2.5 * 15), 85, 100);
    }
}
