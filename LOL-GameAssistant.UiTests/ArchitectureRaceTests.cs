using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Infrastructure.Sgp;
using LOL_GameAssistant.Domain.LeagueClient;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class ArchitectureRaceTests
{
    [Fact]
    public void FirstIdentityDoesNotCancelReadsButRealAccountSwitchDoes()
    {
        var context = new ClientSessionContext();
        context.SetClient("client-a");
        var initiated = context.Capture();
        Assert.True(context.ConfirmAccount(initiated, "account-a"));
        Assert.Equal(initiated.Key, context.Capture().Key);
        Assert.False(initiated.Token.IsCancellationRequested);
        Assert.True(context.ConfirmAccount(context.Capture(), "account-b"));
        Assert.True(initiated.Token.IsCancellationRequested);
        Assert.NotEqual(initiated.Key, context.Capture().Key);
        Assert.False(context.ConfirmAccount(initiated, "account-a"));
    }

    [Fact]
    public void OldProfileCannotBindToReplacementClient()
    {
        var context = new ClientSessionContext();
        context.SetClient("same-port");
        var old = context.Capture();
        context.SetClient("new-port");
        context.SetClient("same-port");
        Assert.NotEqual(old.Key, context.Capture().Key);
        Assert.False(context.ConfirmAccount(old, "previous-account"));
        Assert.True(context.ConfirmAccount(context.Capture(), "next-account"));
    }

    [Fact]
    public async Task CredentialReadsShareOnlyInflightSameKindAndCancelWaitersIndependently()
    {
        var sessions = new ClientSessionContext();
        var cache = new ConcurrentCredentialReads();
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        Task<string> Read(bool league, CancellationToken token)
        { Interlocked.Increment(ref reads); return answer.Task.WaitAsync(token); }

        using var stop = new CancellationTokenSource();
        var canceled = cache.GetAsync(sessions.Capture(), false, Read, stop.Token);
        var kept = cache.GetAsync(sessions.Capture(), false, Read, default);
        var otherKind = cache.GetAsync(sessions.Capture(), true, Read, default);
        Assert.Equal(2, Volatile.Read(ref reads));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        answer.SetResult("test");
        Assert.Equal("test", await kept);
        Assert.Equal("test", await otherKind);
        await cache.GetAsync(sessions.Capture(), false, Read, default);
        Assert.Equal(3, Volatile.Read(ref reads));
    }

    [Theory]
    [InlineData(GameFlowPhase.InProgress, false, false, false, false)]
    [InlineData(GameFlowPhase.InProgress, false, true, false, true)]
    [InlineData(GameFlowPhase.Lobby, false, true, true, false)]
    [InlineData(GameFlowPhase.ChampSelect, false, false, true, true)]
    [InlineData(GameFlowPhase.InProgress, true, false, false, true)]
    public void PhaseAndExplicitConsumersDetermineRosterBudget(GameFlowPhase phase, bool visible,
        bool gameKda, bool draftKda, bool expected) =>
        Assert.Equal(expected, PerformanceManager.HasRosterConsumer(phase, visible, gameKda, draftKda));

    [Fact]
    public async Task RefreshesCoalesceAndEscalateForceWithoutDroppingNewPhase()
    {
        var coordinator = new LiveRosterCoordinator();
        using var entered = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = new List<bool>();
        async Task Read(bool force)
        {
            starts.Add(force);
            if (starts.Count == 1) await unblock.Task.WaitAsync(entered.Token);
        }
        var first = coordinator.RefreshAsync(false, Read, () => true, _ => {});
        var second = coordinator.RefreshAsync(false, Read, () => true, _ => {});
        var newer = coordinator.RefreshAsync(false, Read, () => true, _ => {}, revision: 1);
        var manual = coordinator.RefreshAsync(true, Read, () => true, _ => {}, revision: 1);
        Assert.Single(starts);
        unblock.SetResult();
        await Task.WhenAll(first, second, newer, manual);
        Assert.Equal(new[] { false, true }, starts);
    }
}
