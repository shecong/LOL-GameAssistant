using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Settings;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BattleBriefTests
{
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private static GameTeamMember Member(string id, string party = "", string lane = "TOP") => new()
    {
        SummonerName = id + "#CN", Puuid = id, ChampionId = 22, Position = lane, PartyId = party
    };

    private BattleOverlayPlayer Player(GameTeamMember member, int side, int count = 12)
    {
        var games = Enumerable.Range(1, count).Select(i => new MatchHistoryGame
        {
            GameId = 200 + i, QueueId = 420, GameMode = "CLASSIC", PlatformId = "CN1",
            GameCreation = _now.AddDays(-i).ToUnixTimeMilliseconds(), GameDuration = 1680,
            Participants = [new()
            {
                participantId = 1, teamId = side, championId = 22, Position = "TOP",
                stats = new() { kills = 6, assists = 4, deaths = 2, Win = side == 100 }
            }]
        });
        return BattleOverlayPlayer.Create(member, member.SummonerName, null, games, 420, "CLASSIC");
    }

    [Fact]
    public void FrameKeepsConfirmedAndSuspectedGroupsDistinctAndOnlyListsPreviousMeetings()
    {
        var game = new ActiveGameSnapshot
        {
            GameId = 201, QueueId = 420, GameMode = "CLASSIC",
            TeamOne = [Member("me", "same"), Member("ally", "same")],
            TeamTwo = [Member("other"), Member("foe")]
        };
        var players = game.TeamOne.Concat(game.TeamTwo).ToDictionary(m => m.Puuid,
            m => Player(m, game.TeamOne.Contains(m) ? 100 : 200));
        BattleBrief Build() => BattleBrief.Build(game, null, "me", m => players[m.Puuid], _now);
        var frame = Build();
        var confirmed = Assert.Single(frame.Parties.Groups, g => !g.IsInferred);
        var likely = Assert.Single(frame.Parties.Groups, g => g.IsInferred);
        Assert.Equal(11, likely.Together);
        Assert.NotEqual(confirmed.Label, likely.Label);
        Assert.True(frame.Encounters["ally"].Allies);
        Assert.False(frame.Encounters["foe"].Allies);
        Assert.Equal(11, frame.Encounters["foe"].Count);
        Assert.False(frame.Encounters.ContainsKey("me"));
        var previous = players["foe"];
        players["foe"] = previous with { History = previous.History.AsCached() };
        frame = Build();
        Assert.False(Assert.Single(frame.Parties.Groups).IsInferred);
        Assert.False(frame.Encounters.ContainsKey("foe"));
        Assert.Null(BattleBrief.Rating(frame.Board.Red.Rows[1]));
        Assert.Null(players["foe"].History.Performance);
    }

    [Fact]
    public void LegacyPlayerWithOnlyWinCountsRemainsReadableAndIsNeverRated()
    {
        var member = Member("legacy");
        var history = new BattleHistoryStatistics([true, false], 2d, 7, 4, 20, 14, 0, null, null, null, 0);
        var player = new BattleOverlayPlayer(member, "legacy", null, history) { HistoryLoaded = true };
        var row = new BattleBoardRow(member, player, null, false, "");
        Assert.Contains("7", BattleOverlayController.HeroRecord(row, false));
        Assert.Contains("4", BattleOverlayController.HeroRecord(row, true));
        Assert.Contains("1", BattleOverlayController.RecentText(row, false));
        Assert.Null(BattleBrief.Rating(row));
        Assert.Null(player.History.Performance);
    }

    [Fact]
    public void TwoWinsDoNotBecomeAnUnqualifiedPerfectWinRateOrAScore()
    {
        var member = Member("solo");
        var player = Player(member, 100, 2);
        var row = new BattleBoardRow(member, player, null, false, "TOP");
        Assert.DoesNotContain("%", BattleOverlayController.HeroRecord(row, true));
        Assert.False(player.History.Intel!.Frequent);
        Assert.Null(player.History.Performance);
        Assert.Null(BattleBrief.Rating(row));
        Assert.False(string.IsNullOrWhiteSpace(BattleOverlayController.Evidence(row)));
    }

    [Fact]
    public void SupplementUsesIdentityNotSlotAndNeverCarriesAnOldPartyIntoTheNextMatch()
    {
        var original = new ActiveGameSnapshot
        {
            GameId = 10, QueueId = 420, TeamOne = [Member("a", "x"), Member("b", "", "NONE")]
        };
        var later = new ActiveGameSnapshot
        {
            GameId = 10, QueueId = 420, TeamOne = [Member("b", "x", "MID"), Member("a", "0", "FILL")]
        };
        var merged = BattleBoard.Supplement(original, later);
        Assert.Equal("a", merged.TeamOne[0].Puuid);
        Assert.Equal("TOP", merged.TeamOne[0].Position);
        Assert.Equal("MIDDLE", merged.TeamOne[1].Position);
        Assert.All(merged.TeamOne, m => Assert.Equal("x", m.PartyId));
        Assert.Same(merged, BattleBoard.Supplement(merged, new() { GameId = 10, TeamOne = [Member("a")] }));
        var another = new ActiveGameSnapshot { GameId = 11, TeamOne = [Member("a"), Member("b")] };
        Assert.Same(another, BattleBoard.Supplement(merged, another));
    }

    [Theory]
    [InlineData(BattleOverlayLayout.Standard)]
    [InlineData(BattleOverlayLayout.Compact)]
    [InlineData(BattleOverlayLayout.Classic)]
    public void RenderMixedEvidenceWithNoLiveScoresAndNoChampionArtwork(BattleOverlayLayout layout) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var game = new ActiveGameSnapshot
            {
                QueueId = 420, GameMode = "CLASSIC",
                TeamOne = [Member("self", "one"), Member("ally", "one")],
                TeamTwo = [Member("other"), Member("foe")]
            };
            using var overlay = BattleOverlayTests.CreateOverlay();
            overlay.ConfigureLayout(layout);
            var bounds = new Rectangle(0, 0, 1280, 720);
            overlay.ClientSize = BattleOverlayController.CalculatePanelSize(bounds, bounds, layout);
            using var surface = new Bitmap(overlay.ClientSize.Width, overlay.ClientSize.Height);
            overlay.SetPreviewData(game, game.TeamOne.Select(m => Player(m, 100))
                .Concat(game.TeamTwo.Select(m => Player(m, 200))));
            overlay.DrawToBitmap(surface, new Rectangle(Point.Empty, overlay.ClientSize));
            Assert.NotEqual(surface.GetPixel(0, 0), surface.GetPixel(40, 40));
        });
}
