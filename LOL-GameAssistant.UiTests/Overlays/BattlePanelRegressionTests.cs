using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Drawing.Imaging;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class BattlePanelRegressionTests
{
    private static readonly string[] Roles = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"];
    private static readonly string[] Heroes = ["奥恩", "蔚", "阿狸", "金克丝", "娜美", "菲奥娜", "李青", "亚索", "卡莎", "锤石"];
    private static GameTeamMember Member(int i, string room = "", string? lane = null) => new()
    {
        Puuid = $"owner-{i}", SummonerName = $"玩家{i + 1}#CN1", ChampionId = i + 1,
        Position = lane ?? Roles[i % 5], PartyId = room
    };

    [Fact]
    public void ConflictingPartyUpdatesCannotCreateAPairNeverObservedTogether()
    {
        var old = new ActiveGameSnapshot { GameId = 5, QueueId = 420, TeamOne = [Member(0, "a"), Member(1, "a"), Member(2)] };
        var next = new ActiveGameSnapshot { GameId = 5, QueueId = 420, TeamOne = [Member(0, "b"), Member(1), Member(2, "a")] };
        var actual = BattleBoard.Supplement(old, next);
        var groups = BattleParties.Build(actual, _ => null, DateTimeOffset.UtcNow);
        Assert.Empty(groups.Groups);
        Assert.Equal("b", actual.TeamOne[0].PartyId);
        Assert.Equal("a", actual.TeamOne[2].PartyId);
    }

    [Fact]
    public void ChangedRoomInvalidatesOnlyTheAffectedSideAndPreservesTheNewPair()
    {
        var old = new ActiveGameSnapshot { GameId = 9, QueueId = 440,
            TeamOne = [Member(0, "x"), Member(1, "x"), Member(2)], TeamTwo = [Member(5, "z"), Member(6, "z")] };
        var next = new ActiveGameSnapshot { GameId = 9, QueueId = 440,
            TeamOne = [Member(0), Member(1, "y"), Member(2, "y")], TeamTwo = [Member(6), Member(5)] };
        var merged = BattleBoard.Supplement(old, next);
        Assert.Null(BattleParties.PartyKey(merged.TeamOne[0]));
        var groups = BattleParties.Build(merged, _ => null, DateTimeOffset.UtcNow);
        Assert.Equal(2, groups.Groups.Length);
        var pair = Assert.Single(groups.Groups, g => g.TeamIndex == 0);
        Assert.Equal(new[] { "owner-1", "owner-2" }, pair.Puuids);
        Assert.Same(groups.Find("owner-5"), groups.Find("owner-6"));
    }

    [Fact]
    public void SameLegacyQueueWithCorrectedGameModeDoesNotReuseRegularAramEvidence()
    {
        var old = new ActiveGameSnapshot { GameId = 8, QueueId = 450, GameMode = "ARAM",
            TeamOne = [Member(0, "a"), Member(1, "a")] };
        var next = new ActiveGameSnapshot { GameId = 8, QueueId = 450, GameMode = "KIWI",
            TeamOne = [Member(0), Member(1)] };
        Assert.Same(next, BattleBoard.Supplement(old, next));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, false)]
    public void CompletePositionsAndRoomsCanStillBeMissingTheTeamSize(int expected, bool confirm)
    {
        var roster = new ActiveGameSnapshot
        {
            GameId = 8, QueueId = 420, GameMode = "CLASSIC", ExpectedPlayersPerTeam = expected,
            TeamOne = Enumerable.Range(0, 5).Select(i => Member(i, $"room-{i}")).ToArray(),
            TeamTwo = Enumerable.Range(5, 5).Select(i => Member(i, $"room-{i}")).ToArray()
        };
        Assert.Equal(confirm, BattleBoard.NeedsSupplement(roster));
    }

    [Theory]
    [InlineData("NONE", true)]
    [InlineData("FILL", true)]
    [InlineData("TOP", false)]
    [InlineData("MID", false)]
    public void UnassignedLaneStillNeedsRosterConfirmationWithKnownRooms(string lane, bool expected)
    {
        var old = new ActiveGameSnapshot { GameId = 5, QueueId = 420, GameMode = "CLASSIC",
            TeamOne = [Member(0, "x", lane), Member(1, "x")] };
        Assert.Equal(expected, BattleBoard.NeedsSupplement(old));
        var aram = new ActiveGameSnapshot { GameId = 5, QueueId = 450, GameMode = "ARAM", TeamOne = old.TeamOne };
        Assert.False(BattleBoard.NeedsSupplement(aram));
    }

    [Theory]
    [InlineData("zh-CN", "胜负未知")]
    [InlineData("en-US", "No results")]
    public void MissingResultsAreNotLossesOrZeroWins(string language, string expected)
    {
        string original = UiLanguage.Mode;
        try
        {
            UiLanguage.SetMode(language);
            var m = Member(0);
            var games = Enumerable.Range(1, 10).Select(i => new MatchHistoryGame
            {
                GameId = i, QueueId = 420, GameMode = "CLASSIC", GameDuration = 1800,
                GameCreation = DateTimeOffset.UtcNow.AddDays(-i).ToUnixTimeMilliseconds(),
                Participants = [new() { participantId = 1, teamId = 100, championId = 1,
                    stats = new() { HasWinResult = false, kills = 3, deaths = 2, assists = 8 } }]
            });
            var p = BattleOverlayPlayer.Create(m, m.SummonerName, null, games, 420, "CLASSIC");
            var row = new BattleBoardRow(m, p, null, false, "TOP");
            Assert.Equal(10, p.History.Intel!.HeroGames);
            Assert.Equal(0, p.History.Intel.HeroKnown);
            Assert.Contains(expected, BattleOverlayController.HeroRecord(row, true));
            Assert.Contains(expected, BattleOverlayController.HeroRecord(row, false));
            Assert.Equal(expected, BattleOverlayController.RecentText(row, false));
        }
        finally { UiLanguage.SetMode(original); }
    }

    [Fact]
    public void ReturningFromClassicUsesTheNewLaneWithoutReplayingLiveStats() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var overlay = BattleOverlayTests.CreateOverlay();
            overlay.ConfigureLayout(BattleOverlayLayout.Classic);
            var m = Member(0, lane: "FILL");
            var live = new LiveScoreboardPlayer(m.SummonerName, m.SummonerName, "ORDER", 9, 2, 14, 150, 4)
                { Position = "MIDDLE", Level = 11, IsDead = true, RespawnSeconds = 16 };
            overlay.SetPreviewData(new() { QueueId = 420, TeamOne = [m] }, [], [live]);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(BattleOverlayController).GetField("_positionHints", flags)!.SetValue(overlay, new[] { live with { Position = "TOP" } });
            overlay.ConfigureLayout(BattleOverlayLayout.Standard);
            using var bitmap = new Bitmap(overlay.ClientSize.Width, overlay.ClientSize.Height);
            overlay.DrawToBitmap(bitmap, new Rectangle(Point.Empty, overlay.ClientSize));
            var frame = Assert.IsType<BattleBrief>(typeof(BattleOverlayController).GetField("_brief", flags)!.GetValue(overlay));
            var player = Assert.Single(frame.Board.Blue.Rows);
            Assert.Equal("MIDDLE", player.Lane);
            Assert.NotNull(player.Live);
            Assert.Null(player.Live.Kills);
            Assert.Null(player.Live.Level);
            Assert.Null(player.Live.RespawnSeconds);
        });

    private static ActiveGameSnapshot Roster()
    {
        var team = Enumerable.Range(0, 10).Select(i => Member(i, i is 1 or 2 ? "real" : "")).ToArray();
        return new() { GameId = 2800, QueueId = 420, GameMode = "CLASSIC", ExpectedPlayersPerTeam = 5,
            TeamOne = team[..5].Reverse().ToArray(), TeamTwo = team[5..] };
    }

    [Theory]
    [InlineData(BattleOverlayLayout.Standard)]
    [InlineData(BattleOverlayLayout.Compact)]
    [InlineData(BattleOverlayLayout.Classic)]
    public void LiveCombatAndLoadoutChangesOnlyAffectTheClassicPanel(BattleOverlayLayout layout) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var session = Roster();
            var players = History(session, DateTimeOffset.UtcNow);
            var game = new Rectangle(0, 0, 1280, 720);
            using var overlay = BattleOverlayTests.CreateOverlay();
            overlay.ConfigureLayout(layout);
            overlay.ClientSize = BattleOverlayController.CalculatePanelSize(game, game, layout);
            var live = session.TeamOne.Concat(session.TeamTwo).Select((m, i) => new LiveScoreboardPlayer(
                m.SummonerName, m.SummonerName, i < 5 ? "ORDER" : "CHAOS", 1, 2, 3, 4, 5)
                { Position = m.Position, Level = 7 }).ToArray();
            byte[] Render(LiveScoreboardPlayer[] scores)
            {
                overlay.SetPreviewData(session, players, scores);
                using var surface = new Bitmap(overlay.ClientSize.Width, overlay.ClientSize.Height);
                overlay.DrawToBitmap(surface, new Rectangle(Point.Empty, overlay.ClientSize));
                using var buffer = new MemoryStream();
                surface.Save(buffer, ImageFormat.Png);
                return buffer.ToArray();
            }
            var before = Render(live);
            var after = Render(live.Select(p => p with
            {
                Kills = 18, Deaths = 8, Assists = 19, CreepScore = 250, VisionScore = 33, Level = 18,
                IsDead = true, RespawnSeconds = 28,
                Loadout = new(new(8005, "强攻"), null, null, new(4, "闪现"), new(7, "治疗术"))
            }).ToArray());
            Assert.Equal(layout != BattleOverlayLayout.Classic, before.AsSpan().SequenceEqual(after));
        });

    // 敌方两人有 6/20 场同队。当前账号另与一名对手有两次交手。
    private static BattleOverlayPlayer[] History(ActiveGameSnapshot session, DateTimeOffset now)
    {
        return session.TeamOne.Concat(session.TeamTwo).Select(member =>
        {
            int i = member.ChampionId - 1;
            var games = new List<MatchHistoryGame>();
            for (int n = 1; n <= 20; n++)
            {
                long id = (i is 5 or 6 && n <= 6 ? 4000 : i is 2 or 7 && n <= 2 ? 5000 : 6000 + i * 100) + n;
                bool won = i == 2 && n <= 2 ? false : i == 7 && n <= 5 || (i == 6 ? 5 + n : i + n) % 3 != 0;
                var game = new MatchHistoryGame { GameId = id, GameCreation = now.AddDays(-n).ToUnixTimeMilliseconds(),
                    GameDuration = 1800, PlatformId = "CN1", QueueId = 420, GameMode = "CLASSIC", HasFullParticipants = true };
                for (int j = 0; j < 10; j++)
                {
                    bool self = j == i;
                    game.ParticipantIdentities.Add(new() { ParticipantId = j + 1,
                        Player = new() { Puuid = self ? member.Puuid : $"random-{j}" } });
                    game.Participants.Add(new()
                    {
                        participantId = j + 1, teamId = j < 5 ? 100 : 200, Position = Roles[j % 5],
                        championId = self && i == 0 && n > 2 ? 77 : j + 1,
                        stats = new()
                        {
                            Win = i / 5 == j / 5 ? won : !won, kills = self ? 8 : 3, deaths = self ? 1 + n % 5 : 4, assists = 7,
                            HasDamageResult = true, totalDamageDealtToChampions = self ? 24000 : 10450,
                            HasGoldResult = true, goldEarned = 12000, DamageDealtToObjectives = 1300
                        }
                    });
                }
                games.Add(game);
            }
            var player = BattleOverlayPlayer.Create(member, member.SummonerName,
                new RankedQueue { Tier = "DIAMOND", Division = "II", LeaguePoints = 68, Wins = 183, Losses = 143 },
                i == 9 ? [] : games, 420, "CLASSIC");
            return i == 8 ? player with { HistoryFromCache = true, History = player.History.AsCached() } : player;
        }).ToArray();
    }

    [Theory]
    [InlineData("zh-CN", 1280, 720)]
    [InlineData("zh-CN", 1920, 1080)]
    [InlineData("en-US", 1280, 720)]
    [InlineData("zh-TW", 2560, 1440)]
    public void TenPlayersKeepTheirEvidenceWhenSwitchingLayoutsAndLanguages(string language, int width, int height)
        => MatchListScrollingTests.OnUiThread(() =>
        {
            var original = UiLanguage.Mode;
            try
            {
                UiLanguage.SetMode(language);
                var session = Roster();
                var players = History(session, DateTimeOffset.UtcNow);
                using var overlay = new BattleOverlayController(null!, null!, null!, null!,
                    BattleOverlayTests.Proxy<IChampionCatalog>((method, args) => method.Name == "GetDisplayName"
                        ? Heroes[(int)args[0]! - 1] : null));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(BattleOverlayController).GetField("_account", flags)!.SetValue(overlay, "owner-2");
                overlay.SetPreviewData(session, players);
                var game = new Rectangle(0, 0, width, height);
                foreach (var layout in new[] { BattleOverlayLayout.Standard, BattleOverlayLayout.Compact,
                             BattleOverlayLayout.Classic, BattleOverlayLayout.Standard })
                {
                    overlay.ConfigureLayout(layout);
                    overlay.ClientSize = BattleOverlayController.CalculatePanelSize(game, game, layout);
                    using var surface = new Bitmap(overlay.ClientSize.Width, overlay.ClientSize.Height);
                    overlay.DrawToBitmap(surface, new Rectangle(Point.Empty, overlay.ClientSize));
                    if (Environment.GetEnvironmentVariable("BATTLE_OVERLAY_PREVIEW_DIR") is { Length: > 0 } folder)
                    {
                        Directory.CreateDirectory(folder);
                        surface.Save(Path.Combine(folder, $"intel-{language}-{width}-{layout}.png"), ImageFormat.Png);
                    }
                    if (layout == BattleOverlayLayout.Classic) continue;
                    var frame = Assert.IsType<BattleBrief>(typeof(BattleOverlayController).GetField("_brief", flags)!.GetValue(overlay));
                    Assert.True(frame.Board.Aligned);
                    Assert.True(frame.Board.Blue.Rows[2].Self);
                    Assert.Equal("owner-7", frame.Board.Red.Rows[2].Member.Puuid);
                    Assert.False(frame.Parties.Find("owner-1")!.IsInferred);
                    var group = Assert.IsType<BattleParty>(frame.Parties.Find("owner-6"));
                    Assert.True(group.IsInferred);
                    Assert.Equal(6, group.Together);
                    Assert.Equal(20, group.SampleSize);
                    Assert.Equal(2, frame.Encounters["owner-7"].Count);
                    Assert.False(frame.Encounters["owner-7"].Allies);
                    Assert.DoesNotContain("%", BattleOverlayController.HeroRecord(frame.Board.Blue.Rows[0], true));
                    Assert.Null(frame.Board.Red.Rows[3].Player!.History.Performance);
                    Assert.Null(BattleBrief.Rating(frame.Board.Red.Rows[4]));
                    var stats = Assert.IsType<BattlePerformance>(frame.Board.Blue.Rows[2].Player!.History.Performance);
                    for (int k = 0; k < 6; k++) Assert.NotNull(stats[k]);
                }
            }
            finally { UiLanguage.SetMode(original); }
        });
}
