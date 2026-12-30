using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Profiles;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Reflection;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class PanoramaProfileEntryTests
{
    private static string PortraitTip(Control tile)
    {
        tile.GetType().GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(tile, [new MouseEventArgs(MouseButtons.None, 0, 20, 16, 0)]);
        return Field<UiToolTip>(tile, "_tip").GetToolTip(tile);
    }

    private static Control Tile(Control view, int column = 0, int row = 0) =>
        ((TableLayoutPanel)view.Controls.Find("layoutGrid", true).Single()).GetControlFromPosition(column, row)!;

    private static LivePlayerForm Card(string? id, IMatchHistoryService history, bool bot = false) =>
        new(id, "Player", 0, "", bot, true, true, 420, "CLASSIC",
            Service<IPlayerProfileService>((_, _) => Task.FromResult<PlayerProfile?>(null)),
            Service<IProfileIconService>((_, _) => Task.FromResult<byte[]?>(null)), history,
            Service<IGameAssetService>((_, _) => Task.FromResult<GameAsset?>(null)));

    [Theory]
    [InlineData("zh-CN", "玩家画像")]
    [InlineData("en-US", "Player profile")]
    public void PortraitAndMenuOfferTheSameProfileOnlyForIdentifiedPlayers(string language, string caption) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            string previous = UiLanguage.Mode;
            try
            {
                UiLanguage.SetMode(language);
                var queries = new List<string>();
                int reads = 0;
                var history = Service<IMatchHistoryService>((_, _) => { reads++; return null; });
                using var player = Card("profile-self", history);
                using var bot = Card("bot", history, bot: true);
                using var unknown = Card(null, history);
                using var view = new LiveGameWorkspace(queries.Add) { Dock = DockStyle.Fill };
                using var window = new Form { ClientSize = new Size(1200, 700), Opacity = 0, ShowInTaskbar = false };
                window.Controls.Add(view);
                window.Show();
                view.SetLayout(LiveGameLayout.PanoramicCards);
                view.SetPlayers([player, bot, unknown], [], player.Puuid);

                Assert.Contains(caption, PortraitTip(Tile(view)), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(caption, PortraitTip(Tile(view, 1)), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(caption, PortraitTip(Tile(view, 2)), StringComparison.OrdinalIgnoreCase);
                ContextMenuTestDriver.Click(Tile(view), caption);
                Assert.Single(window.OwnedForms.OfType<LivePlayerTagForm>());
                Assert.Empty(queries);
                Assert.Equal(0, reads);
            }
            finally { UiLanguage.SetMode(previous); }
        });

    [Theory]
    [InlineData(" MID ", "MIDDLE", "中路", 2)]
    [InlineData("bot", "BOTTOM", "下路", 3)]
    [InlineData("ADC", "BOTTOM", "下路", 3)]
    [InlineData("Support", "UTILITY", "辅助", 4)]
    public void LateLegacyPositionAgreesWithTheProfileWithoutMovingTeamRows(
        string raw, string profileLane, string role, int column) => MatchListScrollingTests.OnUiThread(() =>
    {
        using var player = Card("legacy-position", Service<IMatchHistoryService>((_, _) => null));
        using var view = new LiveGameWorkspace();
        view.SetLayout(LiveGameLayout.PanoramicCards);
        view.SetPlayers([], [player]);
        var before = Tile(view, 0, 1);
        player.UpdatePosition(raw);
        Assert.Equal(profileLane, player.ProfilePosition);
        Assert.Equal(role, view.PositionFor(player));
        Assert.True(before.IsDisposed);
        Assert.Contains(role, Tile(view, column, 1).AccessibleName!);
    });

    [Fact]
    public void DelayedHistoryUpdatesTheOpenProfileAndHiddenCardsDoNotKeepAnOldPreview() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            string previous = UiLanguage.Mode;
            try
            {
                UiLanguage.SetMode("zh-CN");
                var pending = new TaskCompletionSource<MatchHistoryResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
                int reads = 0;
                using var player = Card(Guid.NewGuid().ToString(), Service<IMatchHistoryService>((method, _) =>
                {
                    if (method.Name != "GetPageAsync") return Task.FromResult<MatchDetail?>(null);
                    reads++;
                    return pending.Task;
                }));
                using var view = new LiveGameWorkspace { Dock = DockStyle.Fill };
                using var window = new Form { ClientSize = new Size(1200, 700), Opacity = 0, ShowInTaskbar = false };
                window.Controls.Add(view);
                window.Show();
                view.SetLayout(LiveGameLayout.PanoramicCards);
                view.SetPlayers([player], []);
                var tile = Tile(view);
                var load = player.EnsureDataLoadedAsync();
                Assert.Contains("等待读取战绩", PortraitTip(tile));
                ContextMenuTestDriver.Click(tile, "玩家画像");
                var details = Assert.Single(window.OwnedForms.OfType<LivePlayerTagForm>());
                Control Child(string name) => details.Controls.Find(name, true).Single();
                Assert.Contains("等待读取战绩", Child("profileSummary").Text);
                var now = DateTimeOffset.UtcNow;
                pending.SetResult(new()
                {
                    Games = new()
                    {
                        GameCount = 8,
                        Games = Enumerable.Range(1, 8).Select(i => new MatchHistoryGame
                        {
                            GameId = i, QueueId = 420, GameMode = "CLASSIC", GameDuration = 1800,
                            GameCreation = now.AddDays(-i).ToUnixTimeMilliseconds(),
                            Participants = [new() { stats = new() { Win = i % 2 == 0, kills = 2, deaths = 3, assists = 5 } }]
                        }).ToList()
                    }
                });
                Pump(load);
                Assert.Contains("8/8", Child("profileCaption").Text);
                Assert.Contains("8/8", PortraitTip(tile));
                view.Visible = false;
                UiLanguage.SetMode("en-US");
                view.Visible = true;
                Assert.Contains("Player profile", PortraitTip(tile));
                Assert.Contains("8/8 games", PortraitTip(tile));
                Assert.DoesNotContain("玩家画像", PortraitTip(tile));
                details.ShowTag("综合评分");
                // AntdUI 的菜单关闭动画期间，前一个菜单仍会出现在 OpenForms 中。
                PumpUntil(() => !System.Windows.Forms.Application.OpenForms.Cast<Form>().Any(form =>
                    form.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                        .Any(field => field.FieldType == typeof(AntdUI.ContextMenuStrip.Config) &&
                            field.GetValue(form) is AntdUI.ContextMenuStrip.Config menu && menu.Target.GetControl == tile)));
                ContextMenuTestDriver.Click(tile, "Player profile");
                Assert.Same(details, Assert.Single(window.OwnedForms.OfType<LivePlayerTagForm>()));
                Assert.True(Child("profileCaption").Visible);
                Assert.Equal(1, reads);
                player.RetireHistoryLoad();
                Assert.True(details.IsDisposed);
                Assert.DoesNotContain("8/8", PortraitTip(tile));
                Assert.Contains("History unavailable", PortraitTip(tile));
            }
            finally { UiLanguage.SetMode(previous); }
        });
}
