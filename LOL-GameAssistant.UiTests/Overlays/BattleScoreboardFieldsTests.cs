using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Infrastructure.LiveGame;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattleScoreboardFieldsTests
{
    [Fact]
    public void OldConstructorAndOldPlayerListsLeaveNewFieldsUnknown()
    {
        var old = new LiveScoreboardPlayer("", "旧名", "ORDER", 0, 1, 2, 3, 4);
        var parsed = Assert.Single(LocalLiveClientDataReader.ParseScoreboard("""
            [{"summonerName":"旧名","team":"ORDER","scores":{"kills":0,"deaths":1,"assists":2,"creepScore":3,"wardScore":4}}]
            """));
        Assert.Equal(old, parsed with { Loadout = null });
        Assert.Null(parsed.Level);
        Assert.Null(parsed.IsDead);
        Assert.Null(parsed.RespawnSeconds);
        Assert.Empty(parsed.Position);
        Assert.Same(parsed, BattleScoreboardMatcher.Find([parsed], "新名#A", "旧名", "ORDER"));
    }

    [Theory]
    [InlineData(" mid ", "MIDDLE")]
    [InlineData("ADC", "BOTTOM")]
    [InlineData("bot", "BOTTOM")]
    [InlineData("support", "UTILITY")]
    [InlineData("JUNGLE", "JUNGLE")]
    [InlineData("TOP", "TOP")]
    [InlineData("NONE", "")]
    [InlineData("fill", "")]
    public void PositionUsesOnlyReportedLaneAndExistingAliases(string input, string expected)
    {
        var player = Assert.Single(LocalLiveClientDataReader.ParseScoreboard($$"""
            [{"position":"{{input}}","championName":"盖伦","level":19}]
            """));
        Assert.Equal(expected, player.Position);
        Assert.Equal(19, player.Level);
    }

    [Fact]
    public void CountdownRequiresConfirmedDeathAndRoundsOnlyValidDurationsUp()
    {
        var players = LocalLiveClientDataReader.ParseScoreboard("""
            [{"isDead":true,"respawnTimer":0.01},{"isDead":true,"respawnTimer":2},
             {"isDead":true,"respawnTimer":0},{"isDead":true,"respawnTimer":"3.8"},
             {"isDead":false,"respawnTimer":12},{"respawnTimer":9},{"isDead":null,"respawnTimer":5},
             {"isDead":true,"respawnTimer":-2},{"isDead":true,"respawnTimer":null},
             {"isDead":true,"respawnTimer":"NaN"},{"isDead":true,"respawnTimer":2147483648}]
            """);
        Assert.Equal(new int?[] { 1, 2, 0, 4, null, null, null, null, null, null, null },
            players.Select(player => player.RespawnSeconds));
        Assert.False(players[4].IsDead);
        Assert.Null(players[5].IsDead);
        Assert.Null(players[6].IsDead);
        Assert.True(players[8].IsDead);
    }

    [Fact]
    public void MalformedOptionalFieldsDoNotDropOtherPlayersOrTurnUnknownStatsIntoZero()
    {
        var players = LocalLiveClientDataReader.ParseScoreboard("""
            [{"riotId":"甲#A","scores":null,"summonerSpells":null,"runes":null,"level":null,"isBot":null},
             {"riotId":{},"riotIdGameName":"乙","riotIdTagLine":1234,"level":0,"scores":{
               "kills":true,"deaths":"0","assists":8.6,"creepScore":-1,"wardScore":null},
              "runes":{"keystone":{"id":null,"displayName":"新符文"},"primaryRuneTree":{"id":8000}},
              "summonerSpells":{"summonerSpellOne":{"id":null,"rawDisplayName":"SummonerFlash","displayName":"闪现"}}},
             {"level":[],"position":false,"scores":{"kills":99999999999999999999999,
               "deaths":{},"assists":3,"wardScore":"Infinity"},"runes":[],"summonerSpells":"unknown"},
             {"riotId":"丙#C","team":"CHAOS","level":"15","scores":{
               "kills":0,"deaths":0,"assists":0,"creepScore":"120","wardScore":"0.0"}}]
            """);
        Assert.Equal(4, players.Count);
        Assert.Null(players[0].Kills);
        Assert.Null(players[0].VisionScore);
        Assert.Null(players[0].Loadout!.Keystone);
        Assert.Equal("乙#1234", players[1].RiotId);
        Assert.Null(players[1].Level);
        Assert.Null(players[1].Kills);
        Assert.Equal(0, players[1].Deaths);
        Assert.Null(players[1].Assists);
        Assert.Null(players[1].CreepScore);
        Assert.Null(players[1].VisionScore);
        Assert.Equal(new LiveGameAbility(0, "新符文"), players[1].Loadout!.Keystone);
        Assert.Equal(8000, players[1].Loadout!.PrimaryRuneTree!.Id);
        Assert.Equal(new LiveGameAbility(4, "闪现"), players[1].Loadout!.SpellOne);
        Assert.Null(players[2].Kills);
        Assert.Null(players[2].Deaths);
        Assert.Equal(3, players[2].Assists);
        Assert.Null(players[2].VisionScore);
        Assert.Empty(players[2].Position);
        Assert.Equal(15, players[3].Level);
        Assert.Equal(0, players[3].Kills);
        Assert.Equal(120, players[3].CreepScore);
        Assert.Equal(0d, players[3].VisionScore);
    }
}
