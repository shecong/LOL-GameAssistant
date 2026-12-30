using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Matches;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class MatchReplayTests
{
    [Fact]
    public void ButtonsUseCurrentGameIdAndRecoverAfterFailure() => MatchListScrollingTests.OnUiThread(() =>
            {
                var calls = new List<(string, long)>();
                var features = Service<IClientFeatureService>((method, args) =>
                {
                    calls.Add((method.Name, (long)args[0]!));
                    return Task.FromResult(ClientFeatureResult.Failure("下载回放失败"));
                });
                using var actions = new MatchReplayActions(123456789, features);
                foreach (Control button in actions.Controls)
                    button.GetType().GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);
                Assert.Equal(new[] { ("DownloadReplayAsync", 123456789L), ("WatchReplayAsync", 123456789L) }, calls);
                Assert.All(actions.Controls.Cast<AntdUI.Button>(), button => { Assert.True(button.Enabled); Assert.False(button.Loading); });
            });

    [Fact]
    public void PendingRequestPreventsDuplicateActionsAndDisposalCancelsIt() => MatchListScrollingTests.OnUiThread(() =>
            {
                int calls = 0;
                CancellationToken token = default;
                var pending = new TaskCompletionSource<ClientFeatureResult>();
                var features = Service<IClientFeatureService>((_, args) =>
                {
                    calls++;
                    token = (CancellationToken)args[1]!;
                    return pending.Task;
                });
                var actions = new MatchReplayActions(42, features);
                Task request = actions.RunAsync(false);
                Assert.All(actions.Controls.Cast<Control>(), button => Assert.False(button.Enabled));
                Assert.True(actions.RunAsync(true).IsCompletedSuccessfully);
                Assert.Equal(1, calls);
                actions.Dispose();
                Assert.True(token.IsCancellationRequested);
                pending.SetResult(ClientFeatureResult.Success("已开始下载回放。"));
                request.GetAwaiter().GetResult();
            });

    [Fact]
    public void InvalidGameIdDoesNotSubmitRequests() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var actions = new MatchReplayActions(0, Service<IClientFeatureService>((_, _) => throw new Exception("Unexpected request")));
                actions.RunAsync(false).GetAwaiter().GetResult();
                actions.RunAsync(true).GetAwaiter().GetResult();
                Assert.All(actions.Controls.Cast<Control>(), button => Assert.False(button.Enabled));
            });

    [Theory]
    [InlineData(340)]
    [InlineData(680)]
    [InlineData(1100)]
    public void ReplayButtonsFitLocalDetailsAndDoNotSurviveSelectionChanges(int width) => MatchListScrollingTests.OnUiThread(() =>
            {
                using var pane = UiRedesignTests.CreateHistoryPane();
                pane.Width = width;
                var surface = Assert.Single(pane.Controls.OfType<FlowLayoutPanel>());
                foreach (bool hasEnemy in new[] { true, false })
                {
                    pane.SetDetail(UiRedesignTests.SampleMatch(hasEnemy), "player-1");
                    pane.PerformLayout();
                    var replay = Assert.Single(surface.Controls.OfType<MatchReplayActions>());
                    Assert.True(pane.ClientRectangle.Contains(surface.Bounds));
                    Assert.True(surface.ClientRectangle.Contains(replay.Bounds));
                    foreach (Control sibling in surface.Controls)
                        if (sibling != replay) Assert.False(replay.Bounds.IntersectsWith(sibling.Bounds));
                    Assert.Equal(2, replay.Controls.Count);
                    Assert.All(replay.Controls.Cast<Control>(), button => Assert.True(replay.ClientRectangle.Contains(button.Bounds)));
                    pane.SetLoading(new MatchHistoryGame { GameId = 42 }, "player-1");
                    Assert.True(replay.IsDisposed);
                    Assert.Empty(surface.Controls.OfType<MatchReplayActions>());
                }
                var remote = UiRedesignTests.SampleMatch(true);
                remote.IsCrossRegion = true;
                pane.SetDetail(remote, "player-1");
                Assert.Empty(surface.Controls.OfType<MatchReplayActions>());
                Assert.Contains(surface.Controls.Cast<Control>(), control => control.Text == "跨区回放不可用");
            });

    private static T Service<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        T proxy = DispatchProxy.Create<T, ChampSelectCompanionTests.ServiceProxy>();
        ((ChampSelectCompanionTests.ServiceProxy)(object)proxy).Handler = handler;
        return proxy;
    }
}
