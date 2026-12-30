using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.MatchAnalysis;

/// <summary>只读已取得的历史摘要。每场先换算为有上限的表现分，避免一场极端战绩左右整个窗口。</summary>
internal static partial class CompositeRating
{
    private enum Mode { Ranked, Flex, Normal, Aram, Mayhem, Arena, Other }

    internal static bool ExcludedMode(int queue, string? mode) =>
        queue is 7 or 31 or 32 or 33 or 52 or 53 or 61 or 68 or 83 or 830 or 840 or 850 or 870 or 880 or 890
            or 2000 or 2010 or 2020 or 3140 ||
        mode?.Trim().ToUpperInvariant() is "PRACTICETOOL" or "PRACTICE_TOOL" or "TFT" or "TUTORIAL" or "COOP_VS_AI";

    private static Mode GameMode(int queue, string? mode)
    {
        string type = (mode ?? "").Trim().ToUpperInvariant();
        if (queue is 2400 or 3270 || type.StartsWith("KIWI", StringComparison.Ordinal)) return Mode.Mayhem;
        if (queue is 1700 or 1710 or 1810 or 1820 or 1830 or 1840 || type is "CHERRY" or "ARENA") return Mode.Arena;
        if (queue is 65 or 67 or 450 || type == "ARAM") return Mode.Aram;
        if (queue is 4 or 6 or 41 or 42 or 410 or 420) return Mode.Ranked;
        if (queue == 440) return Mode.Flex;
        return queue is 2 or 14 or 400 or 430 or 490 || type == "CLASSIC" ? Mode.Normal : Mode.Other;
    }

    private sealed record GameForm(double Mechanics, double Form, double? Participation, double? ParticipationScore,
        double? Contribution, double? DamageShare, string Position, bool? Win, bool? HighDeaths,
        bool? Mvp, int? Placement);

    private static GameForm AnalyzeGame(MatchHistoryGame game, MatchParticipant player, Mode mode)
    {
        var s = player.stats!;
        string role = mode is Mode.Ranked or Mode.Flex or Mode.Normal ? player.Position : "";
        // 不同玩法与位置的初始参考值。辅助和前排允许更多开团死亡，战斗密集的模式提高助攻基准。
        double benchmark = mode switch
        {
            Mode.Mayhem => 5.2, Mode.Aram => 5, Mode.Arena => 3.6,
            _ => role switch { "TOP" => 3.8, "JUNGLE" => 4.2, "UTILITY" => 4, _ => 4.5 }
        };
        double ratio = ((double)s.kills + s.assists) / Math.Max(1, s.deaths);
        double mechanics = RecentModePerformanceEvaluator.GetStrictScore(ratio * 4.5 / benchmark);
        int? placement = mode == Mode.Arena && s.Placement is >= 1 and <= 8 ? s.Placement : null;
        if (placement is int place)
        {
            // 以实际名次为主。人数未知时不根据胜负猜测名次。
            double points = place switch { 1 => 100, 2 => 90, 3 => 77, 4 => 65, 5 => 49, 6 => 36, 7 => 22, _ => 10 };
            mechanics = .35 * mechanics + .65 * points;
        }

        double? participation = null, participationScore = null, damage = null, contribution = null;
        bool? mvp = null;
        if (mode != Mode.Arena && CompleteTeam(game, player) is { } team)
        {
            double kills = team.Sum(member => (double)member.kills);
            if (kills > 0 && (double)s.kills + s.assists <= kills)
            {
                participation = 100 * ((double)s.kills + s.assists) / kills;
                int target = mode is Mode.Aram or Mode.Mayhem ? 68 : role switch
                {
                    "TOP" => 40, "JUNGLE" => 55, "UTILITY" => 58, "BOTTOM" => 47, _ => 50
                };
                participationScore = Math.Clamp(70 + (participation.Value - target) * 1.25, 0, 100);
            }
            damage = Share(team, s, x => x.HasDamageResult ? x.totalDamageDealtToChampions : null);
            contribution = TeamContribution(team, s, damage, mode, role);
            var honors = MatchHonorCalculator.ForPlayer(game, player);
            if (honors.MvpEvaluated) mvp = honors.Mvp != null;
        }

        // 这里不重复计入胜负。某项无数据时其权重也退出分母。
        double form = (35 * mechanics + 15 * (participationScore ?? 0) + 15 * (contribution ?? 0)) /
            (35 + (participationScore.HasValue ? 15 : 0) + (contribution.HasValue ? 15 : 0));
        int excessive = mode is Mode.Aram or Mode.Mayhem ? 19 : role is "TOP" or "UTILITY" ? 11 : 9;
        bool? highDeaths = mode != Mode.Arena && game.GameDuration > 0
            ? s.deaths * 1800d / game.GameDuration >= excessive && form < 60
            : null;
        return new(mechanics, form, participation, participationScore, contribution, damage, role,
            s.HasWinResult ? s.Win : null, highDeaths, mvp, placement);
    }

