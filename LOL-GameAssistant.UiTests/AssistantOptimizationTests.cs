using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Matches;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

public sealed class AssistantOptimizationTests
{
    [Fact]
    public async Task FirstPageGetsPriorityWithoutStarvingRegularReads()
    {
        var gate = new MatchReadPriorityGate(1);
        await gate.EnterAsync(false, default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var regular = gate.EnterAsync(false, timeout.Token);
        var foreground = Enumerable.Range(0, 4).Select(_ => gate.EnterAsync(true, timeout.Token)).ToList();
        gate.Exit();
        for (int i = 0; i < 3; i++)
        {
            var winner = await Task.WhenAny(foreground);
            await winner;
            foreground.Remove(winner);
            Assert.False(regular.IsCompleted);
            gate.Exit();
        }
        await regular;
        Assert.False(foreground[0].IsCompleted);
        gate.Exit();
        await foreground[0];
        gate.Exit();
    }

    [Fact]
    public async Task LiveReadEndsAfterLastConsumerLeavesButNotAfterFirst()
    {
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = Service<IMatchHistoryService>((method, args) =>
        {
            Assert.Equal("GetPageAsync", method.Name);
            return WaitForCancellation((CancellationToken)args[3]!);
        });
        async Task<MatchHistoryResponse?> WaitForCancellation(CancellationToken token)
        {
            try { await Task.Delay(Timeout.Infinite, token); return null; }
            finally { retired.TrySetResult(); }
        }

        var repository = new PlayerHistoryRepository(source, context: () => "test");
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var a = repository.GetBatchAsync("p", first.Token, limit: MatchDataPolicy.LiveSummaryLimit);
        var b = repository.GetBatchAsync("p", second.Token, limit: MatchDataPolicy.LiveSummaryLimit);
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.False(retired.Task.IsCompleted);
        second.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        await retired.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Theory]
    [InlineData(true, false, 100)]
    [InlineData(true, true, 200)]
    [InlineData(false, false, 500)]
    public void OverlayVisibilityKeepsFastForegroundPathAndBacksOffOtherwise(bool foreground, bool collapsed, int interval)
        => Assert.Equal(interval, MayhemOverlayController.VisibilityPollInterval(foreground, collapsed));
}
