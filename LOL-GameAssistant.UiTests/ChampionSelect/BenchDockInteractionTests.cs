using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Infrastructure.Settings;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class BenchDockInteractionTests
{
    // 将消息送到真实标题控件，坐标随窗口移动重新计算，不移动系统鼠标。
    private static void Mouse(Control grip, string name, Point screen)
    {
        var local = grip.PointToClient(screen);
        var args = new MouseEventArgs(MouseButtons.Left, 1, local.X, local.Y, 0);
        typeof(Control).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(grip, [args]);
    }

    private static (Control Grip, Point Start) Press(BenchQuickSwitchForm bar)
    {
        Control grip = bar.Controls["benchDockGrip"]!;
        var start = grip.PointToScreen(new Point(12, grip.Height / 2));
        Mouse(grip, "OnMouseDown", start);
        Assert.True(grip.Capture);
        return (grip, start);
    }

    private static BenchQuickSwitchForm ShowBar(Rectangle client, Action<string, int> save)
    {
        var bar = new BenchQuickSwitchForm(save);
        bar.UpdateChoices("");
        bar.Follow(client, "Top", 500);
        bar.Show();
        return bar;
    }

    [Fact]
    public void SpanningClientChoosesTheScreenAtTheDockedEdge()
    {
        var left = new Rectangle(-1920, 0, 1920, 1080);
        var right = new Rectangle(0, 0, 1920, 1080);
        var client = new Rectangle(-1000, 160, 1400, 700);
        var vertical = new Size(146, 178);
        var horizontal = new Size(264, 72);
        Assert.True(left.Contains(BenchDockLayout.Anchor(client, vertical, "Left", 500)));
        Assert.True(right.Contains(BenchDockLayout.Anchor(client, vertical, "Right", 500)));
        Assert.True(left.Contains(BenchDockLayout.Anchor(client, horizontal, "Top", 0)));
        Assert.True(right.Contains(BenchDockLayout.Anchor(client, horizontal, "Bottom", 1000)));
        Assert.True(left.Contains(BenchDockLayout.Anchor(left, vertical, "Right", 500)));
        Assert.True(left.Contains(BenchDockLayout.Anchor(left, horizontal, "Bottom", 500)));
    }

    [Theory]
    [InlineData("Top")]
    [InlineData("Bottom")]
    [InlineData("Left")]
    [InlineData("Right")]
    public void ResizingAndDpiKeepRelativeOffsetAtBothEndsAndInBetween(string edge)
    {
        var work = new Rectangle(-2560, -275, 2560, 1440);
        bool horizontal = edge is "Top" or "Bottom";
        foreach (var dpi in new[] { 96, 120, 144, 192 })
        foreach (var offset in new[] { 0, 137, 500, 869, 1000 })
        foreach (var client in new[] { new Rectangle(-2110, 10, 1440, 850), work, new Rectangle(-900, 105, 768, 432) })
        {
            int Px(int units) => (int)Math.Round(units * dpi / 96d);
            var size = horizontal ? new Size(Px(516), Px(72)) : new Size(Px(146), Px(322));
            var bar = BenchDockLayout.Place(client, work, size, edge, offset, dpi);
            Assert.True(work.Contains(bar));
            int travel = horizontal ? client.Width - bar.Width : client.Height - bar.Height;
            int along = horizontal ? bar.Left - client.Left : bar.Top - client.Top;
            Assert.InRange(Math.Abs(along - travel * offset / 1000d), 0, 0.501);
            bool outside = edge switch
            {
                "Top" => bar.Bottom <= client.Top,
                "Bottom" => bar.Top >= client.Bottom,
                "Left" => bar.Right <= client.Left,
                _ => bar.Left >= client.Right
            };
            Assert.True(outside || client.Contains(bar));
        }
    }

    [Fact]
    public void QuickReleaseWithoutIntermediateMoveCommitsTheFinalEdge() => MatchListScrollingTests.OnUiThread(() =>
    {
        var client = Screen.PrimaryScreen!.WorkingArea;
        var saved = new List<string>();
        using var bar = ShowBar(client, (side, _) => saved.Add(side));
        var (grip, _) = Press(bar);
        Mouse(grip, "OnMouseUp", new Point(client.Right - 1, client.Top + client.Height / 2));
        Assert.Equal(["Right"], saved);
        Assert.Equal(client.Right, bar.Right);
        Assert.False(grip.Capture);
    });

    [Fact]
    public void MovingPerpendicularToClampedBarDoesNotChangeSavedOffset() => MatchListScrollingTests.OnUiThread(() =>
    {
        var work = Screen.AllScreens.MinBy(screen => screen.WorkingArea.Left)!.WorkingArea;
        var client = new Rectangle(work.Left - work.Width / 3, work.Top + work.Height / 4, work.Width, work.Height / 2);
        var saved = new List<int>();
        using var bar = ShowBar(client, (_, offset) => saved.Add(offset));
        bar.Follow(client, "Top", 0);
        Assert.Equal(work.Left, bar.Left);
        var (grip, start) = Press(bar);
        var target = new Point(start.X, start.Y + grip.Height / 2);
        Mouse(grip, "OnMouseMove", target);
        Mouse(grip, "OnMouseUp", target);
        Assert.Equal(work.Left, bar.Left);
        Assert.Empty(saved);
    });

    [Fact]
    public void ClickCaptureLossAndHidingDiscardTheDrag() => MatchListScrollingTests.OnUiThread(() =>
    {
        var client = Screen.PrimaryScreen!.WorkingArea;
        using var bar = ShowBar(client, (_, _) => Assert.Fail("A cancelled drag must not save"));
        var initial = bar.Bounds;
        var (grip, start) = Press(bar);
        Mouse(grip, "OnMouseUp", new Point(start.X + 1, start.Y));
        foreach (bool hide in new[] { false, true })
        {
            Press(bar);
            Mouse(grip, "OnMouseMove", new Point(client.Left + 1, client.Top + client.Height / 2));
            Assert.NotEqual(initial, bar.Bounds);
            if (hide) bar.Hide();
            else grip.Capture = false;
            Mouse(grip, "OnMouseUp", start);
            Assert.Equal(initial, bar.Bounds);
            Assert.False(grip.Capture);
        }
    });

    [Theory]
    [InlineData("Left")]
    [InlineData("Right")]
    [InlineData("Top")]
    [InlineData("Bottom")]
    public void FallbackPanelAndPaginatedBenchStaySeparateDuringResize(string edge) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var work = Screen.PrimaryScreen!.WorkingArea;
            var client = work;
            using var fixture = new ChampSelectCompanionTests.Fixture(() => client);
            fixture.Game.SetResult(null);
            fixture.Lobby.SetResult(new LobbySnapshot { QueueId = 2400 });
            int[] ids = Enumerable.Range(1, 10).ToArray();
            fixture.Selection.SetResult(new ChampionSelectionSnapshot { BenchChampionIds = ids });
            var form = fixture.Form;
            form.SetBenchDock(edge, 500);
            form.StartTracking();
            var bar = SecondPhaseRegressionTests.Field<BenchQuickSwitchForm>(form, "_benchWindow");
            foreach (int inset in new[] { 0, 6, 4, 0 })
            {
                client = inset == 0 ? work : Rectangle.Inflate(work, -work.Width / inset, -work.Height / inset);
                Assert.True(form.SyncClientVisibility());
                Assert.True(bar.Visible);
                Assert.False(form.Bounds.IntersectsWith(bar.Bounds), $"{edge}: {form.Bounds} / {bar.Bounds}");
                var previous = SecondPhaseRegressionTests.Field<AntdUI.Button>(bar, "_previous");
                var next = SecondPhaseRegressionTests.Field<AntdUI.Button>(bar, "_next");
                for (int i = 0; i < ids.Length && previous.Enabled; i++) previous.PerformClick();
                var seen = new List<int>();
                for (int i = 0; i < ids.Length; i++)
                {
                    foreach (Control button in bar.Choices.Controls)
                    {
                        if (!button.Visible) continue;
                        Assert.True(bar.Choices.ClientRectangle.Contains(button.Bounds));
                        seen.Add((int)button.Tag!);
                    }
                    if (!next.Enabled) break;
                    next.PerformClick();
                }
                Assert.Equal(ids, seen);
            }
        });

    [Theory]
    [InlineData("Top", "Left")]
    [InlineData("Bottom", "Right")]
    [InlineData("Left", "Bottom")]
    [InlineData("Right", "Top")]
    public void DragSavesOnlyOnReleaseAndFollowsResizedClientAfterReload(string edge, string initialEdge) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var work = Screen.PrimaryScreen!.WorkingArea;
            var client = work;
            var directory = Directory.CreateTempSubdirectory("lga-bench-drag-");
            try
            {
                string path = Path.Combine(directory.FullName, "settings.json");
                var store = new LegacyApplicationSettingsStore(path);
                using var fixture = new ChampSelectCompanionTests.Fixture(() => client, settingsStore: store);
                fixture.Game.SetResult(null);
                fixture.Lobby.SetResult(new LobbySnapshot { QueueId = 450 });
                fixture.Selection.SetResult(new ChampionSelectionSnapshot { BenchChampionIds = [22, 99] });
                var form = fixture.Form;
                form.SetTeamHoverEnabled(false);
                form.SetBenchDock(initialEdge, 500);
                form.StartTracking(hoverOnly: true);
                BenchQuickSwitchForm Window() => SecondPhaseRegressionTests.Field<BenchQuickSwitchForm>(form, "_benchWindow");
                var bar = Window();
                Assert.True(bar.Visible);
                var (grip, start) = Press(bar);
                var grab = bar.PointToClient(start);
                bool horizontal = edge is "Top" or "Bottom";
                Point OnEdge(int along) => horizontal
                    ? new Point(along + grab.X, edge == "Top" ? client.Top + 1 : client.Bottom - 1)
                    : new Point(edge == "Left" ? client.Left + 1 : client.Right - 1, along + grab.Y);
                Mouse(grip, "OnMouseMove", OnEdge(horizontal ? client.Left + client.Width / 3 : client.Top + client.Height / 3));
                form.SyncClientVisibility();
                Assert.False(File.Exists(path));
                int travel = horizontal ? client.Width - bar.Width : client.Height - bar.Height;
                int final = (horizontal ? client.Left : client.Top) + travel * 3 / 4;
                Mouse(grip, "OnMouseUp", OnEdge(final));
                Assert.True(File.Exists(path));
                var saved = new LegacyApplicationSettingsStore(path).Load();
                Assert.Equal(edge, saved.ChampSelectBenchDock);
                Assert.InRange(saved.ChampSelectBenchDockOffset, 745, 755);
                Assert.InRange(Math.Abs((horizontal ? bar.Left : bar.Top) - final), 0, (int)Math.Ceiling(travel / 2000d));
                Assert.False(grip.Capture);
                Assert.False(File.Exists(path + ".bak"));
                var docked = bar.Bounds;
                form.StopTracking();
                form.SetBenchDock(saved.ChampSelectBenchDock, saved.ChampSelectBenchDockOffset);
                form.StartTracking(hoverOnly: true);
                Assert.Equal(docked, Window().Bounds);
                client = Rectangle.Inflate(work, -work.Width / 5, -work.Height / 5);
                form.SyncClientVisibility();
                var resized = Window().Bounds;
                int available = horizontal ? client.Width - resized.Width : client.Height - resized.Height;
                int actual = horizontal ? resized.Left - client.Left : resized.Top - client.Top;
                Assert.InRange(Math.Abs(actual - available * saved.ChampSelectBenchDockOffset / 1000d), 0, 1);
                Assert.True(work.Contains(resized));
                Assert.True(edge switch
                {
                    "Top" => resized.Bottom <= client.Top || resized.Top == client.Top,
                    "Bottom" => resized.Top >= client.Bottom || resized.Bottom == client.Bottom,
                    "Left" => resized.Right <= client.Left || resized.Left == client.Left,
                    _ => resized.Left >= client.Right || resized.Right == client.Right
                });
                client = work;
                form.SyncClientVisibility();
                Assert.Equal(docked, Window().Bounds);
                Assert.False(File.Exists(path + ".bak"));
            }
            finally { directory.Delete(recursive: true); }
        });
}
