using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.Sgp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class HistoryPerformanceMappingTests
{
    [Theory]
    [InlineData(" support ", "TOP", "MIDDLE", "SOLO", "UTILITY")]
    [InlineData("NONE", "MID", "BOTTOM", "DUO_SUPPORT", "MIDDLE")]
    [InlineData(null, null, "BOTTOM", "DUO_CARRY", "BOTTOM")]
    [InlineData(null, null, "BOTTOM", "DUO_SUPPORT", "UTILITY")]
    [InlineData(null, null, "BOTTOM", "DUO", "")]
    [InlineData(null, null, "BOTTOM", null, "")]
    [InlineData(null, null, "TOP", "SOLO", "TOP")]
    [InlineData(null, null, "JUNGLE", "NONE", "JUNGLE")]
    [InlineData(null, null, "NONE", "DUO_SUPPORT", "")]
    public void HistoricalLaneRequiresUnambiguousSource(string? team, string? individual, string? lane,
        string? role, string expected)
    {
        Assert.Equal(expected, MatchParticipant.ResolvePosition(team, individual, lane, role, null, null));
    }

    [Fact]
    public void LegacyListPreservesConfirmedZeroesAndMissingFieldsInSharedSnapshot()
    {
        var raw = JsonConvert.DeserializeObject<GameHeadModel.MatchHistoryResponse>("""
            {"games":{"games":[{"gameId":1,"gameDuration":910,"participants":[{
                "timeline":{"lane":"BOTTOM","role":"DUO_SUPPORT"},
                "stats":{"totalDamageTaken":0,"totalHeal":null,"totalTimeCrowdControlDealt":8,
                    "damageDealtToObjectives":0,"subteamPlacement":0,"placement":2,
                    "gameEndedInSurrender":true,"gameEndedInEarlySurrender":true}
            }]}]}}
            """);
        var history = LegacyMatchReadModelMapper.ToDomain(raw);
        var copy = new PlayerHistorySnapshot("player", history, DateTimeOffset.UtcNow, HistoryDataState.Ready);
        var game = Assert.Single(copy.Data!.Games!.Games);
        Assert.True(game.IsCompletedGame());
        var player = Assert.Single(game.ToSummaryDetail().participants);
        Assert.Equal("UTILITY", player.Position);
        var stats = player.stats!;
        Assert.True(stats.HasDamageTakenResult);
        Assert.Equal(0, stats.totalDamageTaken);
        Assert.False(stats.HasHealResult);
        Assert.False(stats.HasGoldResult);
        Assert.True(stats.HasControlResult);
        Assert.Equal(8, stats.totalTimeCrowdControlDealt);
        Assert.Equal(0, stats.DamageDealtToObjectives);
        Assert.Equal(2, stats.Placement);
    }

    [Fact]
    public void LegacyDetailKeepsDirectPositionAndIgnoresInvalidMetrics()
    {
        var raw = JsonConvert.DeserializeObject<GameDetailModel.GameInfo>("""
            {"participants":[{"teamPosition":"JUNGLE","individualPosition":"TOP","stats":{
                "goldEarned":13000,"totalTimeCCDealt":15,"totalHeal":-1,"damageDealtToObjectives":-1,
                "subteamPlacement":3,"placement":6,"gameEndedInRemake":true
            }}]}
            """);
        var detail = LegacyMatchReadModelMapper.ToDomain(raw)!;
        Assert.True(detail.IsRemake);
        var player = Assert.Single(detail.participants);
        Assert.Equal("JUNGLE", player.Position);
        var stats = player.stats!;
        Assert.True(stats.HasGoldResult);
        Assert.Equal(13000, stats.goldEarned);
        Assert.True(stats.HasControlResult);
        Assert.Equal(15, stats.totalTimeCrowdControlDealt);
        Assert.False(stats.HasHealResult);
        Assert.False(stats.HasDamageTakenResult);
        Assert.Null(stats.DamageDealtToObjectives);
        Assert.Equal(3, stats.Placement);
    }

    [Fact]
    public void SgpMapsNullsAliasesAndExplicitRemakesWithoutLosingSummary()
    {
        var raw = JObject.Parse("""
            {"json":{"gameId":1,"gameDuration":600,"participants":[
                {"participantId":1,"individualPosition":"middle","kills":null,"deaths":1,"assists":2,
                 "totalTimeCCDealt":12,"totalHeal":0,"goldEarned":null,"totalDamageTaken":4800,
                 "damageDealtToObjectives":152,"subteamPlacement":1,"placement":3,"gameEndedInRemake":true},
                {"participantId":2,"lane":"BOTTOM","role":"DUO","placement":0,"totalTimeCrowdControlDealt":7}
            ]}}
            """);
        var (game, detail) = SgpMatchMapper.Map(raw, "HN1");
        Assert.False(game.IsCompletedGame());
        Assert.True(detail.IsRemake);
        Assert.Equal("MIDDLE", game.Participants[0].Position);
        var stats = detail.participants[0].stats!;
        Assert.False(stats.HasKdaResult);
        Assert.True(stats.HasControlResult);
        Assert.Equal(12, stats.totalTimeCrowdControlDealt);
        Assert.True(stats.HasHealResult);
        Assert.True(stats.HasDamageTakenResult);
        Assert.False(stats.HasGoldResult);
        Assert.Equal(152, stats.DamageDealtToObjectives);
        Assert.Equal(1, stats.Placement);
        Assert.Equal("", game.Participants[1].Position);
        Assert.Null(game.Participants[1].stats!.Placement);
        Assert.Equal(7, game.Participants[1].stats!.totalTimeCrowdControlDealt);
    }
}
