using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.MatchAnalysis;

namespace LOL_GameAssistant.Domain.LiveGame;

/// <summary>单场弹窗快照。玩家、分路、同队证据都按本局身份关联，不按绘制行号关联。</summary>
internal sealed record BattleBrief(BattleBoard Board, BattleParties Parties,
    IReadOnlyDictionary<string, BattleEncounter> Encounters)
{
    internal static BattleBrief Build(ActiveGameSnapshot session, IReadOnlyList<LiveScoreboardPlayer>? live,
        string? account, Func<GameTeamMember, BattleOverlayPlayer?> lookup, DateTimeOffset now)
    {
        var board = BattleBoard.Build(session, live, account, lookup);
        var rows = board.Blue.Rows.Concat(board.Red.Rows).ToArray();
        var unique = rows.Where(r => !r.Member.IsBot && !string.IsNullOrWhiteSpace(r.Member.Puuid))
            .GroupBy(r => r.Member.Puuid, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        BattleIntel? Recent(GameTeamMember member)
        {
            if (string.IsNullOrWhiteSpace(member.Puuid) || !unique.TryGetValue(member.Puuid, out var row) ||
                row.Player is not { HistoryLoaded: true, HistoryFromCache: false } player ||
                player.History.Profile?.MissingSummaries > 0 ||
                player.History.Intel is not { IsCached: false } data || data.Puuid != member.Puuid) return null;
            return data;
        }
        var parties = BattleParties.Build(session, m => Recent(m)?.Encounters, now);
        var encounters = new Dictionary<string, BattleEncounter>(StringComparer.Ordinal);
        if (account != null && unique.TryGetValue(account, out var self) && self.Self &&
            Recent(self.Member) is { } mine)
        {
            foreach (var row in unique.Values)
            {
                if (row.Self || Recent(row.Member) is not { } peer) continue;
                if (BattleIntel.Compare(mine, peer, session.GameId) is { } match)
                    encounters.Add(row.Member.Puuid, match);
            }
        }
        return new(board, parties, encounters);
    }

    internal static RecentModePerformanceAssessment? Rating(BattleBoardRow row) =>
        row.Player is { HistoryLoaded: true, HistoryFromCache: false,
            History.OverlayRating: { HasEnoughSample: true, UsesAllModes: false, IsReferenceOnly: false } rating }
            && !row.Member.IsBot ? rating : null;

    // 只提示有充分本英雄样本的高表现玩家。只有一名候选或并列最高时不作队内比较。
    internal static BattleBoardRow? Focus(BattleBoardTeam team)
    {
        var candidates = team.Rows.Where(row => !row.Self && !row.Member.IsBot &&
            Rating(row) is { IsComposite: true, Confidence: "高" or "中" } &&
            row.Player?.History.Intel?.HeroSlice?.CanDescribe == true)
            .OrderByDescending(row => Rating(row)!.Score).Take(2).ToArray();
        return candidates.Length == 2 && Rating(candidates[0])!.Score >= 80 &&
            Rating(candidates[0])!.Score > Rating(candidates[1])!.Score ? candidates[0] : null;
    }
}
