using LOL_GameAssistant.Application.Teams;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.LoLApi;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>保留既有开黑算法，战绩统一从注入的数据源读取，不再旁路调用 LCU。</summary>
public sealed class LegacyPremadeDetectionService(LOL_GameAssistant.Application.Matches.IMatchHistoryService history) : IPremadeDetectionService
{
    /// <summary>根据给定队伍成员及战绩数据判断可能的组队关系。</summary>
    public Task<PremadeDetectionResult> DetectAsync(
        IReadOnlyList<TeamMemberIdentity> teamOne,
        IReadOnlyList<TeamMemberIdentity> teamTwo,
        CancellationToken cancellationToken = default) =>
        DetectCoreAsync(teamOne, teamTwo, live: false, cancellationToken);

    public Task<PremadeDetectionResult> DetectLiveAsync(IReadOnlyList<TeamMemberIdentity> teamOne,
        IReadOnlyList<TeamMemberIdentity> teamTwo, CancellationToken cancellationToken = default) =>
        DetectCoreAsync(teamOne, teamTwo, live: true, cancellationToken);

    private async Task<PremadeDetectionResult> DetectCoreAsync(IReadOnlyList<TeamMemberIdentity> teamOne,
        IReadOnlyList<TeamMemberIdentity> teamTwo, bool live, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var gate = new SemaphoreSlim(6);
        var histories = await Task.WhenAll(teamOne.Concat(teamTwo).Where(p => !string.IsNullOrWhiteSpace(p.Puuid)).DistinctBy(p => p.Puuid).Select(async player =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                MatchHistoryResponse? page;
                if (live)
                {
                    var snapshot = await PlayerHistoryRepository.For(history).GetBatchAsync(player.Puuid,
                        cancellationToken, limit: MatchDataPolicy.LiveSummaryLimit).ConfigureAwait(false);
                    // Keep the original first-20 search window without a second network read.
                    var games = snapshot.Data?.Games?.Games;
                    page = games == null ? null : new() { Games = new() { Games = games.Take(20).ToList() } };
                }
                else page = await history.GetPageAsync(player.Puuid, 0, 19, cancellationToken).ConfigureAwait(false);
                var data = page == null ? null : Newtonsoft.Json.Linq.JObject.FromObject(page).ToObject<LOL_GameAssistant.Entity.GameHeadModel.MatchHistoryResponse>();
                return (player.Puuid, Data: data, Summaries: page?.Games?.Games);
            }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        var result = PremadeDetector.DetectCore(
            teamOne.Select(player => (player.Puuid, player.Name)).ToList(),
            teamTwo.Select(player => (player.Puuid, player.Name)).ToList(), histories.Select(row => (row.Puuid, row.Data)));

        if (result.Groups.Count == 0) return new PremadeDetectionResult([]);
        // 旧 DTO 会丢失 HasWinResult。回读原来的同批摘要，缺失或彼此冲突的胜负均保留为未知。
        // DetectCore 已排除跨区同号的对局。这里同样跳过残缺的摘要和参赛者条目。
        var summaries = histories.SelectMany(row => row.Summaries ?? [])
            .Where(game => game is { GameId: > 0 }).ToLookup(game => game.GameId);
        var groups = result.Groups.Select(group => new PremadeGroup(
            group.Index,
            group.Puuids.ToArray(),
            group.Names.ToArray(),
            group.TeamIndex, IsInferred: true)
        {
            SharedGames = group.SharedGames.Select(game =>
            {
                var records = summaries[game.GameId];
                long time = records.Select(g => g.GameCreation).DefaultIfEmpty().Max();
                var outcomes = records.Where(g => g.IsCompletedGame()).SelectMany(g => g.Participants ?? [])
                    .Where(p => p != null && p.teamId == game.TeamId && p.stats?.HasWinResult == true)
                    .Select(p => p.stats!.Win).Distinct().ToArray();
                return new SharedTeamGame(game.GameId, time, outcomes.Length == 1 ? outcomes[0] : null);
            }).OrderByDescending(game => game.CreatedAt).ThenByDescending(game => game.Id).ToArray()
        }).ToArray();
        return new PremadeDetectionResult(groups);
    }
}
