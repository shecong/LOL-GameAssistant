using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Profiles;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Reflection;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class PanoramaInteractionTests
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public void ManualLaneFollowsThePlayerAcrossSideConfirmationAndCanBeReassigned() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var me = Player("本人", "top");
            using var ally = Player("队友", "jungle");
            using var enemy = Player("对手", "middle");
            using var view = new LiveGameWorkspace { Dock = DockStyle.Fill };
            using var form = Mount(view);
            view.SetPlayers([me, ally], [enemy], me.Puuid, sidesKnown: false);
            Assert.Contains("阵营待确认", Tile(view, 0, 0).AccessibleName!);
            ContextMenuTestDriver.Click(Tile(view, 0, 0), "中路");
            Assert.Contains("本人", Tile(view, 2, 0).AccessibleName!);
            ContextMenuTestDriver.Click(Tile(view, 1, 0), "中路");
            Assert.Equal("上路", view.PositionFor(me));
            Assert.Contains("队友", Tile(view, 2, 0).AccessibleName!);

            ally.UpdatePosition("utility");
            view.SetPlayers([enemy], [me, ally], me.Puuid);
            Assert.Contains("蓝方，对手", Tile(view, 2, 0).AccessibleName!);
            Assert.Contains("红方，本人，自己", Tile(view, 0, 1).AccessibleName!);
            Assert.Contains("红方，队友", Tile(view, 2, 1).AccessibleName!);
            string manual = Hover(Tile(view, 2, 1), "中路");
            Assert.NotEqual(Hover(Tile(view, 2, 0), "中路"), manual);
            ContextMenuTestDriver.Click(Tile(view, 2, 1), "恢复识别位置");
            Assert.Contains("队友", Tile(view, 4, 1).AccessibleName!);
            Assert.Equal("辅助", view.PositionFor(ally));
        });

    [Fact]
    public void NarrowTileKeepsClickableEvidenceAndScrollableHistoryAfterResize() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var me = Player("本人", "middle");
            me.SetPremadeGroup(1, ["本人", "队友"], isInferred: true);
            var games = Enumerable.Range(1, 10).Select(id => new MatchHistoryGame
                { GameId = id, QueueId = 420, GameDuration = 1800 }).ToArray();
            typeof(LivePlayerForm).GetField("_previewRows", PrivateInstance)!.SetValue(me, games);
            var queries = new List<string>();
            using var view = new LiveGameWorkspace(queries.Add);
            using var form = Mount(view);
            view.Size = new Size(1200 * view.DeviceDpi / 96, 680 * view.DeviceDpi / 96);
            view.SetPlayers([me], [], me.Puuid);
            var tile = Tile(view, 2, 0);
            Assert.Equal(me.TagExplanation(me.LayoutGroup), Hover(tile, me.LayoutGroup));
            view.Size = new Size(475 * view.DeviceDpi / 96, 270 * view.DeviceDpi / 96);
            Assert.Equal(me.TagExplanation(me.LayoutGroup), Hover(tile, "更多标签"));
            Assert.NotEmpty(Hover(tile, "中路"));
            Assert.Equal(1, Field<int>(tile, "_visibleMatches"));
            Mouse(tile, "OnMouseWheel", new HandledMouseEventArgs(MouseButtons.None, 0, 12, 10, -1200));
            Assert.Equal(9, Field<int>(tile, "_firstMatch"));
            var target = Badge(tile, "更多标签");
            Mouse(tile, "OnMouseClick", target);
            Mouse(tile, "OnMouseDoubleClick", target);
            using var details = Field<LivePlayerTagForm>(me, "_tagWindow");
            Assert.Contains("队友", Field<AntdUI.Input>(details, "_text").Text);
            Assert.Empty(queries);
        });

    private static Form Mount(LiveGameWorkspace view)
    {
        var form = new Form { ClientSize = new Size(1240, 700), Opacity = 0, ShowInTaskbar = false };
        form.Controls.Add(view);
        form.Show();
        view.SetLayout(LiveGameLayout.PanoramicCards);
        return form;
    }

    private static Control Tile(Control view, int column, int row) =>
        ((TableLayoutPanel)view.Controls.Find("layoutGrid", true).Single()).GetControlFromPosition(column, row)!;

    private static MouseEventArgs Badge(Control tile, string key)
    {
        var bounds = Field<List<(RectangleF Bounds, string Key)>>(tile, "_tagHits").Single(h => h.Key == key).Bounds;
        return new MouseEventArgs(MouseButtons.Left, 1, (int)((bounds.X + bounds.Width / 2) * tile.DeviceDpi / 96f),
            (int)((bounds.Y + bounds.Height / 2) * tile.DeviceDpi / 96f), 0);
    }

    private static string Hover(Control tile, string key)
    {
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        tile.DrawToBitmap(bitmap, tile.ClientRectangle);
        Mouse(tile, "OnMouseMove", Badge(tile, key));
        return Field<UiToolTip>(tile, "_tip").GetToolTip(tile);
    }

    private static void Mouse(Control tile, string method, MouseEventArgs mouse) =>
        tile.GetType().GetMethod(method, PrivateInstance)!.Invoke(tile, [mouse]);

    private static LivePlayerForm Player(string name, string position) =>
        new(Guid.NewGuid().ToString(), name, 0, position, false, true, true, 420, "CLASSIC",
            Service<IPlayerProfileService>(), Service<IProfileIconService>(), Service<IMatchHistoryService>(),
            Service<IGameAssetService>());

    private static T Service<T>() where T : class
    {
        T proxy = DispatchProxy.Create<T, ChampSelectCompanionTests.ServiceProxy>();
        ((ChampSelectCompanionTests.ServiceProxy)(object)proxy).Handler = (_, _) => null;
        return proxy;
    }
}
