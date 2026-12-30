using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Ranked;

namespace LOL_GameAssistant.Application.LiveGame;

/// <summary>Loads each player's independent sources without making partial failures hide the roster.</summary>
public sealed class BattleOverlayService(IPlayerProfileService profiles, IRankedStatsService ranks,
    IMatchHistoryService history)
{
    private readonly BattleOverlayHistoryLoader _history = new(history);

    internal BattleOverlayPlayer Recalculate(BattleOverlayPlayer player, ActiveGameSnapshot session)
    {
        var member = player.Member;
        if (!player.HistoryLoaded || string.IsNullOrWhiteSpace(member.Puuid)) return player;
        var batch = _history.Peek(member.Puuid);
        if (batch == null && player.History.MatchesMode(session.QueueId, session.GameMode)) return player;
        batch ??= new([], false, null, false, 0, false);
        // 仓库在刷新失败时会返回缓存副本，Peek 仍可能看到同一时间戳的原始成功快照。
        if (player.HistoryFromCache && (batch.AcquiredAt == null || batch.AcquiredAt <= player.HistoryAcquiredAt))
            batch = batch with { FromCache = true, ShouldRetry = player.RetryHistory == true };
        var recalculated = WithHistory(player, session, batch);
        if (player.HistoryFromCache && batch.FromCache && player.HistoryAcquiredAt == batch.AcquiredAt &&
            (player.History.HasGaps || !recalculated.History.HasGaps))
            return recalculated;
        return recalculated.Merge(player);
    }

    private static BattleOverlayPlayer WithHistory(BattleOverlayPlayer player, ActiveGameSnapshot session, BattleHistoryBatch batch)
    {
        var member = player.Member;
        var stats = BattleHistoryStatistics.AnalyzeWindow(batch.Games, member.Puuid, member.ChampionId,
            session.QueueId, session.GameMode, MatchAnalysisSettings.Policy(), batch.FromCache, batch.MissingSummaries);
        return player with
        {
            History = stats,
            HistoryLoaded = batch.Loaded,
            HistoryComplete = batch.Complete && stats.UnknownResults == 0,
            HistoryAcquiredAt = batch.AcquiredAt,
            HistoryFromCache = batch.FromCache,
            RetryHistory = batch.ShouldRetry
        };
    }

    public async Task<BattleOverlayPlayer> GetPlayerAsync(GameTeamMember member, ActiveGameSnapshot session,
        CancellationToken cancellationToken, Action<BattleOverlayPlayer>? onUpdated = null)
    {
        if (member.IsBot || string.IsNullOrWhiteSpace(member.Puuid))
            return BattleOverlayPlayer.Create(member, member.SummonerName, null, [], session.QueueId, session.GameMode);
        string queue = session.QueueId == 440 ? RankedQueues.Flex5x5 : RankedQueues.Solo5x5;
        object sync = new();
        var current = BattleOverlayPlayer.Create(member, member.SummonerName, null, [], session.QueueId, session.GameMode) with
        {
            ProfileLoaded = false,
            RankLoaded = false,
            HistoryLoaded = false,
            HistoryComplete = false
        };
        void Publish() { if (!cancellationToken.IsCancellationRequested) onUpdated?.Invoke(current); }
        async Task LoadProfileAsync()
        {
            PlayerProfile? profile = await ReadAsync(token => profiles.GetByPuuidAsync(member.Puuid, token), cancellationToken);
            bool valid = profile?.Puuid == member.Puuid && !string.IsNullOrWhiteSpace(profile.GameName);
            lock (sync)
            {
                current = current with { Name = valid ? profile!.RiotId : member.SummonerName, ProfileLoaded = valid };
                Publish();
            }
        }
        async Task LoadRankAsync()
        {
            RankedOverview? ranked = await ReadAsync(token => ranks.GetAsync(member.Puuid, cancellationToken: token), cancellationToken);
            lock (sync)
            {
                current = current with { Rank = ranked?.GetQueue(queue), RankLoaded = ranked != null };
                Publish();
            }
        }
        async Task LoadHistoryAsync()
        {
            var recent = await _history.LoadAsync(member, session, cancellationToken);
            lock (sync)
            {
                current = WithHistory(current, session, recent);
                Publish();
            }
        }
        await Task.WhenAll(LoadProfileAsync(), LoadRankAsync(), LoadHistoryAsync());
        cancellationToken.ThrowIfCancellationRequested();
        return current;
    }

    internal static async Task<T?> ReadAsync<T>(Func<CancellationToken, Task<T?>> read, CancellationToken token,
        TimeSpan? duration = null) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(duration ?? TimeSpan.FromSeconds(15));
        try { return await read(timeout.Token).WaitAsync(timeout.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}
