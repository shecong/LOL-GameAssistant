using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.MatchAnalysis;

internal static partial class CompositeRating
{
    private sealed record Weights(int Mechanics, int Results, int Participation, int Contribution, int Stability, int Trend);

    private static Weights ForMode(Mode mode) => mode switch
    {
        Mode.Flex => new(30, 20, 20, 15, 10, 5),
        Mode.Normal => new(35, 15, 15, 20, 10, 5),
        Mode.Aram => new(30, 15, 20, 20, 10, 5),
        Mode.Mayhem => new(30, 15, 15, 20, 15, 5),
        Mode.Arena => new(55, 20, 0, 0, 15, 10),
        _ => new(35, 20, 15, 15, 10, 5)
    };

    internal static RecentModePerformanceAssessment Calculate(RecentModePerformanceAssessment raw,
        MatchHistoryGame[] games, MatchParticipant?[] players, int queue, string? modeName,
        string scope, int championId, int streak)
    {
        bool reference = raw.UsesAllModes || queue == 3110 || ExcludedMode(queue, modeName);
        bool eligible = raw.HasEnoughSample && !reference;
        var mode = GameMode(queue, modeName);
        var forms = new List<GameForm>(raw.SampleSize);
        if (!reference)
            for (int i = 0; i < players.Length; i++)
                if (players[i] is { } player && MatchStatisticsCalculator.ValidKda(player.stats))
                    forms.Add(AnalyzeGame(games[i], player, mode));

        int n = forms.Count;
        int winsKnown = raw.WinSampleSize ?? 0;
        double good = n == 0 ? 0 : forms.Count(x => x.Form >= 75) / (double)n;
        double poor = n == 0 ? 0 : forms.Count(x => x.Form < 40) / (double)n;
        double? delta = n >= 15 ? forms.Take(10).Average(x => x.Form) - forms.Skip(10).Average(x => x.Form) : null;
        string trend = delta switch { null => "", >= 8 => "状态上升", <= -8 => "状态下降", _ => "状态平稳" };
        var weights = ForMode(mode);
        var parts = new List<RatingComponent>(6);
        void Add(string name, double? value, int weight, int samples)
        {
            if (value == null || weight <= 0 || samples == 0 || n == 0) return;
            // 少量有全员数据的对局不代表全部场次。按覆盖率缩减该项权重。
            double effective = weight * Math.Min(1, samples / (double)n);
            parts.Add(new(name, Math.Clamp(value.Value, 0, 100) * effective / 100, effective, samples));
        }

        if (n > 0)
        {
            Add(mode == Mode.Arena ? "名次与KDA" : "逐局KDA", forms.Average(x => x.Mechanics), weights.Mechanics, n);
            // 用 5 胜 5 负的中性先验平滑胜率。原始胜率、KDA 均单独保留用于展示。
            double adjustedRate = (raw.WinRate * winsKnown + 500d) / (winsKnown + 10);
            Add("胜负", 70 + 2 * (adjustedRate - 50), weights.Results, winsKnown);
            Add("参团", forms.Average(x => x.ParticipationScore), weights.Participation,
                forms.Count(x => x.ParticipationScore.HasValue));
            Add("团队贡献", forms.Average(x => x.Contribution), weights.Contribution,
                forms.Count(x => x.Contribution.HasValue));
            if (n >= 5)
            {
                double stable = forms.Average(x => x.Form >= 75 ? 100 : x.Form >= 60 ? 75 : x.Form >= 40 ? 40 : 0);
                Add("稳定性", stable, weights.Stability, n);
            }
            Add("近期趋势", 70 + 1.5 * delta, weights.Trend, n);
        }
        double coverage = parts.Sum(c => c.Weight);
        var components = parts.Select(c => c with { Weight = 100 * c.Weight / coverage, Points = 100 * c.Points / coverage }).ToArray();
        int score = eligible ? Math.Clamp((int)Math.Round(components.Sum(c => c.Points)), 0, 100) : 0;
        string guard = "", guardEn = "";
        if (eligible && score >= 85 && (n < 10 || good < .6))
        {
            score = 84;
            guard = "上等马需至少10场且良好局占比达60%，本次最高84分";
            guardEn = "Capped at 84. Top tier requires 10 games and 60% strong games.";
        }
        if (eligible && score < 30 && (n < 10 || poor < .6))
        {
            score = 30;
            guard = "最低档需至少10场且低表现局占比达60%，本次最低30分";
            guardEn = "Raised to 30. Bottom tier requires 10 games and 60% poor games.";
        }
        var label = !eligible ? RecentPerformanceLabel.InsufficientData : score switch
        {
            >= 85 => RecentPerformanceLabel.Upper, >= 60 => RecentPerformanceLabel.Medium,
            >= 30 => RecentPerformanceLabel.Lower, _ => RecentPerformanceLabel.Human
        };
        var tier = label switch
        {
            RecentPerformanceLabel.Upper => MatchPerformanceTier.Upper,
            RecentPerformanceLabel.Human or RecentPerformanceLabel.Lower => MatchPerformanceTier.Lower,
            _ => MatchPerformanceTier.Medium
        };
        string confidence = !eligible || n < 10 || coverage < 55 ? "低" : n >= 25 && coverage >= 85 ? "高" : "中";
        var hero = ChampionForm(players, championId);
        var tags = eligible && n >= 10 ? PlayerTags(forms, delta, streak, hero) : [];
        double? participation = forms.Average(x => x.Participation);
        double? damage = forms.Average(x => x.DamageShare);
        var roles = forms.Where(x => x.Position.Length > 0).GroupBy(x => x.Position)
            .OrderByDescending(g => g.Count()).Select(g => (g.Key, Count: g.Count())).ToArray();
        var placements = forms.Where(x => x.Placement.HasValue).Select(x => x.Placement!.Value).ToArray();
        return raw with
        {
            IsComposite = true, IsReferenceOnly = reference, HasEnoughSample = eligible, Label = label, Tier = tier, Score = score,
            Components = eligible ? components : [], Confidence = confidence,
            TrendText = trend, Tags = tags, ParticipationRate = participation, DamageShare = damage,
            ChampionSummary = hero.Text, EnglishChampionSummary = hero.English,
            Detail = Describe(false), EnglishDetail = Describe(true)
        };

        string Describe(bool en)
        {
            string name = en ? raw.UsesAllModes ? "All modes" : mode.ToString() : scope;
            string rating = eligible ? $"{score}/100" : reference ? en ? "Reference only" : "仅供参考，未评级" :
                en ? $"Requires {raw.RequiredSampleSize} games" : $"数据不足，至少需要{raw.RequiredSampleSize}场";
            string kda = raw.SampleSize > 0 ? $"{raw.Kda:F2}" : "—";
            string rate = winsKnown > 0 ? $"{raw.WinRate:F1}%" : "—";
            var lines = new List<string>
            {
                $"{(en ? "Composite" : "综合评分")} · {name} · {rating}",
                en ? $"KDA {kda} ({raw.SampleSize}) · Win rate {rate} ({winsKnown}) · Confidence {English(confidence)}" :
                    $"KDA {kda}（{raw.SampleSize}场） · 胜率 {rate}（{winsKnown}场） · 可信度{confidence}"
            };
            if (eligible)
            {
                for (int i = 0; i < components.Length; i += 2)
                    lines.Add(string.Join("   ", components.Skip(i).Take(2).Select(c =>
                        $"{(en ? English(c.Name) : c.Name)} {c.Points:0.#}/{c.Weight:0.#} ({c.Samples})")));
                if (guard.Length > 0) lines.Add(en ? guardEn : guard);
            }
            if (n > 0)
            {
                string form = en ? $"Strong {good:P0} · Poor {poor:P0}" : $"良好局 {good:P0} · 低表现局 {poor:P0}";
                lines.Add(delta.HasValue ? $"{form} · {(en ? English(trend) : trend)} {delta.Value:+0.#;-0.#;0}" : form);
                if (placements.Length > 0)
                    lines.Add((en ? "Avg. place / Top 2" : "平均名次 / 前二率") +
                        $" {placements.Average():0.0} / {placements.Count(p => p <= 2) / (double)placements.Length:P0} ({placements.Length})");
                if (roles.Length > 0) lines.Add((en ? "Positions " : "历史位置 ") + string.Join(" · ",
                    roles.Select(role => $"{(en ? role.Key : RoleName(role.Key))} {role.Count}")));
                if (participation != null || damage != null)
                    lines.Add($"{(en ? "Participation" : "参团率")} {Percent(participation)} · {(en ? "Damage share" : "伤害占比")} {Percent(damage)}");
                if (coverage < 99.9) lines.Add(en ? "Weights adjusted to available data." : "缺失项不计零分，已按有效样本调整权重。");
            }
            if (hero.Text.Length > 0) lines.Add(en ? hero.English : hero.Text);
            if (tags.Count > 0) lines.Add(string.Join(" · ", tags.Select(t => en ? English(t) : t)));
            if (raw.NoKdaSampleReason != null && !en) lines.Add(raw.NoKdaSampleReason);
            return string.Join(Environment.NewLine, lines);
        }
    }

