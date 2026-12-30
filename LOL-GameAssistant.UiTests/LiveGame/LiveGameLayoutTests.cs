using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Coaching;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Profiles;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class LiveGameLayoutTests
{
    [Fact]
    public void NavigationSelectorRestoresSavesAndOnlyAppearsOnMatchTab() => MatchListScrollingTests.OnUiThread(() =>
            {
                var stored = new AssistantSettings { AutoRefresh = false };
                int saves = 0;
                var store = Service<IApplicationSettingsStore>((method, args) => method.Name switch
                {
                    "Load" => stored,
                    "Save" => Save((AssistantSettings)args[0]!),
                    "GetStoragePath" => "test-settings.json",
                    _ => null
                });
                object? Save(AssistantSettings value) { stored = value; saves++; return null; }
                using var main = new GameMain(Service<ILeagueClientEventStream>((_, _) => null),
                    Service<ILobbyService>((_, _) => null), Service<IChampionSelectService>((_, _) => null),
                    Service<IClientFeatureService>((_, _) => null), store, Service<IGameClientLauncher>((_, _) => null),
                    Service<IRecommendationCoordinator>((_, _) => null));
                // Exercise native navigation without starting client monitoring, automation, or network services.
                main.Load -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), main, nameof(GameMain.GameMain_Load));
                main.Opacity = 0; main.ShowInTaskbar = false;
                main.ClientSize = new Size(1440, 840);
                main.liveGameForm.Dock = DockStyle.Fill;
                Find(main, "tab1_grid1").Controls.Add(main.liveGameForm);
                var selector = (AntdUI.Select)Find(main, "liveLayoutSelector");
                var tabs = (AntdUI.Tabs)Find(main, "tabs1");
                Assert.Equal(2, selector.Items.Count);
                Assert.Equal(1, selector.SelectedIndex);
                Assert.Equal(LiveGameLayout.PanoramicCards, main.liveGameForm.DisplayLayout);
                Assert.Equal(LiveGameLayout.PanoramicCards, ((LiveGameWorkspace)Find(main.liveGameForm, "liveGameWorkspace")).LayoutMode);
                Assert.Equal(0, saves);
                main.Show();
                System.Windows.Forms.Application.DoEvents();
                var status = Find(main, "gameFlowPhaseName");
                Assert.Same(Find(main, "HeadContent"), status.Parent);
                var phase = Assert.IsType<AntdUI.Label>(status);
                Assert.Equal("135,#FF0000,#00FF00", phase.ColorExtend);
                Assert.Equal(0, status.BackColor.A);
                Assert.True(status.Right <= Find(main, "dj_refresh").Left);
                Assert.Empty(main.Controls.Find("panel_main", true));
                Assert.True(tabs.Bottom >= main.ClientSize.Height - 4);
                Assert.False(selector.Visible);
                tabs.SelectedIndex = 1;
                System.Windows.Forms.Application.DoEvents();
                Assert.True(selector.Visible);
                Assert.True(selector.Right <= main.ClientSize.Width);
                var settingsButton = Find(main, "liveGameSettings");
                Assert.True(settingsButton.Visible);
                Assert.True(settingsButton.Left >= selector.Right);
                selector.SelectedIndex = 0;
                Assert.Equal(LiveGameLayout.Classic, stored.LiveGameLayout);
                Assert.Equal(LiveGameLayout.Classic, main.liveGameForm.DisplayLayout);
                Assert.Equal(1, saves);
                main.ClientSize = new Size(1080, 740);
                System.Windows.Forms.Application.DoEvents();
                Assert.True(selector.Right <= main.ClientSize.Width);
                Assert.True(settingsButton.Left >= selector.Right);
                string? screenshots = Environment.GetEnvironmentVariable("LIVE_LAYOUT_SCREENSHOTS");
                if (!string.IsNullOrEmpty(screenshots))
                {
                    Directory.CreateDirectory(screenshots);
                    string previous = UiTheme.Mode;
                    try
                    {
                        var header = Find(main, "HeadContent");
                        string? originalStatus = status.Text;
                        foreach (var (theme, state) in new[] { ("Dark", "位于大厅"), ("Light", "正在匹配中"), ("Dark", "游戏对局进行中") })
                        {
                            UiTheme.SetMode(theme);
                            main.ApplyTheme();
                            status.Text = state;
                            System.Windows.Forms.Application.DoEvents();
                            Assert.Equal(0, status.BackColor.A);
                            using var bar = new Bitmap(header.Width, header.Height);
                            header.DrawToBitmap(bar, header.ClientRectangle);
                            bar.Save(Path.Combine(screenshots, $"Header-{theme}-{state}.png"));
                            var pixels = Enumerable.Range(status.Left, status.Width)
                                .SelectMany(x => Enumerable.Range(status.Top, status.Height).Select(y => bar.GetPixel(x, y))).ToArray();
                            Assert.Contains(pixels, p => p.R > p.G + 45 && p.R > p.B + 45);
                            Assert.Contains(pixels, p => p.G > p.R + 45 && p.G > p.B + 45);
                            if (theme == "Dark")
                                Assert.True(bar.GetPixel(status.Left + 3, status.Top + status.Height / 2).GetBrightness() < .5f);
                        }
                        status.Text = originalStatus;
                        main.ClientSize = new Size(1516, 860);
                        var players = Enumerable.Range(0, 10).Select(index => CreatePlayer(index, () => { })).ToArray();
                        var blue = Find(main.liveGameForm, "panelTeam1"); var red = Find(main.liveGameForm, "panelTeam2");
                        for (int i = 0; i < players.Length; i++) (i < 5 ? blue : red).Controls.Add(players[i]);
                        foreach (var player in players) player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
                        int[] heroes = [22, 64, 103, 51, 117, 122, 20, 157, 81, 89];
                        for (int i = 0; i < players.Length; i++)
                            players[i].UpdateCurrentChampionAsync(heroes[i]).GetAwaiter().GetResult();
                        typeof(LiveGameForm).GetField("_encounterSelfPuuid", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main.liveGameForm, players[7].Puuid);
                        Find(main.liveGameForm, "lblGameInfo").Text = "布局预览 · 测试阵容 · 每名玩家最近十场";
                        Find(main.liveGameForm, "lblTeamTitle1").Text = "蓝方 (5)";
                        Find(main.liveGameForm, "lblTeamTitle2").Text = "红方 (5)";
                        typeof(LiveGameForm).GetMethod("UpdateTeamOverview", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main.liveGameForm, null);
                        typeof(LiveGameForm).GetMethod("UpdateRecentEncounters", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main.liveGameForm, null);
                        foreach (var layout in Enum.GetValues<LiveGameLayout>())
                        {
                            selector.SelectedIndex = layout == LiveGameLayout.Classic ? 0 : 1;
                            System.Windows.Forms.Application.DoEvents();
                            if (layout == LiveGameLayout.Classic)
                            {
                                Assert.All(players, player => Assert.False(((Panel)Find(player, "panelMatches")).HorizontalScroll.Visible));
                                Assert.Same(players[7], Assert.Single(players, player => Find(player, "liveSelf").Visible));
                            }
                            using var capture = new Bitmap(main.Width, main.Height);
                            main.DrawToBitmap(capture, new Rectangle(Point.Empty, main.Size));
                            capture.Save(Path.Combine(screenshots, "Full-" + layout + ".png"));
                        }
                        System.Windows.Forms.Application.DoEvents();
                        using var bitmap = new Bitmap(main.Width, main.Height);
                        main.DrawToBitmap(bitmap, new Rectangle(Point.Empty, main.Size));
                        bitmap.Save(Path.Combine(screenshots, "Navigation-Dark.png"));
                        main.ClientSize = new Size(1280, 720);
                        System.Windows.Forms.Application.DoEvents();
                        using var compact = new Bitmap(main.Width, main.Height);
                        main.DrawToBitmap(compact, new Rectangle(Point.Empty, main.Size));
                        compact.Save(Path.Combine(screenshots, "Compact-720.png"));
                    }
                    finally { UiTheme.SetMode(previous); }
                }
                tabs.SelectedIndex = 0;
                Assert.False(selector.Visible);
            });

    [Theory]
    [InlineData(420, "峡谷单双排", "单双排")]
    [InlineData(440, "峡谷灵活组排", "灵活组排")]
    [InlineData(450, "深渊大乱斗", "大乱斗")]
    [InlineData(2400, "海克斯大乱斗", "海克斯乱斗")]
    [InlineData(430, "峡谷匹配（盲选）", "盲选匹配")]
    [InlineData(490, "峡谷快速游戏", "快速匹配")]
    [InlineData(900, "无限火力", "无限火力")]
    [InlineData(1700, "斗魂竞技场", "竞技场")]
    public void CompactNamesPreserveTheOriginalMode(int queue, string original, string compact)
    {
        var match = new MatchHistoryGame { QueueId = queue };
        Assert.Equal(compact, LiveGameWorkspace.CompactMode(match.GetModeText()));
        Assert.Equal(original, match.GetModeText());
    }

    [Fact]
    public void PanoramaMetricsUseOneSampleAndHonorModeFilter() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var player = CreatePlayer(1, () => { });
        var games = Enumerable.Range(1, 55).Select(i => new MatchHistoryGame
        {
            GameId = i, GameCreation = 100 - i, GameDuration = 1200, QueueId = i <= 3 ? 420 : 440,
            Participants = [new() { stats = new() { kills = 4, deaths = 2, assists = 6, Win = i <= 3 } }]
        }).ToList();
        player.SetRecentEncounterHistory(new() { Games = new() { Games = games } });
        Assert.Equal(50, player.LayoutSamples);
        Assert.Equal(6d, player.LayoutRate);
        Assert.Equal(5d, player.LayoutKdaValue);
        Assert.Equal(3, player.LayoutStreak);
        player.SetHistoryFilter(LiveHistoryFilter.CurrentMode);
        Assert.Equal(3, player.LayoutSamples);
        Assert.Equal(100d, player.LayoutRate);
        games[0].Participants[0].stats!.HasKdaResult = false;
        player.SetRecentEncounterHistory(new() { Games = new() { Games = games } });
        Assert.Equal(2, player.LayoutSamples);
        Assert.Equal(0, player.LayoutStreak);
    });

    [Fact]
    public void PanoramaLayersProfileOnlyAfterChampionLoadsAndClearsStaleIcon() => MatchListScrollingTests.OnUiThread(() =>
    {
        int requests = 0;
        var player = CreatePlayer(1, () => requests++);
        using var host = new Form { Opacity = 0, ShowInTaskbar = false };
        host.Controls.Add(player);
        host.Show();
        player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
        var profile = player.LayoutPortrait;
        Assert.NotNull(profile);
        Assert.NotEqual(LOL_GameAssistant.Domain.MatchAnalysis.RecentPerformanceLabel.InsufficientData, player.LayoutGrade);
        Assert.Equal(player.LayoutAssessment, LOL_GameAssistant.Domain.MatchAnalysis.RecentPerformanceLabelFormatter.GetText(player.LayoutGrade));
        Assert.Null(player.LayoutPortraitInset);
        player.UpdateCurrentChampionAsync(22).GetAwaiter().GetResult();
        Assert.Contains("艾希", player.LayoutChampionName);
        Assert.Same(profile, player.LayoutPortraitInset);
        Assert.NotSame(profile, player.LayoutPortrait);
        player.UpdateCurrentChampionAsync(99999).GetAwaiter().GetResult();
        Assert.Same(profile, player.LayoutPortrait);
        Assert.Null(player.LayoutPortraitInset);
        player.UpdateCurrentChampionAsync(122).GetAwaiter().GetResult();
        Assert.Contains("德莱厄斯", player.LayoutChampionName);
        Assert.Same(profile, player.LayoutPortraitInset);
        Assert.Equal(1, requests);
    });

    [Fact]
    public void MissingLayoutDefaultsToPanorama()
    {
        Assert.Equal(LiveGameLayout.PanoramicCards, new AssistantSettings().LiveGameLayout);
        var legacy = Newtonsoft.Json.JsonConvert.DeserializeObject<LOL_GameAssistant.Entity.SettingConfig>("{}")!;
        Assert.Equal(LiveGameLayout.PanoramicCards, LegacySettingsMapper.ToDomain(legacy).LiveGameLayout);
    }

    [Fact]
    public void LayoutPreferenceRoundTripsAndUnknownValuesFallBackToPanorama()
    {
        foreach (var layout in Enum.GetValues<LiveGameLayout>())
        {
            var saved = LegacySettingsMapper.ToLegacy(new AssistantSettings { LiveGameLayout = layout });
            Assert.Equal(layout, LegacySettingsMapper.ToDomain(saved).LiveGameLayout);
        }
        foreach (int retired in new[] { 1, 2, 3, 4, 999 })
            Assert.Equal(LiveGameLayout.PanoramicCards, LegacySettingsMapper.ToDomain(new() { LiveGameLayout = (LiveGameLayout)retired }).LiveGameLayout);
    }

    [Fact]
    public void ClassicKeepsAllTenMatchesReachableAfterSwitching() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var view = new LiveGameForm(Service<ILobbyService>((_, _) => null),
                    Service<IPlayerProfileService>((_, _) => null), Service<IChampionSelectService>((_, _) => null))
                { Dock = DockStyle.Fill };
                using var window = new Form { ClientSize = new Size(1516, 760), Opacity = 0, ShowInTaskbar = false };
                window.Controls.Add(view);
                var player = CreatePlayer(0, () => { });
                Find(view, "panelTeam1").Controls.Add(player);
                window.Show();
                player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
                System.Windows.Forms.Application.DoEvents();
                Assert.Equal(10, player.LayoutHistory.Count);
                Assert.Empty(player.Controls.Find("recentHistoryHeading", true));
                Assert.Empty(player.Controls.Find("lblTeamTag", true));
                Assert.Empty(player.Controls.Find("historyToggle", true));
                CheckScroll((Panel)Find(player, "panelMatches"));
                foreach (var layout in Enum.GetValues<LiveGameLayout>().Where(mode => mode != LiveGameLayout.Classic))
                {
                    view.SetDisplayLayout(layout);
                    var workspace = (LiveGameWorkspace)Find(view, "liveGameWorkspace");
                    Assert.Empty(workspace.Controls.Find("playerDetailDrawer", true));
                    view.SetDisplayLayout(LiveGameLayout.Classic);
                    System.Windows.Forms.Application.DoEvents();
                    CheckScroll((Panel)Find(player, "panelMatches"));
                }
                Assert.Equal(10, Find(player, "panelMatches").Controls.OfType<RecentMatchRow>().Count(row => row.Visible));
                static void CheckScroll(Panel panel)
                {
                    var rows = panel.Controls.OfType<RecentMatchRow>().ToArray();
                    Assert.Equal(10, rows.Length);
                    Assert.All(rows, row => Assert.True(row.Visible));
                    Assert.True(panel.VerticalScroll.Visible);
                    Assert.True(!panel.HorizontalScroll.Visible, $"Panel {panel.Name}: client={panel.ClientSize}, display={panel.DisplayRectangle}, padding={panel.Padding}, first={rows[0].Bounds}, last={rows[^1].Bounds}");
                    panel.AutoScrollPosition = new Point(0, 100000);
                    System.Windows.Forms.Application.DoEvents();
                    Assert.True(rows[^1].Top >= 0 && rows[^1].Bottom <= panel.ClientSize.Height,
                        $"Tenth match must be reachable: {rows[^1].Bounds}, viewport={panel.ClientSize}");
                    string? screenshots = Environment.GetEnvironmentVariable("LIVE_LAYOUT_SCREENSHOTS");
                    if (panel.Name == "panelMatches" && screenshots != null && panel.Parent is { } card)
                    {
                        using var bitmap = new Bitmap(card.Width, card.Height);
                        card.DrawToBitmap(bitmap, card.ClientRectangle);
                        bitmap.Save(Path.Combine(screenshots, "Classic-TenthMatch.png"));
                    }
                    panel.AutoScrollPosition = Point.Empty;
                }
            });

    [Fact]
    public void SwitchingEveryLayoutKeepsOriginalCardsAndDoesNotRequestHistory() => MatchListScrollingTests.OnUiThread(() =>
            {
                int requests = 0;
                using var view = new LiveGameForm(Service<ILobbyService>((_, _) => null),
                    Service<IPlayerProfileService>((_, _) => null), Service<IChampionSelectService>((_, _) => null));
                using var window = new Form { ClientSize = new Size(1440, 820), Opacity = 0, ShowInTaskbar = false };
                view.Dock = DockStyle.Fill;
                window.Controls.Add(view);
                view.AttachLayoutSelector(new AntdUI.Select(), new AntdUI.Button { Dock = DockStyle.Right, Width = 76 });
                var blue = Find(view, "panelTeam1"); var red = Find(view, "panelTeam2");
                var players = Enumerable.Range(0, 10).Select(index => CreatePlayer(index, () => requests++)).ToArray();
                for (int i = 0; i < 10; i++) (i < 5 ? blue : red).Controls.Add(players[i]);
                window.Show();
                foreach (var player in players) player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
                System.Windows.Forms.Application.DoEvents();
                int loadedRequests = requests;
                Assert.Equal(10, requests);
                Assert.Equal("钻石一 42", players[0].RankText(players[0].SoloRank));
                Assert.Equal("黄金二 79", players[0].RankText(players[0].FlexRank));
                Assert.Equal("#12345", players[0].LayoutTag);
                Assert.All(players, player => Assert.NotNull(player.LayoutRankEmblem));
                foreach (var layout in Enum.GetValues<LiveGameLayout>().Concat(Enum.GetValues<LiveGameLayout>().Reverse()))
                {
                    view.SetDisplayLayout(layout);
                    System.Windows.Forms.Application.DoEvents();
                    Assert.Equal(layout, view.DisplayLayout);
                    var rates = Find(view, "panoramaTeamRates");
                    Assert.Equal(layout == LiveGameLayout.PanoramicCards, rates.Visible);
                    if (rates.Visible)
                    {
                        var queue = Find(view, "lblGameInfo");
                        var notice = Find(view, "dataFetchNotice");
                        var toolbar = Find(view, "liveLayoutToolbar");
                        Assert.True(TextRenderer.MeasureText(rates.Text, rates.Font).Width <= rates.ClientSize.Width,
                            $"Both teams' averages must fit the header: {rates.Text}, {rates.ClientSize.Width}px");
                        Assert.True(queue.Right <= rates.Left && rates.Right <= notice.Left && notice.Right <= toolbar.Left,
                            $"Queue {queue.Bounds}, rates {rates.Bounds}, notice {notice.Bounds}, toolbar {toolbar.Bounds}");
                    }
                    Assert.Equal(5, blue.Controls.OfType<LivePlayerForm>().Count());
                    Assert.Equal(5, red.Controls.OfType<LivePlayerForm>().Count());
                    Assert.All(players, player => Assert.False(player.IsDisposed));
                    Assert.Equal(loadedRequests, requests);
                }
                Assert.True(blue.Visible);
                Assert.True(red.Visible);
                Assert.False(Find(view, "liveGameWorkspace").Visible);
                Assert.All(players, player =>
                {
                    var matches = (Panel)Find(player, "panelMatches");
                    Assert.Equal(10, matches.Controls.OfType<RecentMatchRow>().Count());
                    Assert.False(matches.HorizontalScroll.Visible);
                });
            });

    [Fact]
    public void PanoramaFitsWithoutScrollingAfterResize() => MatchListScrollingTests.OnUiThread(() =>
            {
                var players = Enumerable.Range(0, 10).Select(index => CreatePlayer(index, () => { })).ToArray();
                using var originals = new Panel();
                originals.Controls.AddRange(players);
                using var workspace = new LiveGameWorkspace { Dock = DockStyle.Fill };
                using var window = new Form { ClientSize = new Size(1440, 740), Opacity = 0, ShowInTaskbar = false };
                window.Controls.Add(workspace);
                window.Show();
                workspace.SetPlayers(players[..5].Reverse().ToArray(), players[5..], players[7].Puuid);
                foreach (var player in players) player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
                foreach (var layout in Enum.GetValues<LiveGameLayout>().Where(layout => layout != LiveGameLayout.Classic))
                {
                    workspace.SetLayout(layout);
                    foreach (var size in new[] { new Size(1440, 740), new Size(1080, 540), new Size(1280, 590), new Size(1080, 640), new Size(1600, 900) })
                    {
                        window.ClientSize = size;
                        System.Windows.Forms.Application.DoEvents();
                        Assert.Equal(10, All(workspace).Count(control => control.GetType().Name == "PlayerTile"));
                        var canvas = (Panel)Find(workspace, "layoutCanvas");
                        Assert.False(canvas.VerticalScroll.Visible);
                        var grid = (TableLayoutPanel)Find(canvas, "layoutGrid");
                        Assert.Equal(10, grid.Controls.Count);
                        Assert.Contains("蓝方，男明星", grid.GetControlFromPosition(2, 0)!.AccessibleName!);
                        Assert.Contains("红方，777", grid.GetControlFromPosition(2, 1)!.AccessibleName!);
                        Assert.Contains("自己", grid.GetControlFromPosition(2, 1)!.AccessibleName!);
                        Assert.All(grid.Controls.Cast<Control>(), tile => Assert.True(grid.ClientRectangle.Contains(tile.Bounds)));
                        Assert.True(!canvas.HorizontalScroll.Visible, $"{layout} {size}: canvas={canvas.ClientSize}, grid={canvas.Controls[0].Bounds}, scroll={canvas.AutoScrollPosition}");
                        Assert.All(All(workspace).Where(control => control.GetType().Name == "PlayerTile"), tile => Assert.True(tile.Width >= 130));
                    }
                    string? screenshots = Environment.GetEnvironmentVariable("LIVE_LAYOUT_SCREENSHOTS");
                    if (!string.IsNullOrEmpty(screenshots))
                    {
                        Directory.CreateDirectory(screenshots);
                        window.ClientSize = new Size(1516, 700);
                        System.Windows.Forms.Application.DoEvents();
                        string previousMode = UiTheme.Mode;
                        try
                        {
                            foreach (string mode in new[] { "Light", "Dark" })
                            {
                                UiTheme.SetMode(mode); UiTheme.Apply(workspace);
                                System.Windows.Forms.Application.DoEvents();
                                using var bitmap = new Bitmap(workspace.Width, workspace.Height);
                                workspace.DrawToBitmap(bitmap, workspace.ClientRectangle);
                                bitmap.Save(Path.Combine(screenshots, layout + "-" + mode + ".png"));
                            }
                        }
                        finally { UiTheme.SetMode(previousMode); }
                    }
                }
            });

    [Fact]
    public void DraftColorsRequireAConfirmedSideAndCanUseIdentifiedTeammates()
    {
        var self = new GameTeamMember { Puuid = "me" };
        var ally = new GameTeamMember { Puuid = "ally" };
        var enemy = new GameTeamMember { Puuid = "enemy" };
        var lobby = new LobbySnapshot { Team100 = [self, ally] };
        Assert.Null(LiveGameForm.SelectionOnRedSide([self, ally], [enemy], "me", null, lobby));
        Assert.True(LiveGameForm.SelectionOnRedSide([ally], [enemy], null, new() { TeamTwo = [ally] }, lobby));
        Assert.False(LiveGameForm.SelectionOnRedSide([ally], [enemy], null, new() { TeamTwo = [enemy] }, lobby));
        Assert.Null(LiveGameForm.SelectionOnRedSide([ally], [enemy], null, new() { TeamTwo = [enemy, ally] }, lobby));
        Assert.True(LiveGameForm.SelectionOnRedSide([self], [], "me", null, new() { IsCustom = true, Team200 = [self] }));
    }

    [Fact]
    public void PanoramaKeepsTeamRowsWhenIdentityAndLanesArriveLate() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var blue = CreatePlayer(0, () => { }, "");
        using var red = CreatePlayer(5, () => { }, "");
        using var workspace = new LiveGameWorkspace { Size = new Size(1280, 720) };
        workspace.SetLayout(LiveGameLayout.PanoramicCards);
        Control At(int column, int row) => ((TableLayoutPanel)Find(workspace, "layoutGrid")).GetControlFromPosition(column, row)!;
        workspace.SetPlayers([blue], [red], sidesKnown: false);
        Assert.Contains("阵营待确认", At(0, 0).AccessibleName!);
        Assert.DoesNotContain("蓝方", At(0, 0).AccessibleName!);
        workspace.SetPlayers([blue], [red]);
        Assert.Contains("蓝方", At(0, 0).AccessibleName!);
        Assert.Contains("红方", At(0, 1).AccessibleName!);
        workspace.SetPlayers([blue], [red], red.Puuid);
        Assert.Contains("自己", At(0, 1).AccessibleName!);
        blue.UpdatePosition("middle");
        red.UpdatePosition("middle");
        workspace.SetPlayers([blue], [red], red.Puuid);
        Assert.Contains("蓝方", At(2, 0).AccessibleName!);
        Assert.Contains("红方", At(2, 1).AccessibleName!);
        Assert.Contains("自己", At(2, 1).AccessibleName!);
    });

    [Fact]
    public void PanoramaTagTargetsAreIndependentAndDoNotQueryPlayerOnDoubleClick() => MatchListScrollingTests.OnUiThread(() =>
    {
        var queries = new List<string>();
        using var ally = CreatePlayer(0, () => { });
        using var partner = CreatePlayer(1, () => { });
        using var enemy = CreatePlayer(5, () => { });
        foreach (var player in new[] { ally, partner }) player.SetPremadeGroup(1, ["666", "小熊软糖"]);
        using var workspace = new LiveGameWorkspace(queries.Add) { Dock = DockStyle.Fill };
        using var host = new Form { Opacity = 0, ShowInTaskbar = false };
        host.Controls.Add(workspace);
        host.Show();
        host.ClientSize = new Size(1240 * host.DeviceDpi / 96, 620 * host.DeviceDpi / 96);
        workspace.SetLayout(LiveGameLayout.PanoramicCards);
        workspace.SetPlayers([ally, partner], [enemy], ally.Puuid);
        System.Windows.Forms.Application.DoEvents();
        var grid = (TableLayoutPanel)Find(workspace, "layoutGrid");
        var tile = grid.GetControlFromPosition(0, 0)!;
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        tile.DrawToBitmap(bitmap, tile.ClientRectangle);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var tip = SecondPhaseRegressionTests.Field<UiToolTip>(tile, "_tip");
        var hits = SecondPhaseRegressionTests.Field<List<(RectangleF Bounds, string Key)>>(tile, "_tagHits");
        void Move(string key)
        {
            var rect = hits.Single(hit => hit.Key == key).Bounds;
            var mouse = new MouseEventArgs(MouseButtons.Left, 2,
                (int)((rect.X + rect.Width / 2) * tile.DeviceDpi / 96f),
                (int)((rect.Y + rect.Height / 2) * tile.DeviceDpi / 96f), 0);
            tile.GetType().GetMethod("OnMouseMove", flags)!.Invoke(tile, [mouse]);
            tile.GetType().GetMethod("OnMouseDoubleClick", flags)!.Invoke(tile, [mouse]);
        }
        typeof(Control).GetMethod("OnMouseEnter", flags)!.Invoke(tile, [EventArgs.Empty]);
        Move("上路");
        string positionTip = tip.GetToolTip(tile);
        Assert.NotEmpty(positionTip);
        Assert.True(SecondPhaseRegressionTests.Field<bool>(grid.GetControlFromPosition(0, 1)!, "_related"));
        Move(ally.LayoutGroup);
        Assert.Equal(ally.TagExplanation(ally.LayoutGroup), tip.GetToolTip(tile));
        Assert.NotEqual(positionTip, tip.GetToolTip(tile));
        Assert.True(SecondPhaseRegressionTests.Field<bool>(grid.GetControlFromPosition(1, 0)!, "_related"));
        Assert.False(SecondPhaseRegressionTests.Field<bool>(grid.GetControlFromPosition(0, 1)!, "_related"));
        Assert.Empty(queries);
    });

    [Fact]
    public void OnlyLeftDoubleClickQueriesTheClickedPlayer() => MatchListScrollingTests.OnUiThread(() =>
    {
        var queries = new List<string>();
        using var ally = CreatePlayer(0, () => { });
        using var enemy = CreatePlayer(5, () => { });
        using var workspace = new LiveGameWorkspace(queries.Add) { Size = new Size(1200, 740) };
        workspace.SetLayout(LiveGameLayout.PanoramicCards);
        workspace.SetPlayers([ally], [enemy]);
        var tile = ((TableLayoutPanel)Find(workspace, "layoutGrid")).GetControlFromPosition(0, 1)!;
        void Mouse(string method, MouseButtons button, int clicks, int x) =>
            tile.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(tile, [new MouseEventArgs(button, clicks, x, 35, 0)]);
        Mouse("OnMouseClick", MouseButtons.Left, 1, 10);
        Mouse("OnMouseDoubleClick", MouseButtons.Right, 2, 10);
        Assert.Empty(queries);
        Assert.Empty(workspace.Controls.Find("playerDetailDrawer", true));
        Mouse("OnMouseDoubleClick", MouseButtons.Left, 2, 10);
        Assert.Equal(enemy.Puuid, Assert.Single(queries));
    });

    [Theory]
    [InlineData("")]
    [InlineData("NONE")]
    [InlineData(" none ")]
    [InlineData("UNKNOWN")]
    public void PanoramaRetainsUnassignedPlayersAndAllowsManualAssignment(string position) => MatchListScrollingTests.OnUiThread(() =>
            {
                using var player = CreatePlayer(1, () => { }, position: position);
                using var workspace = new LiveGameWorkspace { Size = new Size(1200, 740) };
                using var host = new Form { ClientSize = workspace.Size, ShowInTaskbar = false, Opacity = 0 };
                host.Controls.Add(workspace);
                host.Show();
                workspace.SetLayout(LiveGameLayout.PanoramicCards);
                workspace.SetPlayers([player], []);
                Assert.Empty(workspace.PositionFor(player));
                var tile = All(workspace).Single(control => control.GetType().Name == "PlayerTile");
                Assert.DoesNotContain("NONE", tile.AccessibleName!, StringComparison.OrdinalIgnoreCase);
                ContextMenuTestDriver.Click(tile, "打野");
                Assert.Equal("打野", workspace.PositionFor(player));
                Assert.Single(All(workspace), control => control.GetType().Name == "PlayerTile");
            });

    [Fact]
    public void ReplacingRosterDisposesOldTilesAndDropsSubscriptions() => MatchListScrollingTests.OnUiThread(() =>
            {
                var first = CreatePlayer(1, () => { });
                using var next = CreatePlayer(2, () => { });
                using var workspace = new LiveGameWorkspace { Size = new Size(1200, 740) };
                workspace.SetLayout(LiveGameLayout.PanoramicCards);
                workspace.SetPlayers([first], []);
                var oldTile = All(workspace).Single(c => c.GetType().Name == "PlayerTile");
                workspace.SetPlayers([], [next]);
                Assert.True(oldTile.IsDisposed);
                first.Dispose();
                Assert.Single(All(workspace), control => control.GetType().Name == "PlayerTile");
                workspace.SetPlayers([], []);
                Assert.DoesNotContain(All(workspace), c => c.GetType().Name == "PlayerTile");
            });

    [Theory]
    [InlineData(1280)]
    [InlineData(1600)]
    public void ClassicShowsFiveCompleteRowsAndCanResizeWithoutLosingAnyOfTheTen(int width) => MatchListScrollingTests.OnUiThread(() =>
            {
                using var view = new LiveGameForm(Service<ILobbyService>((_, _) => null),
                    Service<IPlayerProfileService>((_, _) => null), Service<IChampionSelectService>((_, _) => null))
                { Dock = DockStyle.Fill };
                using var window = new Form { ClientSize = new Size(width, 800), Opacity = 0, ShowInTaskbar = false };
                window.Controls.Add(view);
                var players = Enumerable.Range(0, 10).Select(index => CreatePlayer(index, () => { })).ToArray();
                for (int i = 0; i < players.Length; i++)
                    Find(view, i < 5 ? "panelTeam1" : "panelTeam2").Controls.Add(players[i]);
                window.Show();
                foreach (var player in players) player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
                System.Windows.Forms.Application.DoEvents();
                Assert.True(Find(view, "infoBar").Height <= 48);
                Assert.True(Find(view, "headerTeam1").Height <= 40);
                foreach (var player in players)
                {
                    var history = Find(player, "panelMatches");
                    var rows = history.Controls.OfType<RecentMatchRow>().ToArray();
                    Assert.Equal(10, rows.Length);
                    Assert.Equal(LivePlayerForm.ClassicHeightFor(player), player.Height);
                    Assert.True(((Panel)history).VerticalScroll.Visible);
                    Assert.Equal(5, rows.Count(row => row.Visible && row.Top >= 0 && row.Bottom <= history.ClientSize.Height));
                    Assert.Equal(history.ClientSize.Height, rows[4].Bottom);
                    Assert.All(rows, row =>
                    {
                        Assert.False(Find(row, "lblChampion").Bounds.IntersectsWith(Find(row, "lblKda").Bounds));
                        Assert.False(Find(row, "matchHonors").Visible);
                    });
                }
                var list = (Panel)Find(players[0], "panelMatches");
                var originals = list.Controls.OfType<RecentMatchRow>().ToArray();
                foreach (int count in new[] { 3, 7, 10, 5 })
                {
                    view.SetClassicHistoryRows(count);
                    System.Windows.Forms.Application.DoEvents();
                    Assert.Equal(originals, list.Controls.OfType<RecentMatchRow>().ToArray());
                    Assert.Equal(count < 10, list.VerticalScroll.Visible);
                    Assert.Equal(count, originals.Count(row => row.Top >= 0 && row.Bottom <= list.ClientSize.Height));
                    Assert.Equal(list.ClientSize.Height, originals[count - 1].Bottom);
                    Assert.All(players, card => Assert.Equal(LivePlayerForm.ClassicHeightFor(card, count), card.Height));
                }
            });

    [Fact]
    public void BothLayoutsReachTheTenthGameAndHideScrollbarsAtRest() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var host = new Form { ClientSize = new Size(1280, 720), Opacity = 0, ShowInTaskbar = false };
        var view = new LiveGameForm(Service<ILobbyService>((_, _) => null),
            Service<IPlayerProfileService>((_, _) => null), Service<IChampionSelectService>((_, _) => null))
            { Dock = DockStyle.Fill };
        host.Controls.Add(view);
        var team = (MatchFlowPanel)Find(view, "panelTeam1");
        var players = Enumerable.Range(0, 5).Select(i => CreatePlayer(i, () => { })).ToArray();
        team.Controls.AddRange(players);
        host.Show();
        foreach (var player in players) player.EnsureDataLoadedAsync().GetAwaiter().GetResult();
        System.Windows.Forms.Application.DoEvents();
        Assert.True(team.VerticalScroll.Visible);
        Assert.False(team.ScrollIndicatorVisible);
        int remainder = 0;
        var inner = (MatchScrollPanel)Find(players[0], "panelMatches");
        var other = (MatchScrollPanel)Find(players[1], "panelMatches");
        MatchListScrolling.ScrollWheel(inner,
            new HandledMouseEventArgs(MouseButtons.None, 0, 0, 0, -120), ref remainder);
        Assert.True(inner.AutoScrollPosition.Y < 0);
        Assert.Equal(0, other.AutoScrollPosition.Y);
        Assert.Equal(0, team.AutoScrollPosition.Y);
        MatchListScrolling.ScrollWheel(team,
            new HandledMouseEventArgs(MouseButtons.None, 0, 0, 0, -120), ref remainder);
        Assert.True(team.AutoScrollPosition.Y < 0);
        Assert.True(team.ScrollIndicatorVisible);
        Assert.True(team.Parent!.Width <= team.ClientSize.Width);
        Capture("Classic-Scrolling");
        using (var frame = new Bitmap(team.Width, team.Height))
        {
            team.DrawToBitmap(frame, new Rectangle(Point.Empty, team.Size));
            Assert.Contains(Enumerable.Range(0, frame.Height), y =>
                frame.GetPixel(team.ClientSize.Width - 3, y).ToArgb() == UiTheme.Palette.TextSecondary.ToArgb());
        }
        SecondPhaseRegressionTests.Field<AntdUI.Button>(view, "_backToTop").PerformClick();
        Assert.Equal(0, inner.AutoScrollPosition.Y);
        Assert.Equal(0, team.AutoScrollPosition.Y);
        void Capture(string name)
        {
            if (Environment.GetEnvironmentVariable("LIVE_LAYOUT_SCREENSHOTS") is not { } path) return;
            Directory.CreateDirectory(path);
            using var capture = new Bitmap(view.Width, view.Height);
            view.DrawToBitmap(capture, view.ClientRectangle);
            capture.Save(Path.Combine(path, name + ".png"));
        }
        view.SetDisplayLayout(LiveGameLayout.PanoramicCards);
        System.Windows.Forms.Application.DoEvents();
        var tile = ((TableLayoutPanel)Find(view, "layoutGrid")).GetControlFromPosition(0, 0)!;
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        tile.DrawToBitmap(bitmap, tile.ClientRectangle);
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        int Read(string name) => (int)tile.GetType().GetField(name, flags)!.GetValue(tile)!;
        var timer = (System.Windows.Forms.Timer)tile.GetType().GetField("_scrollIdle", flags)!.GetValue(tile)!;
        Assert.False(timer.Enabled);
        var wheel = tile.GetType().GetMethod("OnMouseWheel", flags)!;
        void Roll(int delta) => wheel.Invoke(tile, [new HandledMouseEventArgs(MouseButtons.None, 0, 30, 200, delta)]);
        Roll(-1200);
        tile.DrawToBitmap(bitmap, tile.ClientRectangle);
        Assert.True(timer.Enabled);
        Capture("Panorama-Scrolling");
        Assert.True(Read("_firstMatch") > 0);
        Assert.Equal(10, Read("_firstMatch") + Read("_visibleMatches"));
        var deadline = Environment.TickCount64 + 2000;
        while (timer.Enabled && Environment.TickCount64 < deadline)
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(10);
        }
        Assert.False(timer.Enabled);
        Roll(1200);
        Assert.Equal(0, Read("_firstMatch"));
        view.SetDisplayLayout(LiveGameLayout.Classic);
        System.Windows.Forms.Application.DoEvents();
        Assert.False(team.ScrollIndicatorVisible);
    });

    private static LivePlayerForm CreatePlayer(int index, Action onHistory, string? position = null)
    {
        string puuid = "layout-test-" + index + "-" + Guid.NewGuid();
        string[] names = ["666", "小熊软糖", "男明星", "壹刀九九", "林间风", "呆萌是天生", "冰淇淋", "777", "Story男段", "星河"];
        byte[] portrait = FixturePortrait(index);
        byte[] profile = FixturePortrait((index + 5) % 10);
        var rank = new RankedOverview();
        rank.Queues[RankedQueues.Solo5x5] = new RankedQueue
        {
            QueueType = RankedQueues.Solo5x5,
            Tier = new[] { "DIAMOND", "DIAMOND", "EMERALD", "DIAMOND", "GOLD" }[index % 5],
            Division = new[] { "I", "II", "IV", "III", "I" }[index % 5],
            LeaguePoints = 42
        };
        rank.Queues[RankedQueues.Flex5x5] = new RankedQueue
        {
            QueueType = RankedQueues.Flex5x5, Tier = "GOLD", Division = "II", LeaguePoints = 79
        };
        return new(puuid, names[index % 10], 0, position ?? new[] { "top", "jungle", "middle", "bottom", "utility" }[index % 5],
            false, index < 5, true, 420, "CLASSIC",
            Service<IPlayerProfileService>((_, _) => Task.FromResult<PlayerProfile?>(new(puuid, names[index % 10], "12345", 1, 200 + index, 0, 0))),
            Service<IProfileIconService>((_, _) => Task.FromResult<byte[]?>(profile)),
            Service<IMatchHistoryService>((method, _) =>
            {
                Assert.Equal("GetPageAsync", method.Name); onHistory();
                return Task.FromResult<MatchHistoryResponse?>(new()
                {
                    Games = new()
                    {
                        Games = Enumerable.Range(1, 20).Select(game => new MatchHistoryGame
                        {
                            GameId = 1000L * (index + 1) + game,
                            GameCreation = DateTimeOffset.UtcNow.AddHours(-game).ToUnixTimeMilliseconds(),
                            QueueId = game > 10 ? 420 : new[] { 420, 440, 450, 2400, 430, 490, 1700, 900, 420, 420 }[game - 1],
                            GameMode = "CLASSIC",
                            GameDuration = 1400 + game * 47,
                            Participants = [new() { championId = new[] { 17, 64, 117, 157, 103, 20, 34, 154, 238, 89 }[index],
                        stats = new() { kills = 5 + index, deaths = 3 + game % 4, assists = 8 + game % 5, Win = (game + index) % 10 < 4 + index % 4 } }]
                        }).ToList()
                    }
                });
            }),
            Service<IGameAssetService>((_, args) => Task.FromResult<GameAsset?>(args[0] is 99999 ? null : new(portrait))),
            Service<IRankedStatsService>((_, _) => Task.FromResult<RankedOverview?>(rank)));
    }

    private static byte[] FixturePortrait(int index)
    {
        // Optional real static game artwork for visual review. Tests remain offline and self-contained.
        string? screenshotPath = Environment.GetEnvironmentVariable("LIVE_LAYOUT_SCREENSHOTS");
        string file = Path.Combine(screenshotPath ?? "", "fixtures", index + ".png");
        if (screenshotPath != null && File.Exists(file)) return File.ReadAllBytes(file);
        using var bitmap = new Bitmap(64, 64);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(35 + index * 12, 75, 120 + index * 8));
        using var font = new Font(UiMetrics.FontFamily, 22, FontStyle.Bold);
        g.DrawString((index + 1).ToString(), font, Brushes.White, 12, 12);
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    private static T Service<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        T proxy = DispatchProxy.Create<T, ChampSelectCompanionTests.ServiceProxy>();
        ((ChampSelectCompanionTests.ServiceProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private static Control Find(Control parent, string name) => parent.Controls.Find(name, true).Single();

    private static IEnumerable<Control> All(Control parent)
    {
        foreach (Control child in parent.Controls) { yield return child; foreach (var nested in All(child)) yield return nested; }
    }
}
