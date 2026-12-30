using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Helper;
using static LOL_GameAssistant.BaseViewForm.LivePlayerForm;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed record ProfileAspect(string Title, string Value, string Note, string Evidence);

/// <summary>所有数字都来自当前筛选范围。解释和卡面共用同一份样本及分母。</summary>
internal static class ProfilePresentation
{
    private static string T(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);
    private static string N(int count) => T($"{count} 场", $"{count} games");
    private static string Count(int count, int total) => T($"{count}/{total} 场", $"{count}/{total} games");
    internal static string Lane(string lane) => lane switch
    {
        "TOP" => T("上路", "Top"), "JUNGLE" => T("打野", "Jungle"), "MIDDLE" => T("中路", "Mid"),
        "BOTTOM" => T("下路", "Bot"), "UTILITY" => T("辅助", "Support"), _ => T("未知", "Unknown")
    };

    private static string Record(IEnumerable<ProfileGame> games)
    {
        int w = games.Count(g => g.Won == true), l = games.Count(g => g.Won == false);
        return w + l == 0 ? T("胜负未知", "No results") : T($"{w} 胜 {l} 负", $"{w}W {l}L");
    }

    private static string Limit(LivePlayerProfile data, ProfileSlice s) => s.Limit switch
    {
        ProfileLimit.Reference => T("仅有参考战绩或模式未确认，不生成画像", "Reference or unknown mode. No profile."),
        ProfileLimit.Cached => T("缓存未刷新，仅展示历史数据", "Cached data only"),
        ProfileLimit.TooFew => T($"样本不足，至少需要 {data.Minimum} 场完整战绩", $"Need {data.Minimum} games with KDA and outcome"),
        ProfileLimit.LowCoverage when s.Unclassified > 0 =>
            T($"另有 {s.Unclassified} 条记录范围不明，无法确认覆盖率达到 70%", $"{s.Unclassified} unclassified results. 70% coverage unconfirmed."),
        ProfileLimit.LowCoverage => T($"完整战绩不足 {LivePlayerProfile.CoveragePercent}%，仅展示数据", "Fewer than 70% complete games"),
        ProfileLimit.SinglePeriod => T("战绩集中在不足 3 天内，暂不判断", "Results cover fewer than 3 days"),
        ProfileLimit.Outdated => T("近 30 天无完整战绩，暂不判断", "No complete game in the last 30 days"),
        _ => ""
    };

    private static string Headline(LivePlayerProfile data, ProfileSlice s, bool heroOnly, bool laneOnly)
    {
        if (!s.CanDescribe) return Limit(data, s);
        var games = s.Games;
        var notes = new List<string>();
        if (s.Patterns.FirstOrDefault() is { } leading)
            notes.Add($"{Pattern(leading.Pattern).Title} {leading.Matches}/{leading.Available}");
        if (data.HasLanes && !laneOnly && s.Supports(games.Count(g => g.Position.Length != 0)))
        {
            var lane = games.GroupBy(g => g.Position).FirstOrDefault(g => g.Key.Length != 0 && g.Count() >= .6 * s.Total);
            if (lane != null) notes.Add(T($"主打{Lane(lane.Key)} {lane.Count()}/{s.Total}", $"Main lane {Lane(lane.Key)} {lane.Count()}/{s.Total}"));
        }
        if (data.HasLanes && !heroOnly && s.Supports(games.Count(g => g.Champion > 0)))
        {
            var hero = games.Where(g => g.Champion > 0).GroupBy(g => g.Champion)
                .OrderByDescending(g => g.Count()).FirstOrDefault();
            if (hero != null && hero.Count() >= Math.Max(5, .3 * s.Total))
                notes.Add(T($"常用{ProfileHero(hero.Key)} {hero.Count()}/{s.Total}", $"Often {ProfileHero(hero.Key)} {hero.Count()}/{s.Total}"));
        }
        if (data.IsArena)
        {
            int known = games.Count(g => g.Placement.HasValue), top = games.Count(g => g.Placement <= 2);
            if (s.Supports(known)) notes.Add(T($"前二 {top}/{known} 场", $"Top two in {top}/{known} games"));
        }
        else
        {
            int known = games.Count(g => g.Participation.HasValue), active = games.Count(g => g.Participation >= 60);
            if (s.Patterns.Count == 0 && s.Supports(known) && active >= .6 * known)
                notes.Add(T($"{active}/{known} 场参团率达 60%", $"60%+ participation in {active}/{known} games"));
            if (s.Trend is 1 or -1) notes.Add(TrendText(s.Trend));
        }
        return notes.Count == 0 ? T("暂未观察到集中的近期特征", "No clear pattern across these games")
            : string.Join("  ·  ", notes.Take(2));
    }

