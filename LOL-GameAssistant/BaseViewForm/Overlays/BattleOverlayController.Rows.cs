using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed partial class BattleOverlayController
{
    private static bool CanReadHistory(BattleBoardRow row) =>
        !row.Member.IsBot && !string.IsNullOrWhiteSpace(row.Member.Puuid);

    private static string PlayerName(BattleBoardRow row)
    {
        string name = string.IsNullOrWhiteSpace(row.Player?.Name) ? row.Member.SummonerName : row.Player.Name;
        if (string.IsNullOrWhiteSpace(name)) name = row.Live?.RiotId ?? "";
        return string.IsNullOrWhiteSpace(name) ? "—" : name;
    }

    private string HeroName(BattleBoardRow row)
    {
        string? hero = row.Member.ChampionId > 0 ? _champions?.GetDisplayName(row.Member.ChampionId) : null;
        if (string.IsNullOrWhiteSpace(hero)) hero = row.Live?.ChampionName;
        return string.IsNullOrWhiteSpace(hero) ? "—" : hero;
    }

    private void DrawDetailedRow(BoardCanvas c, BattleBoardRow row, BattleParty? party,
        BattleEncounter? encounter, Color accent)
    {
        // 524 × 110。分开玩家近况、指定英雄样本和按玩家计算的六维分。
        DrawPortrait(c, row, accent, 10, 5, 36);
        DrawIdentity(c, row, party, 55, 3, 269, false);
        c.Text(Season(row, false), 55, 22, 271, 20, 11.5f, c.Soft);
        DrawRecent(c, row, 334, 3);
        c.Fill(454, 8, 1, 30, c.Rule);
        DrawScore(c, row, 458, 2, false);
        DrawHeroSample(c, row);
        DrawEvidence(c, row, encounter, 10, 63, 504);
        c.Fill(10, 85, 504, 1, c.Rule);
        DrawAxes(c, row, 10, 86, 504, accent, false);
    }

    private void DrawQuickRow(BoardCanvas c, BattleBoardRow row, BattleParty? party,
        BattleEncounter? encounter, Color accent, int width)
    {
        DrawPortrait(c, row, accent, 8, 4, 31);
        // 段位右对齐，较短的段位把横向空间留给英雄名和组队标记。
        string rank = Season(row, true);
        float rankWidth = Math.Min(103, c.Measure(rank, 11, true) + 3);
        float recentWidth = UiLanguage.IsEnglish ? 82 : 76;
        float recentX = width - 47 - recentWidth;
        float rankX = recentX - 5 - rankWidth;
        DrawIdentity(c, row, party, 46, 0, rankX - 52, true);
        c.Text(rank, rankX, 0, rankWidth, 20, 11, c.Soft, true, StringAlignment.Far);
        c.Text(RecentText(row, true), recentX, 0, recentWidth, 20, 11.5f, c.Soft, true, StringAlignment.Center);
        DrawScore(c, row, width - 47, 0, true);
        var data = row.Player?.History.Intel;
        string sample = HeroRecord(row, true);
        string text = Local("本英雄 ", "Pick ") + sample;
        float span = Math.Min(202, c.Measure(text, 11.5f, true) + 6);
        c.Text(text, 46, 18, span, 19, 11.5f, c.Ink, true);
        string fact = Evidence(row);
        if (data is { Frequent: true } && row.Player?.HistoryFromCache == false)
            fact = Local("常用", "Main") + (fact.Length > 0 ? " · " + fact : "");
        string met = EncounterText(encounter, true);
        if (met.Length > 0) fact = met + (fact.Length > 0 ? " · " + fact : "");
        c.Text(fact, 46 + span, 18, width - span - 54, 19, 11.5f, c.Soft, align: StringAlignment.Far);
        DrawAxes(c, row, 8, 37, width - 16, accent, true);
    }

    private void DrawPortrait(BoardCanvas c, BattleBoardRow row, Color accent, int x, int y, int size)
    {
        _icons.TryGetValue(row.Member.ChampionId, out var icon);
        c.Portrait(icon, x, y, size, row.Self ? c.Mine : accent);
    }

    private void DrawIdentity(BoardCanvas c, BattleBoardRow row, BattleParty? party,
        float x, float y, float width, bool quick)
    {
        float right = x + width;
        float size = quick ? 12.5f : 14.5f;
        string hero = HeroName(row);
        string me = row.Self ? Local("我", "Me") : "";
        string group = party == null ? "" : PartyText(party, true);
        float selfSpan = row.Self ? Math.Min(34, c.Measure(me, 11.5f, true) + 12) + 5 : 0;
        float groupSpan = party == null ? 0 : Math.Min(c.Measure(group, 11.5f, true) + 17, width - selfSpan - 66);
        float available = width - selfSpan - groupSpan - 3;
        float heroWidth = Math.Min(available - Math.Min(44, available * .42f), c.Measure(hero, size, true) + 3);
        c.Text(hero, x, y, heroWidth, 20, size, row.Self ? c.Mine : c.Ink, true);
        x += heroWidth + 3;
        if (row.Self) x += DrawBadge(c, me, x, y + 1, c.Mine, selfSpan - 5);
        if (party != null) x += DrawBadge(c, group, x, y + 1, PartyColor(c, party), groupSpan - 5);
        c.Text(PlayerName(row), x, y, right - x, 20, quick ? 11.5f : 12, c.Muted);
    }

    internal static string Season(BattleBoardRow row, bool quick)
    {
        if (row.Member.IsBot) return Local("机器人", "Bot");
        var rank = row.Player?.Rank;
        bool en = UiLanguage.IsEnglish;
        if (rank == null) return Local("段位 —", "Rank —");
        string division = RankedDisplayFormatter.FormatCompact(rank, en);
        if (quick) return division;
        if (rank is not { HasWinLossRecord: true, TotalGames: > 0 } || rank.Wins < 0 || rank.Losses < 0)
            return RankText(rank, en) + Local("   ·   赛季 —", "   ·   Season —");
        return Local($"{division}   ·   赛季 {rank.TotalGames}场 {rank.Wins}胜  {rank.WinRate:0.#}%",
            $"{division}   ·   Season {rank.TotalGames}G {rank.Wins}W  {rank.WinRate:0.#}%");
    }

    private static void DrawScore(BoardCanvas c, BattleBoardRow row, int x, int y, bool quick)
    {
        var rating = BattleBrief.Rating(row);
        string score = rating?.Score.ToString() ?? "—";
        string label = rating?.IsComposite == false ? "KDA" : Local("综合", "Form");
        var color = rating?.Score >= 85 ? c.Teal : rating == null ? c.Muted : c.Ink;
        if (rating != null)
        {
            var tint = Color.FromArgb(c.Dark ? 37 : 24, rating.Score >= 85 ? c.Teal : c.Muted);
            if (quick) c.Pill(x + 3, y + 2, 36, 16, tint);
            else c.Pill(x + 6, y + 1, 48, 24, tint);
        }
        if (quick)
        {
            c.Text(score, x, y, 42, 20, 13, color, true, StringAlignment.Center);
            return;
        }
        c.Text(score, x, y, 60, 26, 18, color, true, StringAlignment.Center);
        c.Text(label, x, y + 25, 60, 16, 11, c.Muted, align: StringAlignment.Center);
    }

    private static void DrawRecent(BoardCanvas c, BattleBoardRow row, int x, int y)
    {
        var results = row.Player?.History.Intel?.Recent;
        if (results == null && row.Player is { HistoryLoaded: true, History.Intel: null } legacy)
            results = legacy.RecentResults.Take(BattleHistoryStatistics.RecentLimit).Select(win => (bool?)win).ToArray();
        c.Text(RecentText(row, false), x, y, 113, 20, 11.5f, c.Soft, true, StringAlignment.Center);
        // 最新一场在最右侧。未知胜负保留槽位，不能跨过它拼接连胜。
        for (int i = 0; i < BattleHistoryStatistics.RecentLimit; i++)
        {
            bool? win = results != null && i < results.Count ? results[i] : null;
            int height = win == true ? 12 : win == false ? 6 : 2;
            int slot = BattleHistoryStatistics.RecentLimit - 1 - i;
            c.Pill(x + 3 + slot * 11, y + 34 - height, 8, height, win == true ? c.Teal : win == false ? c.Red : c.Rule);
        }
    }

    internal static string RecentText(BattleBoardRow row, bool quick)
    {
        if (!CanReadHistory(row)) return "—";
        var player = row.Player;
        if (player?.HistoryLoaded != true)
            return player?.RetryHistory == null ? Local("读取中…", "Loading…") : Local("暂不可用", "Unavailable");
        var intel = player.History.Intel;
        if (intel == null && player.History.RecentGames > 0)
            return Local($"参考 {player.History.RecentWins}胜{player.History.RecentLosses}负",
                $"Ref {player.History.RecentWins}W {player.History.RecentLosses}L");
        if (intel == null || intel.Reference) return Local("仅供参考", "Reference");
        int n = intel.Recent.Count;
        if (n == 0) return Local("暂无样本", "No games");
        int wins = intel.Recent.Count(r => r == true), losses = intel.Recent.Count(r => r == false);
        if (wins + losses == 0) return Local("胜负未知", "No results");
        string scope = quick ? "" : Local($"近{n}  ", $"Last {n}  ");
        return scope + Local($"{wins}胜{losses}负", $"{wins}W {losses}L") + (wins + losses < n ? " *" : "");
    }

    private static void DrawHeroSample(BoardCanvas c, BattleBoardRow row)
    {
        var intel = row.Player?.History.Intel;
        c.Text(Local("本英雄", "Pick"), 10, 41, 43, 21, 12, c.Muted);
        string record = HeroRecord(row, false);
        float width = Math.Min(255, c.Measure(record, 13, true) + 8);
        c.Text(record, 55, 41, width, 21, 13, c.Ink, true);
        if (!CanReadHistory(row) || row.Player?.HistoryLoaded != true || row.Member.ChampionId <= 0 ||
            intel is not { HeroGames: > 0, Reference: false }) return;
        if (intel.HeroKnown >= 10 && intel.HeroKnown == intel.HeroGames)
        {
            double rate = 100d * intel.HeroWins / intel.HeroKnown;
            c.Text($"{rate:0.#}%", 55 + width, 41, 55, 21, 13,
                rate >= 60 && !row.Player.HistoryFromCache && intel.HeroSlice?.CanDescribe == true ? c.Teal : c.Soft, true);
            width += 57;
        }
        if (intel.HeroKda is double kda && intel.HeroKdaGames >= 5)
        {
            string denominator = intel.HeroKdaGames == intel.HeroGames ? "" : Local($" ({intel.HeroKdaGames}场)", $" ({intel.HeroKdaGames}G)");
            c.Text($"KDA {kda:0.00}{denominator}", 55 + width, 41, 328 - width, 21, 12, c.Soft);
        }
        if (intel.HeroLastPlayed is long last)
        {
            string date = DateTimeOffset.FromUnixTimeMilliseconds(last).ToLocalTime().ToString("MM-dd HH:mm");
            c.Text(Local($"上次 {date}", $"Last {date}"), 386, 41, 128, 21, 11.5f,
                c.Muted, align: StringAlignment.Far);
        }
    }

    internal static string HeroRecord(BattleBoardRow row, bool quick)
    {
        if (!CanReadHistory(row) || row.Member.ChampionId <= 0 || row.Player is not { HistoryLoaded: true } player) return "—";
        // 旧版统计没有逐局证据，只沿用已知胜负数，不反推熟练度或补算六维。
        if (player.History.Intel == null && player.ChampionGames > 0)
            return Local($"参考 {player.ChampionGames}场 {player.ChampionWins}胜",
                $"Ref {player.ChampionGames}G {player.ChampionWins}W");
        if (player.History.Intel is not { Reference: false } intel) return "—";
        if (intel.HeroGames == 0)
            return intel.ModeGames > 0 && intel.ModeGames == intel.KnownPicks && player.History.Profile?.MissingSummaries == 0
                ? Local($"近 {intel.ModeGames} 场未使用", $"No picks in {intel.ModeGames} games") : "—";
        if (intel.HeroKnown == 0)
            return Local($"{intel.HeroGames}场 · 胜负未知", $"{intel.HeroGames}G · No results");
        if (intel.HeroKnown != intel.HeroGames)
            return Local($"{intel.HeroGames}场 · {intel.HeroKnown}场已知 {intel.HeroWins}胜",
                $"{intel.HeroGames}G · {intel.HeroWins}W in {intel.HeroKnown} known");
        string record = Local($"{intel.HeroGames} 场 {intel.HeroWins} 胜", $"{intel.HeroGames}G {intel.HeroWins}W");
        if (quick && intel.HeroKnown >= 10) record += $" · {100d * intel.HeroWins / intel.HeroKnown:0.#}%";
        return record;
    }

    private static void DrawEvidence(BoardCanvas c, BattleBoardRow row, BattleEncounter? encounter,
        float x, int y, int width)
    {
        var player = row.Player;
        var intel = player?.History.Intel;
        string evidence = Evidence(row);
        string met = EncounterText(encounter, false);
        float reserve = met.Length == 0 ? 0 : Math.Min(170, c.Measure(met, 11.5f) + 10);
        float end = x + width;
        if (intel is { IsCached: false, Reference: false } && player is { HistoryLoaded: true, HistoryFromCache: false })
        {
            var rating = BattleBrief.Rating(row);
            if (intel.HeroSlice?.CanDescribe == true && rating?.Tags.Contains("绝活哥") == true)
                x += DrawBadge(c, intel.Frequent ? Local("常用强项", "Main pick") : Local("本英雄突出", "Strong pick"), x, y, c.Teal, 94);
            else if (intel.Frequent) x += DrawBadge(c, Local("常用", "Main"), x, y, c.Blue, 70);
            if (intel.Streak >= 3)
                x += DrawBadge(c, Local($"{intel.Streak} 连胜", $"{intel.Streak} wins"), x, y, c.Teal, 96);
            else if (intel.Streak <= -3)
                x += DrawBadge(c, Local($"{-intel.Streak} 连败", $"{-intel.Streak} losses"), x, y, c.Red, 96);
            else if (rating is { Confidence: "中" or "高" } && end - x - reserve - c.Measure(evidence, 12) >= 104)
            {
                string? tag = rating.Tags.Select(name => name switch
                {
                    "大腿选手" => Local("多次队内最佳", "Top form"),
                    "输出核心" => Local("输出核心", "Carry"),
                    "团队基石" => Local("团队贡献", "Teamplay"),
                    "状态火热" => Local("表现回升", "Form up"),
                    "状态低迷" => Local("表现回落", "Form down"),
                    _ => null
                }).FirstOrDefault(t => t != null);
                if (tag != null) x += DrawBadge(c, tag, x, y, c.Soft, 96);
            }
        }
        bool muted = player?.HistoryFromCache == true || intel?.HeroSlice?.CanDescribe != true;
        c.Text(evidence, x, y - 1, end - reserve - x, 20, 12, muted ? c.Muted : c.Soft);
        if (reserve > 0)
            c.Text(met, end - reserve, y - 1, reserve, 20, 11.5f, c.Soft, align: StringAlignment.Far);
    }

    internal static string Evidence(BattleBoardRow row)
    {
        if (!CanReadHistory(row)) return Local("无法核实玩家身份", "No verified history");
        var player = row.Player;
        if (player?.HistoryLoaded != true)
            return player?.RetryHistory == null ? Local("正在读取历史战绩…", "Reading history…") : Local("战绩暂不可用", "History unavailable");
        var data = player.History.Intel;
        if (player.HistoryFromCache || data?.IsCached == true) return Local("缓存战绩 · 暂不评价", "Cached history · not rated");
        if (data is not { Reference: false }) return Local("仅有参考战绩 · 暂不评价", "Reference games only");
        if (data.ModeGames == 0) return Local("暂无同模式战绩", "No recent games in this mode");
        if (data.Pattern is { } pattern)
        {
            string label = pattern.Pattern switch
            {
                TeamPattern.DamageConversion => Local("伤害占比高于经济", "Damage above gold share"),
                TeamPattern.VisionControl => Local("视野与控制突出", "Vision & control"),
                TeamPattern.FrontlineControl => Local("承伤与控制突出", "Tanking & control"),
                TeamPattern.Objectives => Local("目标贡献与参团突出", "Objectives & participation"),
                TeamPattern.Healing => Local("治疗与参团突出", "Healing & participation"),
                _ => ""
            };
            return $"{label} · {pattern.Matches}/{pattern.Available}{Local(" 场", " games")}";
        }
        if (data.ParticipationHits is int hits)
            return Local($"参团率 ≥60% · {hits}/{data.ParticipationGames} 场",
                $"60%+ participation · {hits}/{data.ParticipationGames}");
        if (data.HeroGames == 0)
            return data.KnownPicks < data.ModeGames || player.History.Profile?.MissingSummaries > 0
                ? Local("英雄记录不完整", "Incomplete pick history")
                : Local("缺少本英雄样本", "No recent games on this pick");
        return data.HeroSlice?.Limit switch
        {
            ProfileLimit.TooFew => Local("本英雄样本不足", "Too few games on this pick"),
            ProfileLimit.LowCoverage => Local("本英雄完整战绩占比不足", "Incomplete history on this pick"),
            ProfileLimit.SinglePeriod => Local("本英雄战绩不足 3 天", "Pick history covers fewer than 3 days"),
            ProfileLimit.Outdated => Local("近 30 天无本英雄完整战绩", "No recent complete games on this pick"),
            _ when data.KnownPicks == data.ModeGames && player.History.Profile?.MissingSummaries == 0 =>
                Local($"近期选用 {data.HeroGames}/{data.ModeGames} 场", $"Played in {data.HeroGames}/{data.ModeGames} games"),
            _ => Local("暂无明显特征", "No clear pattern")
        };
    }

    private static string EncounterText(BattleEncounter? encounter, bool quick)
    {
        if (encounter == null) return "";
        string count = Local($"相遇 {encounter.Count} 次", $"Met {encounter.Count}×");
        if (quick || encounter.Allies == null) return count;
        return count + (encounter.Allies.Value ? Local(" · 上次队友", " · last ally") : Local(" · 上次对手", " · last foe"));
    }

    private static readonly string[] AxisNames = ["输出", "生存", "发育", "团战", "资源", "稳定"];
    private static readonly string[] AxisNamesEn = ["Dmg", "Surv", "Farm", "Fight", "Obj", "Stab"];
    private static void DrawAxes(BoardCanvas c, BattleBoardRow row, float x, float y, float width, Color accent, bool quick)
    {
        var stats = row.Player is { HistoryLoaded: true, HistoryFromCache: false } p ? p.History.Performance : null;
        float gap = quick ? 7 : 10;
        float cell = (width + gap) / 6;
        int best = -1, known = 0;
        if (stats != null)
            for (int i = 0; i < 6; i++)
                if (stats[i] is int value) { best = Math.Max(best, value); known++; }
        float labelWidth = UiLanguage.IsEnglish ? 30 : 25;
        float track = Math.Max(0, cell - gap - labelWidth - 24);
        int height = quick ? 18 : 20;
        float trackY = y + height / 2f - 2;
        for (int i = 0; i < 6; i++)
        {
            float start = x + cell * i;
            int? score = stats?[i];
            bool leading = known > 1 && score == best;
            var color = leading ? c.Teal : c.Soft;
            c.Text(Local(AxisNames[i], AxisNamesEn[i]), start, y, labelWidth, height, 11, leading ? c.Teal : c.Muted);
            if (track > 0)
            {
                c.Pill(start + labelWidth, trackY, track, 4, c.Rule);
                if (score is > 0)
                    c.Pill(start + labelWidth, trackY, Math.Min(track, Math.Max(1, track * score.Value / 100f)),
                        4, leading ? c.Teal : accent);
            }
            c.Text(score?.ToString() ?? "—", start + cell - gap - 22, y, 22, height, 11, score == null ? c.Muted : color,
                leading, StringAlignment.Far);
        }
    }
}