    private static string Percent(double? rate) => rate.HasValue ? $"{rate:0.#}%" : "—";

    private sealed record ChampionInfo(string Text, string English, bool Specialist = false, bool Rare = false);

    private static ChampionInfo ChampionForm(MatchParticipant?[] players, int championId)
    {
        if (championId <= 0) return new("", "");
        var hero = players.Where(p => p?.championId == championId && p.stats != null).Select(p => p!.stats!).ToArray();
        var kda = hero.Where(MatchStatisticsCalculator.ValidKda).ToArray();
        var wins = hero.Where(s => s.HasWinResult).ToArray();
        double? ratio = kda.Length > 0 ? kda.Sum(s => (double)s.kills + s.assists) / Math.Max(1d, kda.Sum(s => (double)s.deaths)) : null;
        double? rate = wins.Length > 0 ? 100d * wins.Count(s => s.Win) / wins.Length : null;
        string values = $"KDA {(ratio.HasValue ? ratio.Value.ToString("F2") : "—")} · {Percent(rate)} ({wins.Length})";
        var paired = kda.Where(s => s.HasWinResult).ToArray();
        bool specialist = paired.Length >= 8 && paired.Count(s => s.Win) >= paired.Length * .6 &&
            paired.Sum(s => (double)s.kills + s.assists) >= 3 * Math.Max(1d, paired.Sum(s => (double)s.deaths));
        bool rare = hero.Length <= 2 && players.Count(p => p is { championId: > 0, stats: not null }) >= 20;
        return new($"当前英雄 {hero.Length} 场 · {values}", $"Current champion · {hero.Length} games · {values}",
            specialist, rare);
    }

