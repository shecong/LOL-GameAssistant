using LOL.Companion;
using LOL_GameAssistant.Application.Builds;
using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using static LOL_GameAssistant.Infrastructure.Companion.CompanionSnapshotReader;

namespace LOL_GameAssistant.Infrastructure.Companion;

/// <summary>仅在已配对手机在线时采样。LCU 和推荐查询均跨采样复用，慢请求不拖住记分板。</summary>
internal sealed class CompanionMayhemReader(
    ILobbyService lobby, IChampionSelectService selection, IPlayerProfileService profiles,
    IChampionCatalog champions, IOpggBuildApplyService builds, IGameAssetService assets,
    IAugmentReviewService review, Func<GameSessionContext?> activeSession)
{
    private sealed record Context(bool Mayhem, int ChampionId, long GameId = 0);
    private sealed record Plan(CompanionRoute[] Routes, CompanionItem[] Shop, int[] Augments);
    private readonly Lock _gate = new();
    private long _revision = -1;
    private GameSessionContext? _session;
    private string _key = "";
    private DateTimeOffset _started;
    private Context? _context;
    private Task<Context?>? _lookup;
    private long _nextLookup;
    private int _planChampion;
    private Task<Plan?>? _plan;
    private long _retryAt;

    internal static bool ValidItem(int id) => id is > 0 and <= 10_000_000;
    private static bool ValidAugment(int id) => id is >= 1000 and <= 10_000_000;
    private static bool Kiwi(string? mode) => mode?.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase) == true;
    internal string ChampionName(int id) => id > 0 ? champions.GetDisplayName(id) : "";

    internal CompanionMayhem? Read((long Revision, GameFlowPhase Phase) flow, LiveClientGameSnapshot? game,
        CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            bool draft = flow.Phase == GameFlowPhase.ChampSelect;
            if (flow.Revision != _revision)
            {
                // 生命周期对象跨重连保留，跨局更换。仅正常的选人→加载→游戏过渡沿用预选局标识。
                var session = draft ? null : activeSession();
                if (!draft && session == null) return null;
                bool fromDraft = !draft && _session == null && _key.Length > 0 &&
                    flow.Revision - _revision is 1 or 2;
                if (!fromDraft && (session == null || session != _session))
                {
                    _key = Guid.NewGuid().ToString("N");
                    _started = DateTimeOffset.UtcNow.AddSeconds(-Math.Clamp(game?.GameTimeSeconds ?? 0, 0, 15));
                    _context = null;
                    _plan = null;
                }
                else if (fromDraft)
                {
                    // 选人最后一次采样之后可能交换英雄，局内必须重新确定本人。
                    _context = _context?.Mayhem == true ? new(true, 0) : null;
                }
                _session = session;
                _revision = flow.Revision;
                _lookup = null;
                _nextLookup = 0;
            }

            // 只在排队类型尚不明确、选人可能交换英雄或局内未定位本人时再次查询。
            TakeLookup();
            if (_lookup == null && Environment.TickCount64 >= _nextLookup &&
                (_context == null || (_context.Mayhem && (draft || _context.ChampionId == 0))))
            {
                _lookup = LookupAsync(draft, _context?.Mayhem == true, token);
                TakeLookup();
            }
            if (!(_context?.Mayhem ?? Kiwi(game?.GameMode))) return null;

            var self = game?.Telemetry?.Self;
            int id = _context?.ChampionId ?? 0;
            if (id == 0 && self != null)
            {
                id = champions.FindIdByDisplayName(self.Champion) ?? 0;
                if (id > 0 && _context?.Mayhem == true) _context = _context with { ChampionId = id };
            }
            if (id is < 0 or > 10_000_000) id = 0;
            var items = self is { HasItems: true } ? self.Items.Where(i => ValidItem(i.Id)).Take(8)
                .Select(i => new CompanionItem(i.Id, Text(i.Name), Math.Clamp(i.Count, 1, 999))).ToArray() : null;
            var offer = flow.Phase == GameFlowPhase.InProgress && self != null
                ? ProjectOffer(review.LastScan, _started) : null;
            var plan = TryPlan(id, token);
            return new(_key, id, items, self?.IsDead,
                self?.RespawnSeconds is >= 0 and <= 10_000_000 ? self.RespawnSeconds : null, offer,
                plan?.Routes ?? [], plan?.Shop ?? [], plan?.Augments ?? []);
        }

        void TakeLookup()
        {
            if (_lookup is { IsCompletedSuccessfully: true })
            {
                _context = _lookup.Result;
                _lookup = null;
                if (flow.Phase != GameFlowPhase.ChampSelect && _context is { Mayhem: true, ChampionId: 0 })
                    _nextLookup = Environment.TickCount64 + 15_000;
            }
            // 局 ID 可能在阶段不变时补齐。每次都校对，防止上局队列和英雄被缓存至本局结束。
            if (_context is { GameId: > 0 } cached && _session is { GameId: > 0 } active &&
                cached.GameId != active.GameId)
            {
                _context = null;
                _nextLookup = 0;
            }
        }
    }

    private async Task<Context?> LookupAsync(bool draft, bool known, CancellationToken token)
    {
        long gameId = 0;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            var session = draft && known ? null : await lobby.GetCurrentSessionAsync(limit.Token).ConfigureAwait(false);
            gameId = session?.GameId ?? 0;
            if (!known || session?.QueueId > 0)
            {
                int queue = session?.QueueId ?? 0;
                string? mode = session?.GameMode;
                if (draft && queue == 0 && !Kiwi(mode))
                {
                    var party = await lobby.GetLobbyAsync(limit.Token).ConfigureAwait(false);
                    queue = party?.QueueId ?? 0;
                    mode = party?.GameMode ?? mode;
                }
                // LCU 明确提供队列时以队列为准，普通 450 不会被模式文本误判。
                if (queue > 0 && queue is not (2400 or 3270)) return new(false, 0, gameId);
                if (queue <= 0 && !Kiwi(mode)) return null;
                known = true;
            }
            if (draft)
            {
                var picks = await selection.GetSessionAsync(limit.Token).ConfigureAwait(false);
                var me = picks?.MyTeam.FirstOrDefault(p => p.CellId == picks.LocalPlayerCellId);
                return new(true, me?.ChampionId > 0 ? me.ChampionId : me?.ChampionPickIntent ?? 0);
            }

            // 仅在本机用 PUUID 查找本人。无法匹配时仍可按本次 Live Client 的英雄名查询目录。
            if (session == null) return new(true, 0);
            string? owner = (await profiles.GetCurrentAsync(limit.Token).ConfigureAwait(false))?.Puuid;
            var mine = string.IsNullOrWhiteSpace(owner) ? null :
                session.TeamOne.Concat(session.TeamTwo).FirstOrDefault(p => p.Puuid == owner);
            return new(true, mine?.ChampionId ?? 0, gameId);
        }
        catch (Exception) { return known ? new(true, 0, gameId) : null; }
    }

    internal static CompanionOffer? ProjectOffer(AugmentScanResult? scan, DateTimeOffset started)
    {
        if (scan == null || scan.ScannedAt < started || scan.Cards.Count is not (3 or 4)) return null;
        double age = (DateTimeOffset.UtcNow - scan.ScannedAt).TotalSeconds;
        if (age is < 0 or >= 15) return null;

        // 每次只使用一次完整扫描的卡位，重抽后不能用上次读数填空。识别文本和备选猜测均留在本机。
        int[] cards = new int[scan.Cards.Count];
        Array.Fill(cards, -1);
        foreach (var card in scan.Cards)
        {
            if (card.Position < 0 || card.Position >= cards.Length || cards[card.Position] != -1) return null;
            int id = card.Id ?? 0;
            cards[card.Position] = ValidAugment(id) ? id : 0;
        }
        return CompanionOffer.ValidCards(cards) ? new(cards, 15 - (int)age) : null;
    }

    private Plan? TryPlan(int champion, CancellationToken token)
    {
        if (champion <= 0) return null;
        if (_plan == null || champion != _planChampion ||
            (_plan.IsCompletedSuccessfully && _plan.Result == null && Environment.TickCount64 >= _retryAt))
        {
            _planChampion = champion;
            _retryAt = Environment.TickCount64 + 45_000;
            // 切换英雄时直接替换任务，前一个英雄的迟到结果不会写回当前路线。
            _plan = Task.Run(() => LoadPlanAsync(champion, token));
        }
        return _plan.IsCompletedSuccessfully ? _plan.Result : null;
    }

    private async Task<Plan?> LoadPlanAsync(int champion, CancellationToken token)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            // 沿用选人页和侧边栏默认分页参数，命中同一份 ARAMKit 版本缓存。
            var data = await builds.GetBuildChoicesAsync(champion, null,
                new OpggBuildRequest("KIWI"), limit.Token).ConfigureAwait(false);
            if (!data.Succeeded || data.ChampionId != champion || data.Mode != "aram_mayhem") return null;
            var routes = data.Options.Where(o => o.CoreItemIds.Count == 3 && o.CoreItemIds.All(ValidItem))
                .Take(6).Select(o => new CompanionRoute(o.StarterItemIds.Where(ValidItem).Take(5).ToArray(),
                    o.CoreItemIds.ToArray(), o.SituationalItemIds.Where(ValidItem).Take(6).ToArray())).ToArray();
            int[] augments = (data.Augments ?? []).OrderByDescending(a => a.Matches)
                .Select(a => a.Id).Where(ValidAugment).Distinct().Take(64).ToArray();
            var shop = new List<CompanionItem>();
            var ids = routes.SelectMany(r => r.Core).Concat(routes.SelectMany(r => r.Starter))
                .Concat(routes.SelectMany(r => r.Optional)).Distinct().Take(36);
            foreach (int id in ids)
            {
                try
                {
                    var name = Text(await assets.GetItemNameAsync(id, limit.Token).ConfigureAwait(false));
                    if (name.Length > 0) shop.Add(new(id, name));
                }
                catch (Exception) { break; } // 名称缺失不丢弃已取得的路线。
            }
            return new(routes, shop.ToArray(), augments);
        }
        catch (Exception) { return null; }
    }
}
