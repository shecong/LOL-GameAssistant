using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.LoLApi
{
    /// <summary>
    /// Game_Api 战绩部分：比赛记录与单场对局详情（带内存缓存）。
    /// </summary>
    public static partial class Game_Api
    {
        private static readonly object DetailCacheSync = new();
        private static long _detailCacheGeneration;
        private static string? _detailCacheContext;

        internal static (int Entries, long Bytes) MeasureGameDetailCache()
        {
            lock (DetailCacheSync)
                return (DetailCache.Count, DetailCache.Values.Sum(value => (long)System.Text.Encoding.UTF8.GetByteCount(Newtonsoft.Json.JsonConvert.SerializeObject(value))));
        }

        /// <summary>
        /// 获取指定召唤师的比赛记录（支持本地分页区间）。
        /// </summary>
        public static async Task<GameHeadModel.MatchHistoryResponse?> GetUserGame(string? puuid, string? begIndex = null, string? endIndex = null,
            CancellationToken cancellationToken = default, bool preferRosterPreview = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(puuid)) return null;
            bool largeBatch = !int.TryParse(endIndex, out int end) ||
                end - (int.TryParse(begIndex, out int begin) ? begin : 0) + 1 >= 100;
            return await MatchHistoryRequestPolicy.Shared.ExecuteAsync(
                token => ReadUserGamePageAsync(puuid, begIndex, endIndex, token), cancellationToken,
                requestTimeout: largeBatch ? MatchDataPolicy.SummaryTimeout : null,
                preferRosterPreview: preferRosterPreview).ConfigureAwait(false);
        }

        private static async Task<GameHeadModel.MatchHistoryResponse?> ReadUserGamePageAsync(
            string puuid, string? begIndex, string? endIndex, CancellationToken cancellationToken)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                HttpClientHelper client = new HttpClientHelper();
                long responseStarted = HistoryTiming.Start();
                Stream? body;
                try
                {
                    body = await client.GetRequiredAsync(
                        $"/lol-match-history/v1/products/lol/{puuid}/matches?begIndex={begIndex ?? "0"}&endIndex={endIndex ?? "9999"}",
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                finally { HistoryTiming.End(responseStarted, "lcu", "response"); }
                using Stream? responseStream = body;
                cancellationToken.ThrowIfCancellationRequested();
                if (responseStream == null) return null;
                long parsing = HistoryTiming.Start();
                try
                {
                    return await responseStream.ReadAsJsonAsync<GameHeadModel.MatchHistoryResponse>(cancellationToken)
                        .ConfigureAwait(false);
                }
                finally { HistoryTiming.End(parsing, "lcu", "read-and-parse"); }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                RuntimeDiagnostics.Report("战绩列表", "请求取消或超时",
                    $"范围 {begIndex ?? "0"}–{endIndex ?? "9999"}，请求 {elapsed.ElapsedMilliseconds}ms。");
                throw;
            }
            catch (Exception error)
            {
                RuntimeDiagnostics.Report("战绩列表", "请求失败",
                    $"范围 {begIndex ?? "0"}–{endIndex ?? "9999"}，请求 {elapsed.ElapsedMilliseconds}ms：{error.Message}");
                throw;
            }
        }

        /// <summary>
        /// 分页拉取指定玩家的全部对局（LCU 单次请求通常有数量上限，按 100 场一页循环，
        /// 直到取满 gameCount 或返回不足一页为止）。
        /// </summary>
        /// <param name="puuid">玩家 puuid。</param>
        /// <param name="maxGames">安全上限，防止异常数据导致无限循环。</param>
        public static async Task<GameHeadModel.MatchHistoryResponse?> GetAllUserGamesAsync(
            string? puuid,
            int maxGames = 5000,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(puuid)) return null;

            var merged = new GameHeadModel.MatchHistoryResponse
            {
                Games = new GameHeadModel.GamesContainer
                {
                    Games = new List<GameHeadModel.GameInfo>()
                }
            };

            const int pageSize = 100;
            int begIndex = 0;
            int total = -1;
            var seenIds = new HashSet<long>();

            while (begIndex < maxGames)
            {
                int endIndex = begIndex + pageSize - 1;
                var page = await GetUserGame(puuid, begIndex.ToString(), endIndex.ToString(), cancellationToken).ConfigureAwait(false);
                var games = page?.Games?.Games;
                if (games == null)
                    throw new InvalidOperationException("战绩列表读取中断，无法保证结果完整。");
                if (games.Count == 0)
                {
                    if (total > begIndex) throw new InvalidOperationException("战绩列表提前结束，无法保证结果完整。");
                    break;
                }

                var newGames = games.Where(game => seenIds.Add(game.GameId)).ToList();
                if (newGames.Count == 0)
                    throw new InvalidOperationException("战绩分页返回重复数据，无法保证结果完整。");
                merged.Games.Games.AddRange(newGames);
                total = Math.Max(total, page!.Games!.GameCount);
                begIndex += games.Count;

                // 返回不足一页，或已取满总场数时结束
                if (games.Count < pageSize || (total > 0 && begIndex >= total)) break;
            }

            merged.Games.GameCount = merged.Games.Games.Count;
            if (total > begIndex)
                throw new InvalidOperationException($"战绩只读取到 {begIndex}/{total} 场，无法保证结果完整。");
            return merged;
        }

        /// <summary>
        /// 获取单场对局详情（long 重载，带缓存）。
        /// </summary>
        public static async Task<GameDetailModel.GameInfo?> GetGameDetail(long gameId, bool useCache = true,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long generation;
            lock (DetailCacheSync)
            {
                string context = PlayerHistorySession.Key;
                if (_detailCacheContext != context)
                {
                    _detailCacheContext = context;
                    _detailCacheGeneration++;
                    DetailCache.Clear();
                }
                generation = _detailCacheGeneration;
                if (useCache && DetailCache.TryGetValue(gameId, out var cached)) return cached;
            }
            HttpClientHelper client = new HttpClientHelper();
            using Stream? responseStream = await client.GetRequiredAsync($"/lol-match-history/v1/games/{gameId}",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (responseStream == null) return null;
            GameDetailModel.GameInfo? game = await responseStream.ReadAsJsonAsync<GameDetailModel.GameInfo>(cancellationToken)
                .ConfigureAwait(false);
            if (game != null)
            {
                lock (DetailCacheSync)
                {
                    if (generation != _detailCacheGeneration) return game;
                    if (DetailCache.Count >= DetailCacheMax) DetailCache.Clear();
                    DetailCache[gameId] = game;
                }
            }
            return game;
        }

        /// <summary>
        /// 清空对局详情缓存（切换查询对象时调用）。
        /// </summary>
        public static void ClearGameDetailCache()
        {
            lock (DetailCacheSync) { _detailCacheGeneration++; DetailCache.Clear(); }
        }
    }
}