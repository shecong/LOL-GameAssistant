using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Domain.LiveGame;

internal sealed record BattleEncounterGame(long GameId, string Platform, long Created, int Queue,
    string Mode, int Duration, EncounterPlayer Owner);

internal sealed record BattleEncounter(int Count, long LastPlayed, bool? Allies);

/// <summary>只在局内展示的历史统计。复用评分和画像已经读入的摘要，不持有整局参赛者或详情。</summary>
internal sealed record BattleIntel
{
    internal const int Limit = 50;
    internal string Puuid { get; private init; } = "";
    internal bool Reference { get; private init; }
    internal bool IsCached { get; private init; }
    internal int ModeGames { get; private init; }
    internal int KnownPicks { get; private init; }
    internal int HeroGames { get; private init; }
    internal int HeroKnown { get; private init; }
    internal int HeroWins { get; private init; }
    internal int HeroKdaGames { get; private init; }
    internal double? HeroKda { get; private init; }
    internal long? HeroLastPlayed { get; private init; }
    internal bool Frequent { get; private init; }
    internal ProfileSlice? HeroSlice { get; private init; }
    internal PatternEvidence? Pattern { get; private init; }
    internal int? ParticipationHits { get; private init; }
    internal int ParticipationGames { get; private init; }
    internal IReadOnlyList<bool?> Recent { get; private init; } = [];
    internal int Streak { get; private init; }
    internal IReadOnlyList<BattleEncounterGame> Encounters { get; private init; } = [];

    internal BattleIntel AsCached() => IsCached ? this : this with
    {
        IsCached = true, Frequent = false, HeroSlice = null, Pattern = null, Streak = 0,
        ParticipationHits = null, ParticipationGames = 0
    };

    internal static BattleIntel Create(PlayerMatchStatistics result, string puuid, int championId,
        LivePlayerProfile? profile, IReadOnlyList<MatchHistoryGame> window, DateTimeOffset now, ProfileSlice? slice = null)
    {
        if (string.IsNullOrWhiteSpace(puuid)) return new() { Reference = true };
        var intel = new BattleIntel
        {
            Puuid = puuid,
            Reference = result.Assessment.UsesAllModes || result.Assessment.IsReferenceOnly || profile?.IsReference == true,
            Encounters = SelectEncounters(window, puuid, now.ToUnixTimeMilliseconds())
        };
        if (profile == null || intel.Reference) return profile?.IsStale == true ? intel.AsCached() : intel;

        // 画像已严格校验模式。仅当所有候选都在同一范围时，才能将缺身份或缺统计的局
        // 按原位放回。旧版未知胜负占一个槽位，不能跳过它拼接连胜。
        long since = now.AddDays(-LivePlayerProfile.WindowDays).ToUnixTimeMilliseconds();
        var candidates = result.Games.Where(g => g.GameCreation >= since && g.GameCreation <= now.ToUnixTimeMilliseconds())
            // 旧版仅有 CLASSIC 无法区分匹配、单双排和灵活排位，画像已排除这些对局。
            .Where(g => !profile.HasLanes || g.QueueId > 0)
            .Select(g => (Game: g, Player: g.VerifiedSummaryParticipant(puuid)))
            .Where(x => x.Player?.stats?.WasAfk != true).ToArray();
        if (candidates.Length != profile.Considered)
        {
            var included = profile.Games.Select(g => g.Id).ToHashSet();
            candidates = candidates.Where(x => included.Contains(x.Game.GameId)).ToArray();
        }
        var rows = candidates.Length <= Limit ? candidates : candidates[..Limit];
        if (profile.Considered > Limit)
        {
            var selected = rows.Select(x => x.Game.GameId).ToHashSet();
            profile = profile with { Games = profile.Games.Where(g => selected.Contains(g.Id)).ToArray(), Considered = Limit };
            slice = null;
        }
        var recent = rows.Take(BattleHistoryStatistics.RecentLimit)
            .Select(x => x.Player?.stats is { HasWinResult: true } s ? s.Win : (bool?)null).ToArray();
        int streak = 0;
        if (profile.MissingSummaries == 0 && rows.Length == profile.Considered &&
            recent.FirstOrDefault() is bool won && rows[0].Game.GameCreation >= profile.RecentCutoff)
            streak = recent.TakeWhile(r => r == won).Count() * (won ? 1 : -1);

        int known = rows.Count(x => x.Player?.championId > 0);
        var hero = rows.Where(x => championId > 0 && x.Player?.championId == championId).ToArray();
        var scores = hero.Select(x => x.Player!.stats).Where(MatchStatisticsCalculator.ValidKda)
            .Cast<MatchParticipantStats>().ToArray();
        var heroSlice = championId > 0 ? profile.Slice(championId) : null;
        int available = heroSlice?.Games.Count(g => g.Participation.HasValue) ?? 0;
        int hits = heroSlice?.Games.Count(g => g.Participation >= 60) ?? 0;
        // 有近期胜负不代表近期返回过团队指标。每条依据独立核对日期，与六维门槛一致。
        bool HasCurrentEvidence(Func<ProfileGame, bool> hasFields)
        {
            if (heroSlice?.CanDescribe != true) return false;
            var samples = heroSlice.Games.Where(hasFields);
            return samples.Any(g => g.Created >= profile.RecentCutoff) &&
                samples.Select(g => DateTimeOffset.FromUnixTimeMilliseconds(g.Created).UtcDateTime.Date)
                    .Distinct().Take(LivePlayerProfile.MinimumDays).Count() >= LivePlayerProfile.MinimumDays;
        }
        intel = intel with
        {
            ModeGames = profile.Considered, KnownPicks = known, Recent = recent, Streak = streak,
            HeroGames = hero.Length,
            HeroKnown = hero.Count(x => x.Player!.stats?.HasWinResult == true),
            HeroWins = hero.Count(x => x.Player!.stats is { HasWinResult: true, Win: true }),
            HeroKdaGames = scores.Length,
            HeroKda = scores.Length == 0 ? null : scores.Sum(s => (double)s.kills + s.assists) /
                Math.Max(1L, scores.Sum(s => (long)s.deaths)),
            HeroLastPlayed = hero.Length == 0 ? null : hero[0].Game.GameCreation,
            // 随机选人不推断个人偏好。分母纳入不能核实英雄的记录，避免缺数据抬高使用占比。
            Frequent = profile.HasLanes && hero.Length >= 5 && hero[0].Game.GameCreation >= profile.RecentCutoff &&
                (slice ?? profile.Slice()).Supports(known) &&
                hero.Length * 10 >= 3 * (profile.Considered + profile.MissingSummaries),
            HeroSlice = heroSlice,
            Pattern = heroSlice?.Patterns.FirstOrDefault(p => HasCurrentEvidence(g => p.Pattern switch
            {
                TeamPattern.VisionControl => g.Vision.HasValue && g.Control.HasValue,
                TeamPattern.Objectives => g.Objectives.HasValue && g.Participation.HasValue,
                TeamPattern.FrontlineControl => g.Taken.HasValue && g.Control.HasValue,
                TeamPattern.DamageConversion => g.Damage.HasValue && g.Gold.HasValue,
                TeamPattern.Healing => g.Heal.HasValue && g.Participation.HasValue,
                _ => false
            })),
            ParticipationGames = available,
            ParticipationHits = heroSlice?.Supports(available) == true && hits * 5 >= available * 3 &&
                HasCurrentEvidence(g => g.Participation.HasValue) ? hits : null
        };
        return profile.IsStale ? intel.AsCached() : intel;
    }