    private static IReadOnlyList<string> PlayerTags(List<GameForm> games, double? delta, int streak, ChampionInfo hero)
    {
        int n = games.Count;
        var tags = new List<string>();
        void Tag(bool condition, string text) { if (condition && tags.Count < 2) tags.Add(text); }
        Tag(hero.Specialist, "绝活哥");
        Tag(games.Count(g => g.Mvp && g.Win == false) >= Math.Max(3, n * .2), "尽力局常客");
        Tag(games.Count(g => g.Mvp) >= Math.Max(3, n * .3), "大腿选手");
        Tag(delta >= 12, "状态火热");
        Tag(delta <= -12, "状态低迷");
        Tag(streak >= 3, "连胜中");
        Tag(streak <= -3, "连败中");
        Tag(games.Count(g => g.DamageShare >= 28) >= n * .5, "输出核心");
        Tag(games.Count(g => g.ParticipationScore >= 80 && g.Contribution >= 80) >= n * .5, "团队基石");
        Tag(games.Count(g => g.ParticipationScore < 45) >= n * .5, "低参团");
        Tag(games.Count(g => g.HighDeaths) >= n * .4, "高死亡");
        Tag(games.Count(g => g.Form < 40) >= n * .25 && games.Count(g => g.Form >= 75) >= n * .25, "发挥不稳");
        Tag(hero.Rare, "英雄生疏");
        return tags;
    }

    private static string RoleName(string role) => role switch
    {
        "TOP" => "上单", "JUNGLE" => "打野", "MIDDLE" => "中单", "BOTTOM" => "下路", "UTILITY" => "辅助", _ => "未知"
    };

    private static string English(string value) => value switch
    {
        "低" => "Low", "中" => "Medium", "高" => "High", "逐局KDA" => "KDA", "名次与KDA" => "Placement & KDA",
        "参团" => "Participation", "团队贡献" => "Contribution", "稳定性" => "Consistency", "胜负" => "Results",
        "近期趋势" => "Trend", "状态上升" => "Improving", "状态下降" => "Declining", "状态平稳" => "Steady",
        "绝活哥" => "Specialist", "尽力局常客" => "Strong in losses", "大腿选手" => "Frequent MVP",
        "输出核心" => "Damage carry", "团队基石" => "Team player", "连胜中" => "Win streak",
        "状态火热" => "On fire", "状态低迷" => "Slumping", "低参团" => "Low participation",
        "发挥不稳" => "Inconsistent", "高死亡" => "High deaths", "连败中" => "Loss streak",
        "英雄生疏" => "Rarely played", _ => value
    };
}
