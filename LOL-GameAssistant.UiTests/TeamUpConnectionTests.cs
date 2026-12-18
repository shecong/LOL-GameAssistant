using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.TeamUp;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Infrastructure.Lounge;
using LOL_GameAssistant.Infrastructure.WeGame;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class TeamUpConnectionTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void WeGameExitIsRequestedOnlyAfterSuccessfulButtonConnection(bool connected, bool closeSucceeded)
        => MatchListScrollingTests.OnUiThread(() =>
        {
            using var client = new LoungeClient(new LoungeLcuReader(Service<ILcuRequestSender>((_, _) => Task.FromResult<string?>(null))));
            var teamUp = new TestTeamUp();
            int exitRequests = 0;
            using var view = new LoungeForm(client, teamUp, () =>
            {
                exitRequests++;
                return Task.FromResult(closeSucceeded);
            });
            using var window = new Form();
            window.Controls.Add(view);
            window.Show();
            view.Controls.OfType<AntdUI.Tabs>().Single().SelectedIndex = 1;
            PumpUntil(() => teamUp.RoomLoads >= 1);
            Assert.Equal(0, exitRequests);
            int initialRoomLoads = teamUp.RoomLoads;

            var button = (AntdUI.Button)view.Controls.Find("teamUpConnect", true).Single();
            var status = (AntdUI.Label)view.Controls.Find("teamUpStatus", true).Single();
            teamUp.NextConnection = new();
            button.PerformClick();
            Assert.False(button.Enabled);
            Assert.Equal(0, exitRequests);

            teamUp.NextConnection.SetResult(connected);
            PumpUntil(() => button.Enabled);
            Assert.Equal(connected ? 1 : 0, exitRequests);
            Assert.Equal(initialRoomLoads + (connected ? 1 : 0), teamUp.RoomLoads);
            Assert.Equal(!connected ? "连接失败" : closeSucceeded ? "已刷新" : "已刷新 · WeGame 未能自动退出", status.Text);
        });

    [Fact]
    public void ModeAndKeywordFilterVisibleCardsAndStayAppliedAfterRefresh()
        => MatchListScrollingTests.OnUiThread(() =>
        {
            using var client = new LoungeClient(new LoungeLcuReader(Service<ILcuRequestSender>((_, _) => Task.FromResult<string?>(null))));
            var teamUp = new TestTeamUp
            {
                Rooms =
                [
                    Room("a", "ARAM 开黑", 450, "Alice"),
                    Room("b", "双排上分", 440, "ALICE#123"),
                    Room("c", "Alice 随缘", 440, "Bob"),
                    Room("d", "练英雄", 440, "Carol"),
                ],
            };
            using var view = new LoungeForm(client, teamUp, () => Task.FromResult(true));
            using var window = new Form { ClientSize = new Size(1000, 620) };
            window.Controls.Add(view);
            window.Show();
            view.Controls.OfType<AntdUI.Tabs>().Single().SelectedIndex = 1;
            PumpUntil(() => teamUp.RoomLoads >= 1);
            int initialLoads = teamUp.RoomLoads;

            var mode = (AntdUI.Select)view.Controls.Find("teamUpMode", true).Single();
            var search = (AntdUI.Input)view.Controls.Find("teamUpSearch", true).Single();
            var refresh = (AntdUI.Button)view.Controls.Find("teamUpRefresh", true).Single();
            var filterStatus = (AntdUI.Label)view.Controls.Find("teamUpFilterStatus", true).Single();
            Assert.Equal(new[] { "a", "b", "c", "d" }, VisibleRooms(view));
            mode.SelectedIndex = Array.FindIndex(TeamUpMode.All.Keys.ToArray(), key => key == 440) + 1;
            Assert.Equal(new[] { "b", "c", "d" }, VisibleRooms(view));
            search.Text = "  alice  ";
            Assert.Equal(new[] { "b", "c" }, VisibleRooms(view));
            Assert.Equal("显示 2 / 4 个房间", filterStatus.Text);
            search.Text = "没有这个关键词";
            Assert.Empty(VisibleRooms(view));
            Assert.Equal("没有符合筛选条件的房间", filterStatus.Text);
            search.Text = "alice";
            Assert.Equal(initialLoads, teamUp.RoomLoads);

            teamUp.Rooms = [Room("e", "一起上分", 440, "Alice"), .. teamUp.Rooms];
            refresh.PerformClick();
            PumpUntil(() => teamUp.RoomLoads > initialLoads);
            Assert.Null(teamUp.LastRequestedKeyword);
            Assert.Equal(new[] { "e", "b", "c" }, VisibleRooms(view));
            search.Text = "";
            mode.SelectedIndex = 0;
            Assert.Equal(new[] { "e", "a", "b", "c", "d" }, VisibleRooms(view));
        });

    private static TeamUpRoom Room(string id, string title, int mode, string owner)
        => new(id, title, mode, 0, 0, 0, 0, 0, owner, 1, "", "", []);

    private static string[] VisibleRooms(Control root)
        => root.Controls.OfType<TeamUpCard>().Where(card => card.Visible).Select(card => card.Room.RoomId)
            .Concat(root.Controls.Cast<Control>().Where(control => control is not TeamUpCard).SelectMany(VisibleRooms))
            .ToArray();

    private sealed class TestTeamUp : ITeamUpService
    {
        public TaskCompletionSource<bool>? NextConnection { get; set; }
        public bool IsConnected => false;
        public string CookieSource => "";
        public string LastStatus { get; private set; } = "";
        public int RoomLoads { get; private set; }
        public IReadOnlyList<TeamUpRoom> Rooms { get; set; } = [];
        public string? LastRequestedKeyword { get; private set; }

        public async Task<bool> ConnectAsync(string? manualCookie, bool allowScan, int area, CancellationToken cancellationToken)
        {
            bool connected = NextConnection is null || await NextConnection.Task;
            LastStatus = connected ? "已连接" : "连接失败";
            return connected;
        }

        public Task<IReadOnlyList<TeamUpRoom>> GetRoomsAsync(string? keyword, CancellationToken cancellationToken)
        {
            RoomLoads++;
            LastRequestedKeyword = keyword;
            LastStatus = "已刷新";
            return Task.FromResult(Rooms);
        }

        public Task<TeamUpJoinResult> JoinAsync(TeamUpRoom room, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TeamUpCreateRoomResult> CreateRoomAsync(TeamUpCreateRoomRequest request, CancellationToken cancellationToken)
            => Task.FromResult(new TeamUpCreateRoomResult(false, null, "未实现"));
        public void Disconnect() { }
    }
}