    private static (string Title, string Rule) Pattern(TeamPattern kind) => kind switch
    {
        TeamPattern.VisionControl => (T("视野与控制", "Vision & CC"), T("视野得分、控制时长占比均 ≥25%", "Vision and CC shares both ≥25%")),
        TeamPattern.Objectives => (T("目标与参团", "Objectives & fights"), T("目标伤害占比 ≥30%，参团率 ≥60%", "Objective share ≥30%, participation ≥60%")),
        TeamPattern.FrontlineControl => (T("承伤与控制", "Damage taken & CC"), T("承伤、控制时长占比均 ≥25%", "Damage taken and CC shares both ≥25%")),
        TeamPattern.DamageConversion => (T("输出占比高于经济", "Damage above gold share"), T("英雄伤害占比 ≥25%，且高于经济占比至少 5 个百分点", "Damage share ≥25% and at least 5 points above gold share")),
        TeamPattern.Healing => (T("治疗与参团", "Healing & fights"), T("治疗量占比 ≥30%，参团率 ≥60%，治疗量含自疗", "Healing share ≥30% including self-healing, participation ≥60%")),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string TrendText(int? trend) => trend switch
    {
        1 => T("胜场与 KDA 同升", "Wins and KDA up"),
        -1 => T("胜场与 KDA 同降", "Wins and KDA down"),
        0 => T("无一致变化", "No joint trend"),
        _ => T("暂不判断", "Not assessed")
    };

    internal static string Preview(LivePlayerProfile data, ProfileSlice s, string mode)
    {
        string scope = $"{UiLanguage.T("玩家画像")} · {mode}";
        if (s.Total > 0) scope += $" · {Count(s.Paired, s.Total)}";
        return $"{scope}\n{Headline(data, s, false, false)}";
    }

    internal static string Summary(LivePlayerProfile data, ProfileSlice s, bool hero, bool lane) =>
        Headline(data, s, hero, lane);

    internal static IReadOnlyList<ProfileAspect> Aspects(LivePlayerProfile data, ProfileSlice s, int champion, string currentLane)
    {
        var games = s.Games;
        string ratio(int count) => Count(count, s.Total);
        string median(Func<ProfileGame, double?> metric, string format = "0.#")
        {
            var values = games.Select(metric).OfType<double>().ToArray();
            return values.Length == 0 ? "—" : ProfileSlice.Median(values).ToString(format);
        }
        string percent(Func<ProfileGame, double?> metric)
        {
            string value = median(metric);
            return value == "—" ? value : value + "%";
        }
        string examples(IEnumerable<ProfileGame> sample) => string.Join("\r\n", sample.Take(5).Select(g =>
            $"{When(g.Created)}   {ProfileHero(g.Champion)}   {g.Scoreline ?? "—"}   " +
            (g.Won == true ? T("胜", "W") : g.Won == false ? T("负", "L") : "—")));
        var heroes = games.Where(g => g.Champion > 0).GroupBy(g => g.Champion).OrderByDescending(g => g.Count()).ToArray();
        var lanes = games.Where(g => g.Position.Length != 0).GroupBy(g => g.Position).OrderByDescending(g => g.Count()).ToArray();
        var kdas = games.Select(g => g.Kda).OfType<double>().Order().ToArray();
        int results = games.Count(g => g.Won.HasValue), wins = games.Count(g => g.Won == true);
        string med = median(g => g.Kda, "F2");
        string center = kdas.Length < 4 ? "" :
            T($"  ·  中间一半约 {kdas[(kdas.Length - 1) / 4]:F2}–{kdas[(kdas.Length - 1) * 3 / 4]:F2}",
              $"  ·  Middle half ≈ {kdas[(kdas.Length - 1) / 4]:F2}–{kdas[(kdas.Length - 1) * 3 / 4]:F2}");
        string criteria = T($"近 90 天同模式，至少 {data.Minimum} 场胜负和 KDA 齐全，覆盖 ≥70%，跨至少 3 个 UTC 日期，近 30 天内有完整战绩。",
            $"Same mode, 90 days. Requires {data.Minimum}+ results with KDA, ≥70% coverage, 3 UTC dates and a complete game within 30 days.");
        if (s.Unclassified > 0)
            criteria += "\r\n" + T($"另有 {s.Unclassified} 条记录缺少摘要或无法归类。保守覆盖率按 {s.Paired}/{s.Total + s.Unclassified} 计算，未知记录不算入胜负。",
                $"{s.Unclassified} missing or unclassified. Conservative coverage {s.Paired}/{s.Total + s.Unclassified}. Unknown games do not affect win rate.");
        string lines(params string[] parts) => string.Join("\r\n", parts.Where(part => part.Length != 0));
        var overview = new ProfileAspect(T("胜负与稳定性", "Results & spread"),
            results == 0 ? "—" : $"{100d * wins / results:0.#}%  ·  {Record(games)}", T($"单局 KDA 中位数 {med}", $"Median KDA {med}"),
            lines(criteria, T($"胜负 {ratio(results)}，KDA {ratio(kdas.Length)}，两项齐全 {s.Paired} 场，跨 {s.Days} 天。",
                $"Outcomes {ratio(results)}, KDA {ratio(kdas.Length)}, both {s.Paired} over {s.Days} days."),
                T($"单局 KDA 中位数 {med}", $"Median game KDA {med}") + center,
                T("单局 KDA 用击杀加助攻除以死亡数，零死亡按 1 计算。缺失项不记零。", "Game KDA uses kills plus assists divided by at least one death. Missing values are excluded."),
                examples(games)));
        string heroRecord = champion <= 0 ? T("尚未选定英雄", "No champion picked") :
            T($"本局英雄 {ProfileHero(champion)} · {N(games.Count(g => g.Champion == champion))}",
              $"Current pick {ProfileHero(champion)} · {N(games.Count(g => g.Champion == champion))}");
        var champs = new ProfileAspect(T("英雄使用", "Champions"),
            heroes.Length == 0 ? "—" : $"{ProfileHero(heroes[0].Key)}  ·  {N(heroes[0].Count())}",
            heroes.Length == 0 ? T("英雄未知", "No known picks") : T($"共 {heroes.Length} 位英雄", $"{heroes.Length} champions"),
            lines(heroRecord, T($"英雄可查 {ratio(heroes.Sum(h => h.Count()))}。常用需至少 5 场且占 30%，使用次数不代表熟练度。",
                $"Known picks {ratio(heroes.Sum(h => h.Count()))}. Frequent means 5+ games and ≥30%, not mastery."),
                string.Join("\r\n", heroes.Take(6).Select(h => $"{ProfileHero(h.Key)}   {N(h.Count())}   {Record(h)}"))));
        string role = Lane(currentLane);
        var positions = new ProfileAspect(T("分路分布", "Positions"),
            lanes.Length == 0 ? "—" : $"{Lane(lanes[0].Key)}  ·  {N(lanes[0].Count())}",
            T($"分路可查 {ratio(lanes.Sum(l => l.Count()))}", $"Known in {ratio(lanes.Sum(l => l.Count()))}"),
            lines(T($"客户端本局分路 {role}。历史分路占比达到 60% 才称为主打。手动对位不参与统计。",
                    $"Client position {role}. Main lane requires ≥60%. Manual assignments are excluded."),
                string.Join("\r\n", lanes.Select(l => $"{Lane(l.Key)}   {ratio(l.Count())}   {Record(l)}"))));
        if (data.IsArena)
        {
            var placed = games.Where(g => g.Placement.HasValue).ToArray();
            int top = placed.Count(g => g.Placement <= 2), first = placed.Count(g => g.Placement == 1);
            string ranks = string.Join("   ", placed.GroupBy(g => g.Placement).OrderBy(g => g.Key)
                .Select(g => $"#{g.Key} × {g.Count()}"));
            var finish = new ProfileAspect(T("竞技场名次", "Arena placement"),
                T($"中位名次 {median(g => g.Placement)}", $"Median place {median(g => g.Placement)}"),
                T($"名次可查 {ratio(placed.Length)}", $"Recorded {ratio(placed.Length)}"),
                lines(T("只统计明确给出的名次，不按胜负反推。", "Only recorded placements count."), ranks, examples(placed)));
            var topTwo = new ProfileAspect(T("前二表现", "Top two"),
                placed.Length == 0 ? "—" : $"{top}/{placed.Length}",
                placed.Length == 0 ? T("名次未知", "Unknown placement") : T($"第 1 名 {N(first)}", $"First place {N(first)}"),
                placed.Length == 0 ? T("没有可核实的名次，不按胜负反推。", "No recorded placements. Results are not used to infer ranks.")
                    : lines(ranks, examples(placed.Where(g => g.Placement <= 2))));
            return [overview, champs, finish, topTwo];
        }

        string metric(string name, Func<ProfileGame, double?> get) =>
            $"{name}  {percent(get)}  ·  {ratio(games.Count(g => get(g).HasValue))}";
        int team = games.Count(g => g.Participation.HasValue);
        const string teamRule = "只计算阵容及战绩完整的 5v5。各项取单局队内占比的中位数，缺字段或全队合计为零时跳过该项。";
        string teamText = T(teamRule, "Complete 5v5 lineups only. Median share per game. Missing data and zero team totals are excluded.");
        var participation = new ProfileAspect(T("参团率中位数", "Kill participation"), percent(g => g.Participation),
            T($"可核实 {ratio(team)}", $"Verified {ratio(team)}"),
            lines(T("单局参团率为击杀与助攻之和除以全队击杀。只统计可核实的完整五人队。",
                "Kills plus assists divided by team kills, using complete five-player teams."),
                team == 0 ? T("没有可核实的全队击杀数据，无法计算。", "Team kills unavailable.") :
                T($"其中 {games.Count(g => g.Participation >= 60)}/{team} 场达到 60%。每项需至少 {s.Required} 场才用于概括。",
                $"{games.Count(g => g.Participation >= 60)}/{team} reached 60%. A summary requires {s.Required} observations."),
                examples(games.Where(g => g.Participation.HasValue))));
        string patterns = string.Join("\r\n", s.Patterns.Select(e =>
        {
            var (title, rule) = Pattern(e.Pattern);
            return $"{title}  ·  {Count(e.Matches, e.Available)}\r\n{rule}";
        }));
        var contribution = new ProfileAspect(T("团队贡献占比", "Team shares"),
            s.Patterns.Count != 0 ? Pattern(s.Patterns[0].Pattern).Title : T($"伤害 {percent(g => g.Damage)}", $"Damage {percent(g => g.Damage)}"),
            s.Patterns.Count != 0 ? Count(s.Patterns[0].Matches, s.Patterns[0].Available) : T($"承伤 {percent(g => g.Taken)}", $"Taken {percent(g => g.Taken)}"),
            lines(patterns, T($"组合特征要求至少 {s.Required} 场两项都有记录，其中至少 60% 的对局同时达标。",
                $"A pattern needs {s.Required}+ games with both fields, with ≥60% meeting both criteria."), teamText,
                metric(T("英雄伤害", "Damage"), g => g.Damage), metric(T("承伤", "Taken"), g => g.Taken),
                metric(T("控制时长", "CC duration"), g => g.Control), metric(T("治疗量", "Healing"), g => g.Heal),
                metric(T("经济", "Gold"), g => g.Gold), data.HasLanes ? metric(T("视野得分", "Vision"), g => g.Vision) : "",
                data.HasLanes ? metric(T("目标伤害", "Objectives"), g => g.Objectives) : ""));
        var comparison = s.Comparison;
        string noComparison = s.Paired < 20 ? T("需要两组各 10 场", "Two sets of 10 required")
            : !s.CanDescribe ? Limit(data, s)
            : T("两组主打分路不一致", "Primary lanes differ");
        var trend = new ProfileAspect(T("近期变化", "Recent change"), TrendText(s.Trend),
            comparison == null ? noComparison : $"KDA {comparison.EarlierKda:F2} → {comparison.RecentKda:F2}",
            lines(T("比较最近 10 场与此前 10 场完整战绩。胜场差至少 2 场，KDA 中位数变化至少 0.5 且达到此前的 20%，方向一致才提示。",
                "Compare the latest 10 complete games with the prior 10. Requires a change of 2+ wins and median KDA moving by both 0.5+ and 20%+ in the same direction."),
                comparison == null ? noComparison :
                T($"此前 10 场  {comparison.EarlierWins} 胜 · KDA {comparison.EarlierKda:F2}\r\n最近 10 场  {comparison.RecentWins} 胜 · KDA {comparison.RecentKda:F2}",
                  $"Previous 10  {comparison.EarlierWins} wins · KDA {comparison.EarlierKda:F2}\r\nLatest 10  {comparison.RecentWins} wins · KDA {comparison.RecentKda:F2}")));
        return data.HasLanes ? [overview, champs, positions, trend, participation, contribution]
            : [overview, champs, trend, participation, contribution];
    }
}
