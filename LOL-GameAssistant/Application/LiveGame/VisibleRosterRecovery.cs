using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;

namespace LOL_GameAssistant.Application.LiveGame;

internal static class VisibleRosterRecovery
{
    internal static bool Incomplete(ActiveGameSnapshot roster) =>
        IncompleteTeam(roster.TeamOne, roster.ExpectedPlayersPerTeam) ||
        IncompleteTeam(roster.TeamTwo, roster.ExpectedPlayersPerTeam);

    private static bool IncompleteTeam(IReadOnlyList<GameTeamMember> team, int expected) =>
        team.Count == 0 || team.Count < expected || team.Any(m => !m.IsBot && string.IsNullOrWhiteSpace(m.Puuid));

    internal static (string Name, string Tag)? SplitRiotId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        int mid = id.LastIndexOf('#');
        if (mid <= 0 || mid == id.Length - 1 || id.IndexOf('#') != mid) return null;
        string name = id[..mid].Trim(), tag = id[(mid + 1)..].Trim();
        return name.Length != 0 && tag.Length != 0 ? (name, tag) : null;
    }

    internal static async Task<ActiveGameSnapshot?> ResolveAsync(ActiveGameSnapshot roster, string? self, string? selfRiotId,
        IReadOnlyList<LiveScoreboardPlayer> scores, IPlayerProfileService profiles, CancellationToken token)
    {
        // Never guess a team from list order or from an anonymous champion-select slot.
        // A verified local player ties the visible in-game scoreboard to the LCU roster.
        if (roster.GameId <= 0 || string.IsNullOrWhiteSpace(self) || SplitRiotId(selfRiotId) == null ||
            scores.Count is < 2 or > 10 ||
            scores.Any(p => p.Team is not ("ORDER" or "CHAOS"))) return null;
        bool blue = roster.TeamOne.Any(p => p.Puuid == self);
        bool red = roster.TeamTwo.Any(p => p.Puuid == self);
        if (blue == red || scores.Count(p => !p.IsBot &&
            string.Equals(p.RiotId, selfRiotId, StringComparison.OrdinalIgnoreCase)) != 1) return null;
        if (!scores.Any(p => p.Team == (blue ? "ORDER" : "CHAOS") &&
            string.Equals(p.RiotId, selfRiotId, StringComparison.OrdinalIgnoreCase))) return null;

        var unique = scores.Where(p => !p.IsBot && SplitRiotId(p.RiotId) != null)
            .GroupBy(p => p.RiotId, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .Select(g => g.Single()).ToArray();
        var ids = roster.TeamOne.Concat(roster.TeamTwo).Where(m => !string.IsNullOrWhiteSpace(m.Puuid))
            .Select(m => m.Puuid).ToHashSet(StringComparer.Ordinal);
        var knownNames = roster.TeamOne.Concat(roster.TeamTwo)
            .Where(m => !string.IsNullOrWhiteSpace(m.Puuid) && SplitRiotId(m.SummonerName) != null)
            .Select(m => m.SummonerName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        knownNames.Add(selfRiotId!);
        var candidates = unique.Where(p => !knownNames.Contains(p.RiotId) &&
            (p.Team == "ORDER" ? IncompleteTeam(roster.TeamOne, roster.ExpectedPlayersPerTeam)
                : IncompleteTeam(roster.TeamTwo, roster.ExpectedPlayersPerTeam))).ToArray();

        using var gate = new SemaphoreSlim(3);
        var found = await Task.WhenAll(candidates.Select(async score =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var id = SplitRiotId(score.RiotId)!.Value;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                var profile = await profiles.FindByRiotIdAsync(id.Name, id.Tag, deadline.Token)
                    .WaitAsync(deadline.Token).ConfigureAwait(false);
                return (score, Profile: profile != null && !string.IsNullOrWhiteSpace(profile.Puuid) &&
                    string.Equals(profile.RiotId, score.RiotId, StringComparison.OrdinalIgnoreCase) ? profile : null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return (score, Profile: null); }
            catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or OperationCanceledException)
            { return (score, Profile: null); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        IReadOnlyList<GameTeamMember> Merge(IReadOnlyList<GameTeamMember> old, string side)
        {
            int max = scores.Count(p => p.Team == side);
            if (roster.ExpectedPlayersPerTeam > 0) max = Math.Min(max, roster.ExpectedPlayersPerTeam);
            var team = old.ToList();
            foreach (var (score, profile) in found.Where(p => p.score.Team == side && p.Profile != null))
            {
                int empty = team.FindIndex(m => !m.IsBot && string.IsNullOrWhiteSpace(m.Puuid) &&
                    string.Equals(m.SummonerName, score.RiotId, StringComparison.OrdinalIgnoreCase));
                // Anonymous slots are not mapped to champions or positions by ordinal.
                if (empty < 0) empty = team.FindIndex(m => !m.IsBot && string.IsNullOrWhiteSpace(m.Puuid));
                if (empty < 0 && team.Count >= max) break;
                if (!ids.Add(profile!.Puuid)) continue;
                var member = new GameTeamMember { Puuid = profile.Puuid, SummonerName = score.RiotId };
                if (empty >= 0) team[empty] = member;
                else team.Add(member);
            }
            return team;
        }
        var first = Merge(roster.TeamOne, "ORDER");
        var second = Merge(roster.TeamTwo, "CHAOS");
        if (first.SequenceEqual(roster.TeamOne) && second.SequenceEqual(roster.TeamTwo)) return null;
        return new() { GameId = roster.GameId, Phase = roster.Phase, GameMode = roster.GameMode, QueueId = roster.QueueId,
            ExpectedPlayersPerTeam = roster.ExpectedPlayersPerTeam, TeamOne = first, TeamTwo = second };
    }
}
