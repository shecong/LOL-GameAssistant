using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Settings;
using System.Reflection;
using Xunit;
using static LOL_GameAssistant.UiTests.BattleOverlayTests;

namespace LOL_GameAssistant.UiTests;

public sealed class BattleOverlayLayoutsTests
{
    private static readonly Rectangle Game = new(0, 0, 1280, 720);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(320, 200)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(3440, 1440)]
    [InlineData(3840, 2160)]
    public void StandardAndClassicRetainOriginalSizeAndCompactFitsInside(int width, int height)
    {
        var area = new Rectangle(0, 0, width, height);
        var original = BattleOverlayController.CalculateSize(area, area);
        Assert.InRange(original.Width, 1, Math.Max(1, (int)(width * .9)));
        Assert.InRange(original.Height, 1, Math.Max(1, (int)(height * .85)));
        Assert.Equal(original, BattleOverlayController.CalculatePanelSize(area, area, BattleOverlayLayout.Standard));
        Assert.Equal(original, BattleOverlayController.CalculatePanelSize(area, area, BattleOverlayLayout.Classic));
        var compact = BattleOverlayController.CalculatePanelSize(area, area, BattleOverlayLayout.Compact);
        Assert.InRange(compact.Width, 1, Math.Max(1, original.Width - 1));
        Assert.InRange(compact.Height, 1, Math.Max(1, original.Height - 1));
    }

    [Fact]
    public void PanelUsesVisiblePartOnNegativeCoordinateMonitorAndFallsBackForEmptyGameBounds()
    {
        var screen = new Rectangle(-1920, 0, 1920, 1080);
        var game = new Rectangle(-800, 400, 1280, 720);
        var visible = new Rectangle(-800, 400, 800, 680);
        foreach (var layout in Enum.GetValues<BattleOverlayLayout>())
        {
            Assert.Equal(BattleOverlayController.CalculatePanelSize(visible, screen, layout),
                BattleOverlayController.CalculatePanelSize(game, screen, layout));
            Assert.Equal(BattleOverlayController.CalculatePanelSize(screen, screen, layout),
                BattleOverlayController.CalculatePanelSize(Rectangle.Empty, screen, layout));
            Assert.Equal(new Size(1, 1), BattleOverlayController.CalculatePanelSize(Rectangle.Empty, Rectangle.Empty, layout));
        }
    }

    [Fact]
    public void SwitchingVisibleLayoutRepaintsWithoutRestartingReadsAndClassicRestoresSize() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var bridge = new RecordingGameOverlay();
            var reads = new PendingReads();
            using var overlay = reads.Create(bridge);
            overlay.StartTracking();
            overlay.ShowForGame(Game, "F10");
            var original = BattleOverlayController.CalculateSize(Game, Screen.FromRectangle(Game).Bounds);
            Assert.Equal(original, Frame(bridge).Size);
            int[] standard = Samples(Frame(bridge));
            foreach (var layout in new[] { BattleOverlayLayout.Compact, BattleOverlayLayout.Classic, (BattleOverlayLayout)99 })
            {
                int published = bridge.PublishedPanels;
                overlay.ConfigureLayout(layout);
                SecondPhaseRegressionTests.PumpUntil(() => bridge.PublishedPanels > published);
                Assert.Equal(overlay.ClientSize, Frame(bridge).Size);
                if (layout == BattleOverlayLayout.Compact)
                    Assert.True(overlay.ClientSize.Width < original.Width && overlay.ClientSize.Height < original.Height);
                else
                    Assert.Equal(original, overlay.ClientSize);
                if (layout == BattleOverlayLayout.Classic) Assert.NotEqual(standard, Samples(Frame(bridge)));
                if (!Enum.IsDefined(layout)) Assert.Equal(standard, Samples(Frame(bridge)));
            }
            Assert.False(Assert.Single(reads.Rosters).Token.IsCancellationRequested);
            Assert.False(Assert.Single(reads.Scores).Token.IsCancellationRequested);

            reads.Rosters[0].Source.SetResult(null);
            reads.Scores[0].Source.SetResult([Dead]);
            SecondPhaseRegressionTests.PumpUntil(() => CurrentScores(overlay)?.FirstOrDefault() == Dead);
            foreach (var layout in new[] { BattleOverlayLayout.Compact, BattleOverlayLayout.Classic })
            {
                overlay.ConfigureLayout(layout);
                overlay.ShowForGame(Game, "F10");
                Assert.Same(Dead, Assert.Single(CurrentScores(overlay)!));
            }
            Assert.Single(reads.Rosters);
            Assert.Single(reads.Scores);
        });

    [Theory]
    [InlineData(BattleOverlayLayout.Standard, false)]
    [InlineData(BattleOverlayLayout.Compact, true)]
    public void SwitchingToClassicImmediatelyRequestsMissingOrEmptyScores(BattleOverlayLayout layout, bool empty) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            int reads = 0;
            var lobby = Proxy<ILobbyService>((_, _) => Task.FromResult<ActiveGameSnapshot?>(null));
            var live = Proxy<ILiveClientGameStateService>((_, _) =>
                Task.FromResult<IReadOnlyList<LiveScoreboardPlayer>?>(++reads > 1 ? [Dead] : empty ? [] : null));
            using var overlay = new BattleOverlayController(lobby, null!, live, null!, null!);
            overlay.ConfigureLayout(layout);
            overlay.StartTracking();
            overlay.ShowForGame(Game, "F10");
            Assert.Equal(1, reads);
            overlay.ConfigureLayout(BattleOverlayLayout.Classic);
            Assert.Equal(2, reads);
            Assert.Same(Dead, Assert.Single(CurrentScores(overlay)!));
        });

    [Theory]
    [InlineData(BattleOverlayLayout.Standard)]
    [InlineData(BattleOverlayLayout.Compact)]
    public void UnpaintedScoreChangesAreReadyWhenSwitchingToClassic(BattleOverlayLayout layout) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var latest = Dead;
            int reads = 0, icons = 0;
            var lobby = Proxy<ILobbyService>((_, _) => Task.FromResult<ActiveGameSnapshot?>(null));
            var live = Proxy<ILiveClientGameStateService>((_, _) =>
            {
                reads++;
                return Task.FromResult<IReadOnlyList<LiveScoreboardPlayer>?>([latest]);
            });
            var assets = Proxy<IGameAssetService>((_, _) => { icons++; return Task.FromResult<GameAsset?>(null); });
            using var overlay = new BattleOverlayController(lobby, null!, live, assets, null!);
            overlay.ConfigureLayout(layout);
            overlay.StartTracking();
            overlay.ShowForGame(Game, "F10");
            using var image = new Bitmap(overlay.ClientSize.Width, overlay.ClientSize.Height);
            overlay.DrawToBitmap(image, new Rectangle(Point.Empty, overlay.ClientSize));
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var field = typeof(BattleOverlayController).GetField("_brief", flags)!;
            var original = Assert.IsType<BattleBrief>(field.GetValue(overlay));
            latest = Dead with { Kills = 12, Loadout = new(null, null, null, new(4, "闪现"), null) };
            var refresh = typeof(BattleOverlayController).GetMethod("RefreshScoresAsync", flags)!;
            Assert.True(((Task)refresh.Invoke(overlay, [CancellationToken.None])!).IsCompletedSuccessfully);
            Assert.Same(original, field.GetValue(overlay));
            Assert.Equal(0, icons);
            overlay.ConfigureLayout(BattleOverlayLayout.Classic);
            Assert.Same(latest, Assert.Single(CurrentScores(overlay)!));
            Assert.Equal(2, reads);
            Assert.Equal(1, icons);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingDuringBothReadsCancelsThemAndLateResultsCannotReshowThePanel(bool dispose) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var bridge = new RecordingGameOverlay();
            var reads = new PendingReads();
            using var overlay = reads.Create(bridge);
            overlay.ShowForGame(Game, "F10");
            overlay.StartTracking();
            var roster = Assert.Single(reads.Rosters);
            var scores = Assert.Single(reads.Scores);
            int published = bridge.PublishedPanels;
            if (dispose) overlay.Dispose();
            else overlay.StopTracking();
            Assert.True(roster.Token.IsCancellationRequested);
            Assert.True(scores.Token.IsCancellationRequested);
            roster.Source.SetResult(new ActiveGameSnapshot { TeamOne = [new() { SummonerName = "old" }] });
            scores.Source.SetResult([Dead]);
            System.Windows.Forms.Application.DoEvents();
            Assert.Null(CurrentScores(overlay));
            Assert.False(overlay.OverlayVisible);
            Assert.Equal(published, bridge.PublishedPanels);
            Assert.Empty(bridge.Panels);
        });

    [Fact]
    public void ReleasingAndHoldingAgainNeverReplaysLastDeathOrAcceptsLateScores() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var bridge = new RecordingGameOverlay();
            var reads = new PendingReads();
            using var overlay = reads.Create(bridge);
            overlay.StartTracking();
            overlay.ShowForGame(Game, "F10");
            int[] waiting = Samples(Frame(bridge));
            int first = bridge.PublishedPanels;
            reads.Scores[0].Source.SetResult([Dead]);
            SecondPhaseRegressionTests.PumpUntil(() => bridge.PublishedPanels > first);
            Assert.Equal(25, Assert.Single(CurrentScores(overlay)!).RespawnSeconds);
            Assert.NotEqual(waiting, Samples(Frame(bridge)));
            overlay.Hide();
            Assert.True(reads.Rosters[0].Token.IsCancellationRequested);
            Assert.Null(CurrentScores(overlay));
            Assert.Empty(bridge.Panels);

            overlay.ShowForGame(Game, "F10");
            Assert.Equal(waiting, Samples(Frame(bridge)));
            var old = reads.Scores[1];
            overlay.Hide();
            Assert.True(old.Token.IsCancellationRequested);
            Assert.True(reads.Rosters[1].Token.IsCancellationRequested);
            overlay.ShowForGame(Game, "F10");
            var alive = Dead with { IsDead = false, RespawnSeconds = null };
            reads.Scores[2].Source.SetResult([alive]);
            SecondPhaseRegressionTests.PumpUntil(() => CurrentScores(overlay)?.FirstOrDefault() == alive);
            old.Source.SetResult([Dead]);
            System.Windows.Forms.Application.DoEvents();
            Assert.Same(alive, Assert.Single(CurrentScores(overlay)!));
        });

    [Theory]
    [InlineData(BattleOverlayLayout.Standard)]
    [InlineData(BattleOverlayLayout.Compact)]
    [InlineData(BattleOverlayLayout.Classic)]
    public void AllLayoutsPaintBothRostersWithFullPartialAndMissingScores(BattleOverlayLayout layout) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var overlay = CreateOverlay();
            overlay.ConfigureLayout(layout);
            string[] lanes = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"];
            foreach (var (count, queue, mode) in new[] { (5, 420, "CLASSIC"), (6, 450, "ARAM"), (8, 1700, "CHERRY") })
            {
                var area = count == 5 ? Game : new Rectangle(0, 0, 1920, 1080);
                var size = overlay.ClientSize = BattleOverlayController.CalculatePanelSize(area, area, layout);
                using var image = new Bitmap(size.Width, size.Height);
                var bounds = new Rectangle(Point.Empty, size);
                overlay.SetPreviewData(new(), []);
                overlay.DrawToBitmap(image, bounds);
                int[] emptyBlue = Samples(image), emptyRed = Samples(image, red: true);
                var members = Enumerable.Range(0, count * 2).Select(i => new GameTeamMember
                {
                    Puuid = $"p{i}", ChampionId = i % 2 == 0 ? 22 : 99,
                    SummonerName = $"很长的玩家昵称测试{i}#CN1", Position = lanes[i % 5]
                }).ToArray();
                var session = new ActiveGameSnapshot
                {
                    TeamOne = members[..count], TeamTwo = members[count..], QueueId = queue, GameMode = mode,
                    ExpectedPlayersPerTeam = count
                };
                var players = members.Select(m => BattleOverlayPlayer.Create(m, m.SummonerName, null, [], queue, mode));
                var scores = members.Select((m, i) => Dead with
                {
                    RiotId = m.SummonerName, Team = i < count ? "ORDER" : "CHAOS",
                    IsDead = i == 0, RespawnSeconds = i == 0 ? 25 : null,
                    Loadout = new(new(8005, "强攻"), null, null, new(4, "闪现"), new(7, "治疗术"))
                }).ToArray();
                overlay.SetPreviewData(session, players, count switch { 5 => scores, 6 => scores[..3], _ => null });
                overlay.DrawToBitmap(image, bounds);
                Assert.NotEqual(emptyBlue, Samples(image));
                Assert.NotEqual(emptyRed, Samples(image, red: true));
            }
        });

    private static readonly LiveScoreboardPlayer Dead = new("test#A", "test", "ORDER", 3, 2, 4, 60, 8)
        { Level = 10, IsDead = true, RespawnSeconds = 25, ChampionName = "寒冰射手" };

    private static Bitmap Frame(RecordingGameOverlay bridge) => bridge.Panels[GameOverlayPanelKind.Battle].Image!;

    // 只对比同一进程绘制的左右玩家区域，避免依赖机器字体或固定颜色。
    private static int[] Samples(Bitmap image, bool red = false) =>
        (from y in Enumerable.Range(5, 12)
         from x in Enumerable.Range(red ? 11 : 1, 9)
         select image.GetPixel(image.Width * x / 20, image.Height * y / 20).ToArgb()).ToArray();

    private static IReadOnlyList<LiveScoreboardPlayer>? CurrentScores(BattleOverlayController overlay) =>
        (IReadOnlyList<LiveScoreboardPlayer>?)typeof(BattleOverlayController)
            .GetField("_scores", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(overlay);

    private sealed class PendingReads
    {
        internal readonly List<(CancellationToken Token, TaskCompletionSource<ActiveGameSnapshot?> Source)> Rosters = [];
        internal readonly List<(CancellationToken Token, TaskCompletionSource<IReadOnlyList<LiveScoreboardPlayer>?> Source)> Scores = [];

        internal BattleOverlayController Create(RecordingGameOverlay bridge)
        {
            var lobby = Proxy<ILobbyService>((_, args) =>
            {
                var source = new TaskCompletionSource<ActiveGameSnapshot?>();
                Rosters.Add(((CancellationToken)args[0]!, source));
                return source.Task;
            });
            var live = Proxy<ILiveClientGameStateService>((_, args) =>
            {
                var source = new TaskCompletionSource<IReadOnlyList<LiveScoreboardPlayer>?>();
                Scores.Add(((CancellationToken)args[0]!, source));
                return source.Task;
            });
            var champions = Proxy<IChampionCatalog>((method, _) => method.Name == "FindIdByDisplayName" ? 22 : "寒冰射手");
            return new(lobby, null!, live, null!, champions, bridge);
        }
    }
}
