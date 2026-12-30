namespace LOL_GameAssistant.Domain.MatchAnalysis;

internal static partial class CompositeRating
{
    // 依据和标签共用同一批样本、同一次判断。调用方按原有优先级只取前两个标签。
    private static IEnumerable<RatingTagEvidence> PlayerTags(List<GameForm> games, int summaries,
        Mode mode, double? delta, int streak, ChampionInfo hero)
    {
        int n = games.Count;
        RatingTagEvidence Tag(string name, string zh, string en, int? covered = null)
        {
            string source = $"同模式战绩摘要 {summaries} 场 · 有效 KDA {n} 场";
            string sourceEn = $"Same-mode history · {summaries} games · {n} valid KDAs";
            if (covered.HasValue && covered < n)
            {
                source += $"\n其中 {covered} 场可核实此项，缺失场次不计入命中。";
                sourceEn += $"\nThis metric is available in {covered} games. Missing data never counts as a match.";
            }
            return new(name, $"{source}\n{zh}", $"{sourceEn}\n{en}");
        }

        // 胜负和 KDA 都有效时才参与专精判定，避免沿用英雄概览中两个各自独立的分母。
        if (hero.Paired >= 8 && hero.PairedWins >= hero.Paired * .6 && hero.PairedKda >= 3)
            yield return Tag("绝活哥",
                $"当前英雄有 {hero.Paired} 场同时具备胜负和 KDA，{hero.PairedWins} 胜，胜率 {100d * hero.PairedWins / hero.Paired:0.#}%，累计 KDA {hero.PairedKda:F2}。\n至少 8 场，胜率 ≥ 60%，累计 KDA ≥ 3.00。",
                $"Current champion · {hero.PairedWins} wins in {hero.Paired} games with known results and KDA ({100d * hero.PairedWins / hero.Paired:0.#}%). Aggregate KDA {hero.PairedKda:F2}.\nRequires 8+ games, 60%+ wins and aggregate KDA ≥ 3.00.");

        int lostMvp = games.Count(g => g.Mvp == true && g.Win == false);
        if (lostMvp >= Math.Max(3, n * .2))
            yield return Tag("尽力局常客",
                $"助手依据同队表现评出的败方 MVP 共 {lostMvp} 场。\n至少 3 场，且占 {n} 场有效对局的 20% 或以上。",
                $"Assistant-rated team MVP in {lostMvp} losses.\nRequires at least 3 such games and at least 20% of the {n} rated games.",
                games.Count(g => g.Mvp.HasValue));
        int mvp = games.Count(g => g.Mvp == true);
        if (mvp >= Math.Max(3, n * .3))
            yield return Tag("大腿选手",
                $"助手依据同队表现评出的 MVP 共 {mvp} 场，含败方 {lostMvp} 场。\n至少 3 场，且占 {n} 场有效对局的 30% 或以上。",
                $"Assistant-rated team MVP in {mvp} games, including {lostMvp} losses.\nRequires at least 3 such games and at least 30% of the {n} rated games.",
                games.Count(g => g.Mvp.HasValue));

        if (delta is >= 12 or <= -12)
        {
            double recent = games.Take(10).Average(g => g.Form);
            double earlier = games.Skip(10).Average(g => g.Form);
            yield return Tag(delta > 0 ? "状态火热" : "状态低迷",
                $"最近 10 场表现均分 {recent:0.#}，此前 {n - 10} 场 {earlier:0.#}，变化 {delta:+0.#;-0.#} 分。\n至少 15 场有效对局，均分{(delta > 0 ? "上升" : "下降")}至少 12 分。",
                $"Average game score {recent:0.#} in the latest 10 games vs {earlier:0.#} in the previous {n - 10} ({delta:+0.#;-0.#} points).\nRequires 15+ rated games and a {(delta > 0 ? "rise" : "drop")} of at least 12 points.");
        }
        if (streak is >= 3 or <= -3)
            yield return Tag(streak > 0 ? "连胜中" : "连败中",
                $"最近连续 {Math.Abs(streak)} 场{(streak > 0 ? "胜利" : "失败")}。\n从最新一场往前查最多 10 场，至少连续 3 场结果相同，结果未知时停止。",
                $"{Math.Abs(streak)} straight {(streak > 0 ? "wins" : "losses")}.\nRequires at least 3 matching results from the newest game. Stops at an unknown result or 10 games.");

        int carry = games.Count(g => g.DamageShare >= 28);
        if (carry >= n * .5)
            yield return Tag("输出核心",
                $"{carry}/{n} 场对英雄伤害占全队至少 28%。\n至少一半有效对局达到该占比。",
                $"At least 28% of team damage to champions in {carry}/{n} games.\nRequires at least half of all rated games.",
                games.Count(g => g.DamageShare.HasValue));
        int team = games.Count(g => g.ParticipationScore >= 80 && g.Contribution >= 80);
        if (team >= n * .5)
            yield return Tag("团队基石",
                $"{team}/{n} 场的参团得分和团队贡献得分均达到 80 分。\n按模式与位置计算，至少一半有效对局同时达标。",
                $"Participation and team contribution scores both reached 80 in {team}/{n} games.\nBoth role- and mode-adjusted scores must qualify in at least half of all rated games.",
                games.Count(g => g.ParticipationScore.HasValue && g.Contribution.HasValue));
        int low = games.Count(g => g.ParticipationScore < 45);
        if (low >= n * .5)
            yield return Tag("低参团",
                $"{low}/{n} 场参团得分低于 45 分。\n按模式与位置将参团率换算成分数，至少一半有效对局低于门槛。",
                $"Participation score below 45 in {low}/{n} games.\nAt least half of all rated games must fall below this role- and mode-adjusted score.",
                games.Count(g => g.ParticipationScore.HasValue));
        int deaths = games.Count(g => g.HighDeaths == true);
        if (deaths >= n * .4)
        {
            bool aram = mode is Mode.Aram or Mode.Mayhem;
            yield return Tag("高死亡",
                $"{deaths}/{n} 场单局表现低于 60 分且阵亡较多，需占有效对局的 40% 或以上。\n折算每 30 分钟，{(aram ? "大乱斗至少 19 次" : "上单或辅助至少 11 次，其他或未知位置至少 9 次")}。",
                $"High deaths and game score below 60 in {deaths}/{n} games. Requires at least 40% of all rated games.\nDeaths per 30 minutes ≥ {(aram ? "19 in ARAM" : "11 for top or support, 9 for other or unknown roles")}.",
                games.Count(g => g.HighDeaths.HasValue));
        }

        int poor = games.Count(g => g.Form < 40), strong = games.Count(g => g.Form >= 75);
        if (poor >= n * .25 && strong >= n * .25)
            yield return Tag("发挥不稳",
                $"单局表现低于 40 分的有 {poor} 场，达到 75 分的有 {strong} 场。\n两类对局各占有效对局的 25% 或以上。",
                $"{poor} games scored below 40 and {strong} scored at least 75.\nEach group must account for at least 25% of rated games.");
        if (hero.Games <= 2 && hero.KnownChampions >= 20)
            yield return Tag("英雄生疏",
                $"{hero.KnownChampions} 场英雄和战绩可查，其中 {hero.Games} 场使用当前英雄。\n至少 20 场可查，当前英雄最多 2 场。仅描述近期使用频率。",
                $"Current champion played in {hero.Games} of {hero.KnownChampions} games with champion and stats available.\nAt most 2 appearances across 20+ known games. This measures recent use only.");
    }
}
