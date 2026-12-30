using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Infrastructure.Settings;
using System.Reflection;
using Xunit;
using Button = AntdUI.Button;

namespace LOL_GameAssistant.UiTests;

public sealed class ChampSelectCompanionTests
{
    private static void ShowClient(Form client)
    {
        // 批量创建窗体时系统默认的级联坐标可能已偏离屏幕。等桌面合成器确认窗口可见后再测跟随。
        if (!client.IsHandleCreated)
        {
            client.StartPosition = FormStartPosition.Manual;
            client.Location = Screen.PrimaryScreen!.WorkingArea.Location + new Size(24, 24);
        }
        client.Show();
        SecondPhaseRegressionTests.PumpUntil(() =>
            ChampSelectCompanionForm.TryGetVisibleClientBounds(client.Handle, out _));
    }

    [Fact]
    public void WindowEnumerationFindsVisibleClientWithoutUsingMainWindowHandle() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var hidden = new Form { Size = new Size(1400, 900), ShowInTaskbar = false, Opacity = 0 };
                using var client = new Form { Size = new Size(900, 600), ShowInTaskbar = false, Opacity = 0 };
                using var auxiliary = new Form { Size = new Size(100, 100), ShowInTaskbar = false, Opacity = 0 };
                hidden.Show(); hidden.Hide(); ShowClient(client); auxiliary.Show();
                var ids = new HashSet<int> { Environment.ProcessId };
                Assert.True(ChampSelectCompanionForm.TryFindClientWindow(ids, client.Handle, out var handle, out var bounds));
                Assert.Equal(client.Handle, handle);
                Assert.Equal(client.Bounds, bounds);
                client.Hide();
                // 全套测试可能同时存在本进程的其他窗体；隐藏窗口和小型辅助窗口均不能被选中。
                if (ChampSelectCompanionForm.TryFindClientWindow(ids, auxiliary.Handle, out handle, out _))
                {
                    Assert.NotEqual(client.Handle, handle);
                    Assert.NotEqual(hidden.Handle, handle);
                    Assert.NotEqual(auxiliary.Handle, handle);
                }
                ShowClient(client);
                Assert.True(ChampSelectCompanionForm.TryFindClientWindow(ids, client.Handle, out handle, out _));
                Assert.Equal(client.Handle, handle);
                Assert.False(ChampSelectCompanionForm.TryFindClientWindow(new HashSet<int>(), client.Handle, out _, out _));
            });

    [Fact]
    public void WindowEnumerationPrefersForegroundClientAndRejectsMinimizedClient() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var large = new Form { Size = new Size(1200, 800), ShowInTaskbar = false, Opacity = 0 };
                using var active = new Form { Size = new Size(800, 500), ShowInTaskbar = false, Opacity = 0 };
                ShowClient(large); ShowClient(active);
                var ids = new HashSet<int> { Environment.ProcessId };
                Assert.True(ChampSelectCompanionForm.TryFindClientWindow(ids, active.Handle, out var handle, out _));
                Assert.Equal(active.Handle, handle);
                active.WindowState = FormWindowState.Minimized;
                Assert.True(ChampSelectCompanionForm.TryFindClientWindow(ids, active.Handle, out handle, out _));
                Assert.NotEqual(active.Handle, handle);
                Assert.True(ChampSelectCompanionForm.TryGetVisibleClientBounds(handle, out _));
            });

    [Theory]
    [InlineData(450, "")]
    [InlineData(0, "ARAM")]
    [InlineData(2400, "KIWI")]
    public void AramBenchRemainsAvailableAfterModeResolvesAndSupportsSwap(int queueId, string mode) => MatchListScrollingTests.OnUiThread(() =>
            {
                int swappedChampion = 0;
                using var fixture = new Fixture(featureHandler: (_, args) =>
                {
                    swappedChampion = (int)args[0]!;
                    return Task.FromResult(new ClientFeatureResult(true, "已交换"));
                });
                fixture.Lobby.SetResult(new LobbySnapshot { QueueId = queueId, GameMode = mode });
                fixture.Game.SetResult(null);
                fixture.Selection.SetResult(Snapshot(22, 99));
                fixture.Form.StartTracking();
                System.Windows.Forms.Application.DoEvents();
                Assert.Equal([22, 99], BenchIds(fixture.Form));
                var button = Children(fixture.Form).OfType<Button>().Single(button => button.Tag is 22);
                // PerformClick requires a visible form; invoke the same click event without needing the game client.
                typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(button, [EventArgs.Empty]);
                Assert.Equal(22, swappedChampion);
                fixture.Form.ObserveChampionSelection(Snapshot(99));
                Assert.Equal([99], BenchIds(fixture.Form));
            });

    [Fact]
    public void ClassicModeDoesNotShowBenchChoices() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var fixture = new Fixture();
                fixture.Lobby.SetResult(new LobbySnapshot { QueueId = 430, GameMode = "CLASSIC" });
                fixture.Game.SetResult(null);
                fixture.Form.StartTracking();
                fixture.Form.ObserveChampionSelection(Snapshot(22, 99));
                System.Windows.Forms.Application.DoEvents();
                Assert.Empty(BenchIds(fixture.Form));
            });

    [Fact]
    public void BenchDockKeepsLegacyDefaultAndPersistsEdgeAndOffsetSeparately()
    {
        var settings = LegacySettingsMapper.ToDomain(new());
        Assert.Equal("Embedded", settings.ChampSelectBenchDock);
        Assert.Equal(500, settings.ChampSelectBenchDockOffset);
        var changes = new SettingsCoordinator();
        changes.Observe(settings);
        settings.ChampSelectBenchDock = "Left";
        Assert.True(changes.Observe(settings).HasFlag(SettingsChange.Overlays));
        settings.ChampSelectBenchDockOffset = 375;
        Assert.True(changes.Observe(settings).HasFlag(SettingsChange.Overlays));
        var restored = LegacySettingsMapper.ToDomain(LegacySettingsMapper.ToLegacy(settings));
        Assert.Equal("Left", restored.ChampSelectBenchDock);
        Assert.Equal(375, restored.ChampSelectBenchDockOffset);
    }

    [Theory]
    [InlineData("Top", true)]
    [InlineData("Bottom", true)]
    [InlineData("Left", false)]
    [InlineData("Right", false)]
    public void DockPositionTracksClientRatherThanScreenCoordinates(string edge, bool horizontal)
    {
        var work = new Rectangle(-1920, -50, 1920, 1200);
        var client = new Rectangle(-1600, 160, 1200, 800);
        var size = horizontal ? new Size(400, 76) : new Size(112, 400);
        var desired = new Point(client.Left + 600, client.Top + 300);
        int offset = BenchDockLayout.Offset(client, size, edge, desired);
        Assert.Equal(750, offset);
        var first = BenchDockLayout.Place(client, work, size, edge, offset, 96);
        Assert.True(work.Contains(first));
        Assert.False(first.IntersectsWith(client));
        Assert.Equal(edge, BenchDockLayout.NearestEdge(client,
            new Point(first.Left + first.Width / 2, first.Top + first.Height / 2), "Embedded", 96));

        var moved = new Rectangle(250, 240, 1400, 900);
        var scaled = horizontal ? new Size(600, 114) : new Size(168, 600);
        var second = BenchDockLayout.Place(moved, new Rectangle(0, 0, 2048, 1536), scaled, edge, offset, 144);
        Assert.Equal(horizontal ? moved.Left + 600 : moved.Top + 225, horizontal ? second.Left : second.Top);
        Assert.Equal(offset, BenchDockLayout.Offset(moved, scaled, edge, second.Location));

        // 客户端占满工作区时靠内显示，仍紧贴所选边。
        var inset = BenchDockLayout.Place(work, work, size, edge, offset, 96);
        Assert.True(work.Contains(inset));
        int EdgeOf(Rectangle bounds) => edge switch
        {
            "Top" => bounds.Top, "Bottom" => bounds.Bottom, "Left" => bounds.Left, _ => bounds.Right
        };
        Assert.Equal(EdgeOf(work), EdgeOf(inset));
    }

    [Fact]
    public void DockDragClampsToBothEndsAndKeepsCurrentEdgeNearCorners()
    {
        var client = new Rectangle(100, 100, 1000, 600);
        var size = new Size(120, 300);
        Assert.Equal(0, BenchDockLayout.Offset(client, size, "Left", new Point(90, -150)));
        Assert.Equal(1000, BenchDockLayout.Offset(client, size, "Left", new Point(90, 800)));
        Assert.Equal("Left", BenchDockLayout.NearestEdge(client, new Point(103, 101), "Left", 96));
        Assert.Equal("Top", BenchDockLayout.NearestEdge(client, new Point(300, 90), "Left", 96));
        var inset = BenchDockLayout.Place(client, client, size, "Left", 500, 96);
        Assert.Equal("Left", BenchDockLayout.NearestEdge(client, new Point(185, 105), "Left", 96, inset));
        Assert.Equal("Top", BenchDockLayout.NearestEdge(client, new Point(310, 105), "Left", 96, inset));
    }

    [Theory]
    [InlineData(450)]
    [InlineData(2400)]
    [InlineData(3270)]
    public void DetachedBenchWorksWithoutTeamHoverAndCanReturnToCompanion(int queue) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            int swapped = 0;
            using var fixture = new Fixture(() => new Rectangle(100, 100, 900, 600), (_, args) =>
            {
                swapped = (int)args[0]!;
                return Task.FromResult(new ClientFeatureResult(true, "已交换"));
            });
            fixture.Lobby.SetResult(new LobbySnapshot { QueueId = queue });
            fixture.Game.SetResult(null);
            fixture.Selection.SetResult(Snapshot(22, 99));
            var form = fixture.Form;
            form.SetTeamHoverEnabled(false);
            form.SetBenchDock("Bottom", 500);
            form.StartTracking(hoverOnly: true);
            PumpUntil(() => BenchWindow(form)?.Visible == true);
            var bar = Assert.IsType<BenchQuickSwitchForm>(BenchWindow(form));
            Assert.False(form.Visible);
            Assert.False(bar.ShowInTaskbar);
            Assert.Equal([22, 99], BenchIds(bar));
            Children(bar).OfType<Button>().Single(button => button.Tag is 22).PerformClick();
            Assert.Equal(22, swapped);

            form.SetHoverMode(false);
            form.SetBenchDock("Embedded", 500);
            PumpUntil(() => BenchWindow(form)?.Visible != true);
            Assert.Equal([22, 99], BenchIds(form));
            form.ObserveChampionSelection(Snapshot(99));
            Assert.Equal([99], BenchIds(form));
        });

    [Fact]
    public void DetachedBenchHidesWithClientAndStaysHiddenAfterTrackingStops() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            Rectangle? bounds = new Rectangle(100, 100, 900, 600);
            using var fixture = new Fixture(() => bounds, clientTopMost: () => true);
            fixture.Lobby.SetResult(new LobbySnapshot { QueueId = 450 });
            fixture.Game.SetResult(null);
            fixture.Selection.SetResult(Snapshot(22));
            var form = fixture.Form;
            form.StartTracking();
            form.SetBenchDock("Right", 750);
            PumpUntil(() => BenchWindow(form)?.Visible == true);
            bounds = null;
            form.SyncClientVisibility();
            Assert.False(BenchWindow(form)?.Visible == true);
            bounds = new Rectangle(180, 120, 800, 500);
            form.SyncClientVisibility();
            PumpUntil(() => BenchWindow(form)?.Visible == true);
            form.StopTracking();
            form.SyncClientVisibility();
            Assert.False(BenchWindow(form)?.Visible == true);
        });

    [Fact]
    public void DetachedBenchIgnoresClassicDraftWithStaleBenchIds() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var fixture = new Fixture(() => new Rectangle(100, 100, 900, 600));
        fixture.Lobby.SetResult(new LobbySnapshot { QueueId = 430, GameMode = "CLASSIC" });
        fixture.Game.SetResult(null);
        fixture.Selection.SetResult(Snapshot(22, 99));
        fixture.Form.SetBenchDock("Top", 500);
        fixture.Form.StartTracking();
        fixture.Form.SyncClientVisibility();
        Assert.False(BenchWindow(fixture.Form)?.Visible == true);
        Assert.Empty(BenchIds(fixture.Form));
    });

    private static BenchQuickSwitchForm? BenchWindow(ChampSelectCompanionForm form) =>
        SecondPhaseRegressionTests.Field<BenchQuickSwitchForm?>(form, "_benchWindow");

    [Fact]
    public void BenchEventsRenderWhileModeAndPlayerRequestsRemainPending() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var fixture = new Fixture();
                fixture.Form.StartTracking();
                fixture.Form.ObserveChampionSelection(Snapshot(777));
                Assert.Equal([777], BenchIds(fixture.Form));
                Assert.False(fixture.Lobby.Task.IsCompleted);
                Assert.False(fixture.Player.Task.IsCompleted);

                fixture.Form.ObserveChampionSelection(Snapshot(22, 99));
                Assert.Equal([22, 99], BenchIds(fixture.Form));
                fixture.Form.ObserveChampionSelection(Snapshot());
                Assert.Empty(BenchIds(fixture.Form));
            });

    [Fact]
    public void CompanionHidesOnClientMinimizeAndReturnsOnRestoreWhileDataPending() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var client = new Form { Size = new Size(900, 600), Opacity = 0, ShowInTaskbar = false };
                ShowClient(client);
                using var fixture = new Fixture(() => ChampSelectCompanionForm.TryGetVisibleClientBounds(client.Handle, out var bounds)
                    ? bounds : null);
                fixture.Form.StartTracking();
                Assert.True(fixture.Form.SyncClientVisibility());
                Assert.True(fixture.Form.Visible);
                client.WindowState = FormWindowState.Minimized;
                Assert.False(fixture.Form.SyncClientVisibility());
                Assert.False(fixture.Form.Visible);
                client.WindowState = FormWindowState.Normal;
                SecondPhaseRegressionTests.PumpUntil(() =>
                    ChampSelectCompanionForm.TryGetVisibleClientBounds(client.Handle, out _));
                Assert.True(fixture.Form.SyncClientVisibility());
                Assert.True(fixture.Form.Visible);
                Assert.False(fixture.Lobby.Task.IsCompleted);
                Assert.False(fixture.Player.Task.IsCompleted);
            });

    [Fact]
    public void HiddenClientHidesCompanionAndStoppedTrackingDoesNotReshowIt() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var client = new Form { Size = new Size(900, 600), Opacity = 0, ShowInTaskbar = false };
                ShowClient(client);
                using var fixture = new Fixture(() => ChampSelectCompanionForm.TryGetVisibleClientBounds(client.Handle, out var bounds)
                    ? bounds : null);
                fixture.Form.StartTracking();
                Assert.True(fixture.Form.Visible);
                client.Hide();
                Assert.False(fixture.Form.SyncClientVisibility());
                Assert.False(fixture.Form.Visible);
                fixture.Form.StopTracking();
                ShowClient(client);
                Assert.False(fixture.Form.SyncClientVisibility());
                Assert.False(fixture.Form.Visible);
            });

    [Fact]
    public void OlderHttpResponseDoesNotOverwriteNewerBenchEvent() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var fixture = new Fixture();
                fixture.Form.StartTracking();
                fixture.Form.ObserveChampionSelection(Snapshot(777));
                fixture.Selection.SetResult(Snapshot(22));
                System.Windows.Forms.Application.DoEvents();
                Assert.Equal([777], BenchIds(fixture.Form));
                fixture.Form.StopTracking();
                fixture.Form.ObserveChampionSelection(Snapshot(99));
                Assert.Empty(BenchIds(fixture.Form));
            });

    [Fact]
    public void CompanionReadsAndFollowsNativeClientTopMostFlag() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var client = new Form { Size = new Size(900, 600), Opacity = 0, ShowInTaskbar = false };
                ShowClient(client);
                using var fixture = new Fixture(() => ChampSelectCompanionForm.TryGetVisibleClientBounds(client.Handle, out var bounds)
                    ? bounds : null, clientTopMost: () => ChampSelectCompanionForm.IsClientWindowTopMost(client.Handle));
                fixture.Form.StartTracking();
                Assert.False(fixture.Form.TopMost);
                client.TopMost = true;
                fixture.Form.SyncClientVisibility();
                Assert.True(fixture.Form.TopMost);
                client.TopMost = false;
                fixture.Form.SyncClientVisibility();
                Assert.False(fixture.Form.TopMost);
                client.TopMost = true;
                fixture.Form.SyncClientVisibility();
                client.Hide();
                Assert.False(fixture.Form.SyncClientVisibility());
                Assert.False(fixture.Form.TopMost);
                ShowClient(client);
                Assert.True(fixture.Form.SyncClientVisibility());
                Assert.True(fixture.Form.TopMost);
                Assert.False(ChampSelectCompanionForm.IsClientWindowTopMost(IntPtr.Zero));
            });

    [Fact]
    public void CompanionFollowsClientTopMostEvenWhenDataPending() => MatchListScrollingTests.OnUiThread(() =>
            {
                bool topMost = false;
                using var fixture = new Fixture(() => new Rectangle(100, 100, 900, 600), clientTopMost: () => topMost);
                Assert.False(fixture.Form.TopMost);
                fixture.Form.StartTracking();
                Assert.True(fixture.Form.Visible);
                Assert.False(fixture.Form.TopMost);
                topMost = true;
                fixture.Form.SyncClientVisibility();
                Assert.True(fixture.Form.TopMost);
                topMost = false;
                fixture.Form.SyncClientVisibility();
                Assert.True(fixture.Form.Visible);
                Assert.False(fixture.Form.TopMost);
                Assert.False(fixture.Player.Task.IsCompleted);
                topMost = true;
                fixture.Form.SyncClientVisibility();
                Assert.True(fixture.Form.TopMost);
                fixture.Form.StopTracking();
                Assert.False(fixture.Form.TopMost);
                Assert.False(fixture.Form.Visible);
            });

    [Fact]
    public void HiddenClientAndOpenBuildPickerSuppressTopMost() => MatchListScrollingTests.OnUiThread(() =>
            {
                Rectangle? bounds = new Rectangle(100, 100, 900, 600);
                var pending = new TaskCompletionSource<string>();
                using var fixture = new Fixture(() => bounds, clientTopMost: () => true,
                    openBuildPicker: _ => pending.Task);
                fixture.Form.StartTracking();
                Assert.True(fixture.Form.TopMost);
                Task opened = fixture.Form.ChooseBuildAsync();
                fixture.Form.SyncClientVisibility();
                Assert.False(fixture.Form.TopMost);
                Assert.False(fixture.Form.Visible);
                pending.SetResult("完成");
                PumpUntil(() => opened.IsCompleted);
                Assert.True(fixture.Form.TopMost);
                bounds = null;
                fixture.Form.SyncClientVisibility();
                Assert.False(fixture.Form.TopMost);
                Assert.False(fixture.Form.Visible);
            });

    [Theory]
    [InlineData(-1920, 96)]
    [InlineData(0, 144)]
    public void CompanionCanUseVerticalSpaceWhenBothSidesAreBlocked(int origin, int dpi)
    {
        var work = new Rectangle(origin, 0, 1920, 1440);
        var client = new Rectangle(origin + 100, 0, 1720, 700);
        var result = ChampSelectCompanionForm.CompanionBounds(client, work, dpi);
        Assert.True(work.Contains(result));
        Assert.False(result.IntersectsWith(client));
    }

    [Fact]
    public void FullClientShowsOnlyAnExpandableEdgeTab() => MatchListScrollingTests.OnUiThread(() =>
    {
        Rectangle work = Screen.PrimaryScreen!.WorkingArea;
        using var fixture = new Fixture(() => work);
        fixture.Form.StartTracking();
        Assert.True(fixture.Form.SyncClientVisibility());
        var tab = Children(fixture.Form).OfType<Button>().Single(b => b.Name == "companionEdgeTab");
        Assert.True(tab.Visible);
        Assert.True(fixture.Form.Width <= fixture.Form.LogicalToDeviceUnits(64));
        tab.PerformClick();
        Assert.False(tab.Visible);
        Assert.True(fixture.Form.Width >= fixture.Form.LogicalToDeviceUnits(224));
        Assert.True(work.Contains(fixture.Form.Bounds));
    });

    [Fact]
    public void CompanionResizesWithClientWithinItsScreenWorkingArea() => MatchListScrollingTests.OnUiThread(() =>
            {
                var origin = Screen.PrimaryScreen!.WorkingArea.Location;
                Rectangle client = new(origin, new Size(800, 500));
                using var fixture = new Fixture(() => client);
                fixture.Form.StartTracking();
                Assert.True(fixture.Form.SyncClientVisibility());
                AssertLayout(260, 390);

                client.Size = new Size(1600, 900);
                Assert.True(fixture.Form.SyncClientVisibility());
                AssertLayout(300, 490);

                void AssertLayout(int width, int height)
                {
                    Rectangle work = Screen.FromRectangle(client).WorkingArea;
                    var expected = ChampSelectCompanionForm.CompanionBounds(client, work, fixture.Form.DeviceDpi);
                    if (expected.IntersectsWith(client))
                    {
                        Assert.True(fixture.Form.Width <= fixture.Form.LogicalToDeviceUnits(64));
                        var tab = Children(fixture.Form).OfType<Button>().Single(b => b.Name == "companionEdgeTab");
                        tab.PerformClick();
                    }
                    if (fixture.Form.DeviceDpi == 96 && expected.Width >= width)
                        Assert.Equal(new Size(Math.Min(width, work.Width), Math.Min(height, work.Height)), fixture.Form.Size);
                    Assert.Equal(expected, fixture.Form.Bounds);
                    Assert.True(work.Contains(fixture.Form.Bounds));
                }
            });

    [Fact]
    public void BuildEntryCoalescesClicksAndDoesNotFollowClientWhileOpen() => MatchListScrollingTests.OnUiThread(() =>
            {
                int opens = 0;
                Rectangle bounds = new(100, 100, 900, 600);
                var pending = new TaskCompletionSource<string>();
                using var fixture = new Fixture(() => bounds, openBuildPicker: _ => { opens++; return pending.Task; });
                fixture.Form.StartTracking();
                Rectangle initial = fixture.Form.Bounds;
                Task first = fixture.Form.ChooseBuildAsync();
                Assert.Same(first, fixture.Form.ChooseBuildAsync());
                Assert.Equal(1, opens);
                bounds = new Rectangle(400, 200, 700, 500);
                Assert.False(fixture.Form.SyncClientVisibility());
                Assert.Equal(initial, fixture.Form.Bounds);
                Assert.False(fixture.Form.Visible);
                pending.SetResult("已应用");
                PumpUntil(() => first.IsCompleted);
                Assert.True(fixture.Form.Visible);
                Assert.NotEqual(initial, fixture.Form.Bounds);
            });

    [Fact]
    public void PreviousSelectionCannotReleaseOrOverwriteNewBuildEntry() => MatchListScrollingTests.OnUiThread(() =>
            {
                var requests = new Queue<TaskCompletionSource<string>>();
                var old = new TaskCompletionSource<string>();
                var current = new TaskCompletionSource<string>();
                requests.Enqueue(old);
                requests.Enqueue(current);
                CancellationToken oldToken = default;
                using var fixture = new Fixture(() => new Rectangle(100, 100, 900, 600),
                    openBuildPicker: token => { if (oldToken == default) oldToken = token; return requests.Dequeue().Task; });
                fixture.Form.StartTracking();
                Task first = fixture.Form.ChooseBuildAsync();
                fixture.Form.StopTracking();
                Assert.True(oldToken.IsCancellationRequested);
                fixture.Form.StartTracking();
                Task second = fixture.Form.ChooseBuildAsync();
                old.SetResult("旧结果");
                PumpUntil(() => first.IsCompleted);
                Assert.Same(second, fixture.Form.ChooseBuildAsync());
                Assert.False(fixture.Form.Visible);
                current.SetResult("新结果");
                PumpUntil(() => second.IsCompleted);
                Assert.True(fixture.Form.Visible);
                Assert.Equal("新结果", Children(fixture.Form).OfType<AntdUI.Label>().Single(label => label.Text == "新结果").Text);
            });

    [Fact]
    public void FailedBuildEntryCanBeRetriedAndStoppedEntryStaysHidden() => MatchListScrollingTests.OnUiThread(() =>
            {
                int opens = 0;
                var pending = new TaskCompletionSource<string>();
                using var fixture = new Fixture(() => new Rectangle(100, 100, 900, 600),
                    openBuildPicker: _ => ++opens == 1 ? Task.FromException<string>(new InvalidOperationException("读取失败")) : pending.Task);
                fixture.Form.StartTracking();
                fixture.Form.ChooseBuildAsync().GetAwaiter().GetResult();
                Assert.True(fixture.Form.Visible);
                Task second = fixture.Form.ChooseBuildAsync();
                Assert.Equal(2, opens);
                fixture.Form.StopTracking();
                pending.SetResult("已取消");
                PumpUntil(() => second.IsCompleted);
                Assert.False(fixture.Form.Visible);
            });

    private static void PumpUntil(Func<bool> complete)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!complete() && timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(1);
        }
        Assert.True(complete());
    }

    private static ChampionSelectionSnapshot Snapshot(params int[] ids) => new()
    {
        BenchChampionIds = ids,
        LocalPlayerCellId = 0,
        MyTeam = [new ChampionSelectionMember { CellId = 1, Puuid = "ally" }]
    };

    private static int[] BenchIds(Control control) => Children(control)
        .OfType<Button>().Where(button => button.Tag is int).Select(button => (int)button.Tag!).ToArray();

    private static IEnumerable<Control> Children(Control control) => control.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Children(child)));

    internal sealed class Fixture : IDisposable
    {
        public TaskCompletionSource<ChampionSelectionSnapshot?> Selection { get; } = new();
        public TaskCompletionSource<LobbySnapshot?> Lobby { get; } = new();
        public TaskCompletionSource<ActiveGameSnapshot?> Game { get; } = new();
        public TaskCompletionSource<PlayerProfile?> Player { get; } = new();
        public ChampSelectCompanionForm Form { get; }

        public Fixture(Func<Rectangle?>? clientBounds = null, Func<MethodInfo, object?[], object?>? featureHandler = null,
            Func<bool>? clientTopMost = null, Func<CancellationToken, Task<string>>? openBuildPicker = null,
            IApplicationSettingsStore? settingsStore = null)
        {
            Form = new ChampSelectCompanionForm(
                Service<IChampionSelectService>((_, args) => Selection.Task.WaitAsync(Token(args))),
                Service<ILobbyService>((method, args) => method.Name == "GetLobbyAsync"
                    ? Lobby.Task.WaitAsync(Token(args)) : Game.Task.WaitAsync(Token(args))),
                Service<IClientFeatureService>(featureHandler ?? ((_, _) => null)),
                Service<IChampionCatalog>((_, args) => $"英雄 {args[0]}"),
                Service<IPlayerProfileService>((_, _) => Player.Task),
                Service<IRankedStatsService>((_, _) => null),
                Service<IMatchHistoryService>((_, _) => null),
                settingsStore ?? Service<IApplicationSettingsStore>((_, _) => new AssistantSettings()), clientBounds, clientTopMost, openBuildPicker);
        }

        public void Dispose()
        {
            Form.Dispose();
            Player.TrySetResult(null);
            System.Windows.Forms.Application.DoEvents();
        }

        private static CancellationToken Token(object?[] args) => args.OfType<CancellationToken>().FirstOrDefault();
    }

    private static T Service<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        T proxy = DispatchProxy.Create<T, ServiceProxy>();
        ((ServiceProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    public class ServiceProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.DeclaringType == typeof(LOL_GameAssistant.Application.Settings.IApplicationSettingsStore)
                && method.Name == "Update")
            {
                var store = (LOL_GameAssistant.Application.Settings.IApplicationSettingsStore)this;
                var settings = store.Load();
                ((Action<LOL_GameAssistant.Domain.Settings.AssistantSettings>)args![0]!)(settings);
                settings.Normalize();
                store.Save(settings);
                return settings;
            }
            return Handler(method!, args ?? []);
        }
    }
}
