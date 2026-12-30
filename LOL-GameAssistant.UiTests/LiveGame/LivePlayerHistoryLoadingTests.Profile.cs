using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Infrastructure.Sgp;
using Newtonsoft.Json.Linq;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed partial class LivePlayerHistoryLoadingTests
{
    private static void CaptureProfile(Form window, string name)
    {
        if (Environment.GetEnvironmentVariable("LIVE_LAYOUT_SCREENSHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        System.Windows.Forms.Application.DoEvents();
        using var bitmap = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(bitmap, window.ClientRectangle);
        bitmap.Save(Path.Combine(folder, $"Profile-{name}.png"));
    }

    private static MatchHistoryResponse ProfilePage()
    {
        var page = Page(DateTime.UtcNow.Ticks, 20);
        var now = DateTimeOffset.UtcNow;
        int index = 0;
        foreach (var game in page.Games!.Games)
        {
            game.GameDuration = 1800;
            game.GameCreation = now.AddHours(-8 * ++index).ToUnixTimeMilliseconds();
            game.Participants = [new()
            {
                championId = index <= 5 ? 22 : 99, Position = index <= 12 ? "MIDDLE" : "TOP",
                stats = new() { kills = 4, deaths = 3, assists = 8, Win = index % 2 == 0 }
            }];
        }
        return page;
    }

    [Fact]
    public void ProfileFollowsChampionAndLaneWithoutExtraRequestsOrAnnouncements() => MatchListScrollingTests.OnUiThread(() =>
    {
        var page = ProfilePage();
        int pages = 0, published = 0;
        var details = new System.Collections.Concurrent.ConcurrentQueue<long>();
        var card = CreateCard((method, args) =>
        {
            if (method.Name == "GetPageAsync")
            {
                Interlocked.Increment(ref pages);
                return Task.FromResult<MatchHistoryResponse?>(page);
            }
            details.Enqueue((long)args[0]!);
            return Task.FromResult<MatchDetail?>(null);
        }, queueId: 420);
        card.Width = 550;
        using var form = Mount(card);
        card.EnsureDataLoadedAsync().GetAwaiter().GetResult();
        // 旧版单人摘要会在展示战绩行时自动补查荣誉。记录打开画像前的基线，之后不得再读详情。
        System.Windows.Forms.Application.DoEvents();
        var automatic = details.ToArray();
        Assert.All(automatic, id => Assert.Contains(id, page.Games!.Games.Take(10).Select(g => g.GameId)));
        Assert.Equal(automatic.Length, automatic.Distinct().Count());
        card.RecentPerformanceReady += (_, _) => published++;
        card.UpdatePosition("middle");
        card.UpdateCurrentChampionAsync(22).GetAwaiter().GetResult();
        string score = card.LayoutScore;
        void Click(Control control) => typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, [EventArgs.Empty]);
        var link = Child(card, "liveProfile");
        Assert.True(link.Visible);
        Assert.False(link.Bounds.IntersectsWith(Child(card, "lblRecentKda").Bounds));
        Click(link);
        var window = Assert.Single(form.OwnedForms.OfType<LivePlayerTagForm>());
        var caption = Child(window, "profileCaption");
        Assert.Contains("20/20", caption.Text);
        Assert.Contains("LCU", Child(window, "profileSource").Text);
        Assert.Contains("主打分路不一致", Child(window, "profileMetric3").AccessibleName);
        CaptureProfile(window, "Mode");
        Click(Child(window, "profileChampion"));
        Assert.Contains("5/5", caption.Text);
        Assert.Contains("样本不足", Child(window, "profileSummary").Text);
        CaptureProfile(window, "Insufficient");
        Click(Child(window, "profileMetric4"));
        Assert.Contains("无法计算", Child(window, "profileEvidence").Text);
        Assert.Equal(score, card.LayoutScore);
        card.UpdateCurrentChampionAsync(99).GetAwaiter().GetResult();
        Assert.Contains("15/15", caption.Text);
        Click(Child(window, "profileLane"));
        Assert.Contains("12/12", caption.Text);
        card.UpdatePosition("top");
        Assert.Contains("8/8", caption.Text);
        card.UpdatePosition("");
        Assert.False(Child(window, "profileLane").Enabled);
        Assert.Contains("20/20", caption.Text);
        window.ShowTag("综合评分");
        Assert.False(caption.Visible);
        Click(Child(window, "playerProfileTab"));
        Assert.True(caption.Visible);
        System.Windows.Forms.Application.DoEvents();
        Assert.Equal(1, pages);
        Assert.Equal(automatic, details.ToArray());
        Assert.Equal(0, published);
        card.RetireHistoryLoad();
        Assert.True(window.IsDisposed);
        Assert.Null(card.ProfileData);
    });

    [Fact]
    public void LegacyCachedPageDoesNotBecomeAFreshProfileAfterChangingPick() => MatchListScrollingTests.OnUiThread(() =>
    {
        var page = ProfilePage();
        page.IsCached = true;
        page.AcquiredAt = DateTimeOffset.Now.AddDays(-2);
        var card = CreateCard((method, _) => method.Name == "GetPageAsync"
            ? Task.FromResult<MatchHistoryResponse?>(page) : Task.FromResult<MatchDetail?>(null), queueId: 420);
        using var form = Mount(card);
        card.EnsureDataLoadedAsync().GetAwaiter().GetResult();
        card.OpenTagDetails(card, card.ClientRectangle, "玩家画像");
        var window = Assert.Single(form.OwnedForms.OfType<LivePlayerTagForm>());
        Assert.Equal(ProfileLimit.Cached, card.ProfileData!.Slice().Limit);
        Assert.Contains("缓存", Child(window, "profileSummary").Text);
        Assert.Contains(page.AcquiredAt.Value.ToString("MM-dd HH:mm"), Child(window, "profileSource").Text);
        Assert.Contains("20/20", Child(window, "profileCaption").Text);
        card.UpdateCurrentChampionAsync(99).GetAwaiter().GetResult();
        card.RefreshPerformanceRating();
        Assert.Contains("缓存", card.ProfilePreview);
        Assert.Equal(ProfileLimit.Cached, card.ProfileData!.Slice(99).Limit);
    });

    [Fact]
    public void ProfileSwitchToEmptyAndBackCannotShowThePreviousPickOrLane() => MatchListScrollingTests.OnUiThread(() =>
    {
        var pending = new TaskCompletionSource<MatchHistoryResponse?>();
        var card = CreateCard((method, _) => method.Name == "GetPageAsync" ? pending.Task :
            Task.FromResult<MatchDetail?>(null), queueId: 420);
        using var form = Mount(card);
        card.OpenTagDetails(card, card.ClientRectangle, "玩家画像");
        var window = Assert.Single(form.OwnedForms.OfType<LivePlayerTagForm>());
        var summary = Child(window, "profileSummary");
        var champion = Child(window, "profileChampion");
        var lane = Child(window, "profileLane");
        var first = Child(window, "profileMetric0");
        var evidence = Child(window, "profileEvidence");
        Assert.Contains("等待", summary.Text);
        Assert.False(champion.Enabled);
        Assert.False(lane.Enabled);
        pending.SetResult(ProfilePage());
        SecondPhaseRegressionTests.PumpUntil(() => first.Visible);
        card.UpdateCurrentChampionAsync(22).GetAwaiter().GetResult();
        void Click(Control control) => typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, [EventArgs.Empty]);
        Click(champion);
        Assert.Contains("4/3/8", evidence.Text);
        card.UpdateCurrentChampionAsync(122).GetAwaiter().GetResult();
        Assert.False(first.Visible);
        Assert.DoesNotContain("4/3/8", evidence.Text);
        Assert.Contains("没有可核实", summary.Text);
        CaptureProfile(window, "Empty");
        card.UpdatePosition("MID");
        Click(lane);
        Assert.True(first.Visible);
        Assert.Contains("12/12", Child(window, "profileCaption").Text);
        card.UpdatePosition("support");
        Assert.False(first.Visible);
        card.UpdatePosition("TOP");
        Assert.True(first.Visible);
        Assert.Contains("8/8", Child(window, "profileCaption").Text);
        window.Size = window.MinimumSize;
        System.Windows.Forms.Application.DoEvents();
        Assert.True(first.Width > 100 && first.Height > 40);
        Assert.True(evidence.Height > 40);
        CaptureProfile(window, "Narrow");
        // 证据超过最小窗口高度时，滚轮应能读到末尾，换指标后回到第一行。
        byte[] RenderEvidence()
        {
            using var bitmap = new Bitmap(evidence.Width, evidence.Height);
            evidence.DrawToBitmap(bitmap, evidence.ClientRectangle);
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);
            return buffer.ToArray();
        }
        var start = RenderEvidence();
        var wheel = typeof(Control).GetMethod("OnMouseWheel", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (int i = 0; i < 6; i++)
            wheel.Invoke(evidence, [new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120)]);
        System.Windows.Forms.Application.DoEvents();
        Assert.False(start.SequenceEqual(RenderEvidence()), "小窗口滚动后应显示剩余证据");
        CaptureProfile(window, "NarrowScrolled");
        Click(Child(window, "profileMetric1"));
        Click(first);
        System.Windows.Forms.Application.DoEvents();
        Assert.True(start.SequenceEqual(RenderEvidence()), "重新选择指标应从头展示证据");
    });

    [Theory]
    [InlineData(20, 12, true)]
    [InlineData(20, 11, false)]
    [InlineData(14, 9, true)]
    [InlineData(13, 13, false)]
    public void SgpSummaryThroughClassicCardReportsOnlyVerifiedTeamPatterns(int known, int hits, bool expected) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            // 目标玩家在第 4 个槽位。承伤和控制达标时均刚好占队伍的四分之一。
            var page = ProfilePage();
            page.Games!.Source = "SGP";
            page.Games.Games = page.Games.Games.Select((game, index) =>
            {
                var json = JObject.FromObject(new
                {
                    gameId = game.GameId, gameCreation = game.GameCreation, gameDuration = 1800,
                    gameMode = "CLASSIC", queueId = 420,
                    participants = Enumerable.Range(1, 10).Select(i => new
                    {
                        participantId = i, puuid = $"p{i}", teamId = i <= 5 ? 100 : 200,
                        championId = i == 4 ? 22 : i, teamPosition = i == 4 ? "BOTTOM" : "",
                        kills = 5, deaths = 2, assists = i == 4 ? 10 : 3, win = (i <= 5) == (index % 2 == 0),
                        totalDamageTaken = i == 4 ? 400 : 300,
                        totalTimeCCDealt = i == 2 && index >= known ? (int?)null : i == 4 && index < hits ? 20 : 15
                    })
                });
                return SgpMatchMapper.MapSummary(new JObject { ["json"] = json }, "HN1");
            }).ToList();
            int calls = 0;
            var card = CreateCard((method, _) =>
            {
                calls++;
                return method.Name == "GetPageAsync" ? Task.FromResult<MatchHistoryResponse?>(page) :
                    Task.FromResult<MatchDetail?>(null);
            }, puuid: "p4", queueId: 420);
            using var form = Mount(card);
            card.OpenTagDetails(card, card.ClientRectangle, "玩家画像");
            var window = Assert.Single(form.OwnedForms.OfType<LivePlayerTagForm>());
            Assert.Contains("SGP", Child(window, "profileSource").Text);
            Assert.Contains("60%", Child(window, "profileMetric4").AccessibleName);
            var team = (Button)Child(window, "profileMetric5");
            team.PerformClick();
            string evidence = Child(window, "profileEvidence").Text;
            Assert.Contains($"{known}/20 场", evidence);
            Assert.Equal(expected, evidence.Contains("承伤与控制"));
            Assert.Equal(expected, card.ProfilePreview.Contains("承伤与控制"));
            if (expected)
            {
                Assert.Contains($"{hits}/{known} 场", evidence);
                Assert.Contains("均 ≥25%", evidence);
            }
            if (known == 20 && hits == 12) CaptureProfile(window, "Team");
            Assert.Equal(1, calls);
        });

    [Theory]
    [InlineData(1700, "CHERRY", 4)]
    [InlineData(450, "ARAM", 5)]
    [InlineData(3270, "KIWI", 5)]
    public void NonRiftProfileDoesNotInventPositionsOrMissingPlacements(int queue, string mode, int count) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var page = ProfilePage();
            foreach (var game in page.Games!.Games)
            {
                game.GameMode = mode;
                game.QueueId = queue;
            }
            var card = CreateCard((method, _) => method.Name == "GetPageAsync"
                ? Task.FromResult<MatchHistoryResponse?>(page) : Task.FromResult<MatchDetail?>(null),
                queueId: queue, gameMode: mode);
            using var form = Mount(card);
            card.UpdatePosition("MID");
            card.OpenTagDetails(card, card.ClientRectangle, "玩家画像");
            var window = Assert.Single(form.OwnedForms.OfType<LivePlayerTagForm>());
            Assert.False(Child(window, "profileLane").Enabled);
            Assert.Contains("20/20", Child(window, "profileCaption").Text);
            for (int i = 0; i < 6; ++i) Assert.Equal(i < count, Child(window, "profileMetric" + i).Visible);
            if (mode == "CHERRY")
            {
                var topTwo = Child(window, "profileMetric3");
                Assert.Contains("名次未知", topTwo.AccessibleName);
                ((Button)topTwo).PerformClick();
                Assert.Contains("不按胜负反推", Child(window, "profileEvidence").Text);
            }
            CaptureProfile(window, mode);
        });
}