    // 仅在确认常规 5v5 全员身份和两队阵容完整时算占比，LCU 单人摘要绝不推断为 100%。
    private static MatchParticipantStats[]? CompleteTeam(MatchHistoryGame game, MatchParticipant player)
    {
        var all = game.Participants;
        if (!game.HasFullParticipants || all.Count != 10 ||
            all.Any(p => p.participantId <= 0 || p.teamId <= 0 || p.stats?.WasAfk == true || !MatchStatisticsCalculator.ValidKda(p.stats)) ||
            all.Select(p => p.participantId).Distinct().Count() != 10 ||
            all.Select(p => p.teamId).Distinct().Count() != 2) return null;
        var team = all.Where(p => p.teamId == player.teamId).Select(p => p.stats!).ToArray();
        return team.Length == 5 ? team : null;
    }

    private static double? Share(MatchParticipantStats[] team, MatchParticipantStats player,
        Func<MatchParticipantStats, double?> value)
    {
        double total = 0;
        foreach (var member in team)
        {
            if (value(member) is not double number || number < 0) return null;
            total += number;
        }
        return total > 0 ? value(player) * 100 / total : null;
    }

    private static double? TeamContribution(MatchParticipantStats[] team, MatchParticipantStats s,
        double? damage, Mode mode, string role)
    {
        double sum = 0, weights = 0;
        void Include(double? share, double expected, int weight)
        {
            if (share == null) return;
            sum += weight * Math.Clamp(70 * share.Value / expected, 0, 100);
            weights += weight;
        }
        double? Metric(Func<MatchParticipantStats, double?> read) => Share(team, s, read);
        double? gold = Metric(x => x.HasGoldResult ? x.goldEarned : null);
        double? taken = Metric(x => x.HasDamageTakenResult ? x.totalDamageTaken : null);
        double? control = Metric(x => x.HasControlResult ? x.totalTimeCrowdControlDealt : null);
        double? vision = Metric(x => x.HasVisionResult ? x.visionScore : null);
        double? farm = Metric(x => x.HasFarmResult ? (double)x.totalMinionsKilled + x.neutralMinionsKilled : null);
        double? objectives = Metric(x => x.DamageDealtToObjectives);
        double? conversion = gold is > 0 && damage.HasValue ? damage.Value / gold.Value : null;
        if (mode is Mode.Aram or Mode.Mayhem)
        {
            Include(damage, 20, 55);
            Include(taken, 20, 20);
            Include(control, 20, 15);
            Include(Metric(x => x.HasHealResult ? x.totalHeal : null), 20, 10);
        }
        else switch (role)
        {
            case "TOP":
                Include(damage, 20, 30); Include(taken, 24, 25); Include(gold, 21, 20);
                Include(farm, 23, 15); Include(objectives, 20, 10);
                break;
            case "JUNGLE":
                Include(objectives, 30, 35); Include(damage, 18, 25); Include(control, 20, 20); Include(vision, 18, 20);
                break;
            case "MIDDLE":
                Include(damage, 24, 40); Include(conversion, 1.1, 25); Include(farm, 24, 20); Include(control, 20, 15);
                break;
            case "BOTTOM":
                Include(damage, 26, 40); Include(conversion, 1.1, 20); Include(farm, 26, 25); Include(objectives, 25, 15);
                break;
            case "UTILITY":
                Include(vision, 32, 45); Include(control, 25, 30);
                Include(Metric(x => x.HasHealResult ? x.totalHeal : null), 20, 15); Include(taken, 20, 10);
                break;
            default:
                // 未知分路时比较贡献突出的维度，避免以补刀量或纯伤害判定辅助。
                var strengths = new[] { damage, vision, taken, control, objectives }.OfType<double>()
                    .OrderDescending().Take(2).ToArray();
                foreach (var share in strengths) Include(share, 24, 1);
                break;
        }
        return weights > 0 ? sum / weights : null;
    }
}
