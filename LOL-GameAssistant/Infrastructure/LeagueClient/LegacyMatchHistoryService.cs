using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Entity;
using LOL_GameAssistant.LoLApi;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>
/// 将旧 Game_Api 战绩实现收口到基础设施层的过渡适配器。
/// 取消 UI 对静态 API 的直接依赖后，再可独立替换其底层 LCU 请求实现。
/// </summary>
public sealed class LegacyMatchHistoryService : IMatchHistoryService, IProgressiveMatchHistoryService
{
    /// <summary>读取指定玩家的一页历史战绩。</summary>
    public async Task<MatchHistoryResponse?> GetPageAsync(
        string puuid,
        int beginIndex,
        int endIndex,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GameHeadModel.MatchHistoryResponse? legacy = await ReadRawAsync(puuid, beginIndex, endIndex, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return MapPage(legacy, beginIndex, endIndex);
    }

    public Task<MatchHistoryResponse?> GetPageAsync(string puuid, int beginIndex, int endIndex,
        Action<IReadOnlyList<MatchHistoryGame>>? preview, CancellationToken cancellationToken)
    {
        if (preview == null || beginIndex != 0 || endIndex != MatchDataPolicy.LiveSummaryLimit - 1)
            return GetPageAsync(puuid, beginIndex, endIndex, cancellationToken);
        return ReadLivePagesAsync((start, end, token) => ReadRawAsync(puuid, start, end, token, start == 0), preview, cancellationToken);
    }

    private static Task<GameHeadModel.MatchHistoryResponse?> ReadRawAsync(string puuid, int start, int end,
        CancellationToken token, bool preview = false) => Game_Api.GetUserGame(puuid, start.ToString(), end.ToString(), token, preview);

    internal static async Task<MatchHistoryResponse?> ReadLivePagesAsync(
        Func<int, int, CancellationToken, Task<GameHeadModel.MatchHistoryResponse?>> read,
        Action<IReadOnlyList<MatchHistoryGame>> preview, CancellationToken token)
    {
        string session = PlayerHistorySession.Key;
        int last = MatchDataPolicy.LiveSummaryLimit - 1;
        var raw = await read(0, 49, token).ConfigureAwait(false);
        CheckSession();
        // When the server ignores endIndex and already sends enough, reuse it.
        var first = MapPage(raw, 0, last);
        if (first?.Games is not { } head || head.Games.Count == 0) return first;
        int returned = head.Games.Count;
        if (returned >= MatchDataPolicy.LiveSummaryLimit ||
            head.GameCount > 0 && head.GameCount <= returned) return first;

        preview(head.Games.Take(50).ToArray());
        CheckSession();
        var rawTail = await read(returned, last, token).ConfigureAwait(false);
        CheckSession();
        if (rawTail?.Games is not { } tailMetadata || tailMetadata.GameIndexBegin > returned ||
            (tailMetadata.GameIndexBegin < returned && tailMetadata.Games is { Count: > 0 } received &&
             (long)tailMetadata.GameIndexBegin + received.Count <= returned))
            throw new IOException("LCU 未返回连续的后续战绩。");
        var tail = MapPage(rawTail, returned, last)!.Games!;
        head.Games = head.Games.Concat(tail.Games).DistinctBy(game => game.GameId).ToList();
        head.GameIndexEnd = tail.GameIndexEnd;
        head.GameCount = Math.Max(head.GameCount, tail.GameCount);
        return first;

        void CheckSession()
        {
            token.ThrowIfCancellationRequested();
            if (session != PlayerHistorySession.Key) throw new OperationCanceledException("客户端会话已变化。");
        }
    }

    private static MatchHistoryResponse? MapPage(GameHeadModel.MatchHistoryResponse? raw, int start, int end)
    {
        long mapping = HistoryTiming.Start();
        try { return LegacyMatchReadModelMapper.ToDomainPage(raw, start, end); }
        finally { HistoryTiming.End(mapping, "lcu", "map"); }
    }

    /// <summary>读取指定玩家的历史战绩集合。</summary>
    public async Task<MatchHistoryResponse?> GetAllAsync(
        string puuid,
        int maxGames = 5000,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GameHeadModel.MatchHistoryResponse? legacy = await Game_Api
            .GetAllUserGamesAsync(puuid, maxGames, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return LegacyMatchReadModelMapper.ToDomain(legacy);
    }

    /// <summary>读取指定对局的完整详情。</summary>
    public async Task<MatchDetail?> GetDetailAsync(
        long gameId,
        bool useCache = true,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GameDetailModel.GameInfo? legacy = await Game_Api.GetGameDetail(gameId, useCache, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return LegacyMatchReadModelMapper.ToDomain(legacy);
    }

    /// <summary>清空已缓存的对局详情。</summary>
    public void ClearDetailCache() => Game_Api.ClearGameDetailCache();
}