    // 交手与桌面相同，使用已完成非自定义的最近 50 场，独立于当前英雄和评级筛选。
    private static BattleEncounterGame[] SelectEncounters(IReadOnlyList<MatchHistoryGame> window, string puuid, long now)
    {
        var games = new List<BattleEncounterGame>();
        foreach (var g in window.Where(g => g.GameId > 0 && g.GameCreation > 0 && g.GameCreation <= now &&
                     g.IsCompletedGame() && !g.IsCustomGame()).OrderByDescending(g => g.GameCreation)
                     .DistinctBy(g => g.GameId).Take(Limit))
        {
            var owner = g.VerifiedSummaryParticipant(puuid);
            if (owner == null) continue;
            var participant = EncounterPlayer.Read(owner);
            if (participant.Team is not (100 or 200) || SharedMatch.HasSeparateSquads(g.QueueId, g.GameMode) ||
                string.Equals(g.GameMode, "ARENA", StringComparison.OrdinalIgnoreCase))
                participant = participant with { Team = 0 };
            games.Add(new(g.GameId, g.PlatformId, g.GameCreation, g.QueueId, g.GameMode, g.GameDuration, participant));
        }
        return games.ToArray();
    }

    internal static BattleEncounter? Compare(BattleIntel? mine, BattleIntel? peer, long currentGameId = 0)
    {
        if (mine == null || peer == null || mine.IsCached || peer.IsCached ||
            BattleParties.IdentityKey(mine.Puuid) == BattleParties.IdentityKey(peer.Puuid) ||
            mine.Encounters.Count == 0 || peer.Encounters.Count == 0) return null;
        var local = mine.Encounters.ToDictionary(g => g.GameId);
        int count = 0;
        long last = 0;
        bool? allies = null;
        foreach (var g in peer.Encounters)
        {
            if (g.GameId == currentGameId || !local.TryGetValue(g.GameId, out var own) ||
                !SharedMatch.SamePlatform(own.Platform, g.Platform) ||
                !BattleParties.SameStart(own.Created, g.Created) || !CompatibleQueue(own, g)) continue;
            if (++count != 1) continue;
            last = g.Created;
            if (own.Owner.Team == 0 || g.Owner.Team == 0) continue;
            bool sameTeam = own.Owner.Team == g.Owner.Team;
            if (own.Owner.Won is bool a && g.Owner.Won is bool b && (a == b) != sameTeam) continue;
            allies = sameTeam;
        }
        return count == 0 ? null : new(count, last, allies);
    }

    private static bool CompatibleQueue(BattleEncounterGame a, BattleEncounterGame b)
    {
        // 同一局海克斯大乱斗在不同版本可能标为 450 + KIWI 或 2400 + ARAM。
        int left = BattleParties.Queue(a.Queue, a.Mode), right = BattleParties.Queue(b.Queue, b.Mode);
        if (left != 0 && right != 0) return left == right;
        if (a.Queue > 0 && b.Queue > 0 && a.Queue != b.Queue) return false;
        return string.IsNullOrWhiteSpace(a.Mode) || string.IsNullOrWhiteSpace(b.Mode) ||
            string.Equals(a.Mode.Trim(), b.Mode.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
