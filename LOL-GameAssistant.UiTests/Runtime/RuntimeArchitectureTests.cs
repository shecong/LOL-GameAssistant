using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class RuntimeArchitectureTests
{
    [Fact]
    public void IgnoreDuplicatesAndOutOfOrderRefresh()
    {
        using var flow = new GameLifecycleManager();
        Assert.True(flow.Move("ChampSelect"));
        long rev = flow.Revision;
        var token = flow.Token;
        Assert.False(flow.Move("champselect"));
        Assert.False(flow.Move("9999"));
        Assert.False(flow.Move("ChampSelect, Lobby"));
        Assert.False(token.IsCancellationRequested);
        Assert.True(flow.Move("GameStart", rev));
        Assert.True(token.IsCancellationRequested);
        Assert.False(flow.Move("Lobby", rev));
        Assert.Equal(GameFlowPhase.GameStart, flow.Phase);
        Assert.False(PerformanceManager.AllowMaintenance(flow.Phase));
    }

    [Fact]
    public void IdentitySurvivesReconnectButNotMatchChange()
    {
        using var flow = new GameLifecycleManager();
        flow.Move("InProgress");
        Assert.False(flow.Move("InProgress", gameId: 42));
        var session = flow.Session!;
        var match = session.Lifetime;
        Assert.Equal(42, session.GameId);
        var lease = flow.Token;
        flow.Suspend();
        Assert.True(lease.IsCancellationRequested);
        Assert.False(match.IsCancellationRequested);
        Assert.True(flow.Move("InProgress", gameId: 42));
        Assert.Same(session, flow.Session);
        Assert.True(flow.Move("InProgress", gameId: 43));
        Assert.True(match.IsCancellationRequested);
        Assert.NotSame(session, flow.Session);
        var next = flow.Session!.Lifetime;
        Assert.True(flow.Move("TerminatedInError"));
        Assert.True(next.IsCancellationRequested);
        Assert.Null(flow.Session);
    }

    [Fact]
    public async Task SchedulerKeepsNewOwnerAfterRetiredWorkFinishes()
    {
        var errors = new List<Exception>();
        using var jobs = new BackgroundTaskScheduler(errors.Add);
        using var phase = new CancellationTokenSource();
        int calls = 0;
        var old = new TaskCompletionSource();
        var next = new TaskCompletionSource();
        jobs.Start(GameWork.Roster, phase.Token, _ => { calls++; return old.Task; });
        jobs.Start(GameWork.Roster, phase.Token, _ => { calls++; return Task.CompletedTask; });
        Assert.Equal(1, calls);
        phase.Cancel();
        jobs.Start(GameWork.Roster, default, _ => next.Task);
        old.SetResult();
        await Task.Yield();
        Assert.Equal(1, jobs.Count);
        jobs.Stop(GameWork.Roster);
        next.SetResult();
        Assert.Equal(0, jobs.Count);
        jobs.Start(GameWork.DraftBuild, default, _ => throw new InvalidOperationException());
        Assert.Single(errors);
        Assert.Equal(0, jobs.Count);
    }

    [Fact]
    public async Task SharedReadDoesNotLetOneWaiterCancelTheOthers()
    {
        var response = new TaskCompletionSource<string?>();
        var store = new GameDataSnapshotService<string>(_ => response.Task, () => "a", TimeSpan.FromSeconds(1));
        using var cancel = new CancellationTokenSource();
        var first = store.GetAsync(cancel.Token);
        var second = store.GetAsync();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        response.SetResult("roster");
        Assert.Equal("roster", await second);
        Assert.Equal("roster", await store.GetAsync());
        Assert.Equal((1, 2), store.Statistics);
    }

    [Fact]
    public async Task LateReadsCannotRepopulateAfterInvalidationOrAccountSwitch()
    {
        string key = "a";
        var pending = new TaskCompletionSource<string?>();
        var store = new GameDataSnapshotService<string>(_ => pending.Task, () => key, TimeSpan.FromMinutes(1));
        var old = store.GetAsync();
        store.Invalidate();
        pending.SetResult("old");
        Assert.Null(await old);
        pending = new();
        var another = store.GetAsync();
        key = "b";
        pending.SetResult("stale");
        Assert.Null(await another);
        pending = new();
        pending.SetResult("current");
        Assert.Equal("current", await store.GetAsync());
        Assert.Equal(3, store.Statistics.Requests);
    }

    [Fact]
    public void SettingsOnlyActivateAffectedModules()
    {
        var changes = new SettingsCoordinator();
        var value = new AssistantSettings();
        Assert.Equal(SettingsChange.All, changes.Observe(value));
        Assert.Equal(SettingsChange.None, changes.Observe(value));
        Assert.True(value.HighPerformanceEnabled);
        value.HighPerformanceEnabled = false;
        Assert.Equal(SettingsChange.Performance, changes.Observe(value));
        Assert.Equal(SettingsChange.None, changes.Observe(value.Copy()));
        value.ThemeMode = "dark";
        Assert.Equal(SettingsChange.Appearance, changes.Observe(value));
        value.MayhemAutoScanEnabled = !value.MayhemAutoScanEnabled;
        Assert.Equal(SettingsChange.Overlays, changes.Observe(value));
        value.Ai.DynamicRefreshSeconds++;
        Assert.Equal(SettingsChange.Recommendations, changes.Observe(value));
        value.AutoRefresh = !value.AutoRefresh;
        Assert.Equal(SettingsChange.Refresh, changes.Observe(value));
        value.GameKdaAnnouncementEnabled = !value.GameKdaAnnouncementEnabled;
        Assert.Equal(SettingsChange.Announcements, changes.Observe(value));
        value.UseTraditionalKdaRating = true;
        Assert.Equal(SettingsChange.Rating, changes.Observe(value));
        Assert.Equal(SettingsChange.None, changes.Observe(value.Copy()));
        value.RecentPerformanceMinimumGames++;
        Assert.Equal(SettingsChange.Rating, changes.Observe(value));
    }

    [Fact]
    public void SilentModeDoesNotScheduleUnrequestedActivity()
    {
        Assert.Equal(Timeout.Infinite, SkinIntentAutoApply.DelayFor(GameFlowPhase.InProgress, false));
        Assert.Equal(Timeout.Infinite, SkinIntentAutoApply.DelayFor(GameFlowPhase.EndOfGame, true));
        Assert.True(SkinIntentAutoApply.DelayFor(GameFlowPhase.ChampSelect, false) > 0);
        var mode = PerformanceManager.Mode(GameFlowPhase.InProgress, false);
        Assert.False(PerformanceManager.NeedsRoster(mode, false));
        Assert.True(PerformanceManager.NeedsRoster(mode, true));
        Assert.False(PerformanceManager.AllowMaintenance(GameFlowPhase.InProgress));
        Assert.False(PerformanceManager.AllowMaintenance(GameFlowPhase.ReadyCheck));
        Assert.False(PerformanceManager.AllowMaintenance(GameFlowPhase.Matchmaking));
        Assert.True(PerformanceManager.AllowMaintenance(GameFlowPhase.Lobby));
    }
}
