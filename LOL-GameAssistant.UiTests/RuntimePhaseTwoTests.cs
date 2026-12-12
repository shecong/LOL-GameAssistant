using LOL_GameAssistant.Application.Automation;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public class RuntimePhaseTwoTests
{
    [Theory]
    [InlineData(1366, 768)]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3440, 1440)]
    [InlineData(3840, 2160)]
    public void WindowMatrix(int width, int height)
    {
        foreach (int x in new[] { 0, -width, 1920 })
        {
            Rectangle screen = new(x, -100, width, height);
            Rectangle work = new(x, -100, width, height - 48);
            foreach (Rectangle client in new[] { screen, new(x + 100, 40, 800, 500),
                new(x - 280, -200, 1280, 800), new(x + width - 600, 140, 900, 620) })
            {
                foreach (int dpi in new[] { 96, 120, 144, 168, 192 })
                {
                    var bounds = ChampSelectCompanionForm.CompanionBounds(client, work, dpi);
                    Assert.True(work.Contains(bounds));
                    Assert.True(bounds.Width > 0 && bounds.Height > 0);
                    if (Math.Max(client.Left - work.Left, work.Right - client.Right) >= bounds.Width)
                        Assert.False(client.IntersectsWith(bounds));
                }
                var battle = BattleOverlayController.CalculateSize(client, screen);
                var area = Rectangle.Intersect(client, screen);
                Assert.InRange(battle.Width, 1, (int)Math.Ceiling(area.Width * .9));
                Assert.InRange(battle.Height, 1, (int)Math.Ceiling(area.Height * .85));
                Assert.InRange(Math.Abs(battle.Width - battle.Height * 1120d / 680), 0, 2);
            }
        }
    }

    [Fact]
    public async Task KdaSingleFlightAndCancellation()
    {
        using var phase = new CancellationTokenSource();
        using var kda = new GameKdaCoordinator();
        kda.Begin(phase.Token);
        int sent = 0;
        Task Schedule() => kda.ScheduleAsync(_ => { sent++; kda.Sent = true; return Task.CompletedTask; }, e => throw e);
        var old = Schedule();
        await Schedule();
        Assert.Equal(0, sent);
        phase.Cancel();
        await old.WaitAsync(TimeSpan.FromSeconds(1));
        kda.MarkReady();
        await Schedule();
        Assert.Equal(0, sent);
        kda.Begin(default);
        var pending = Schedule();
        Assert.False(pending.IsCompleted);
        kda.MarkReady();
        await pending;
        await Schedule();
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task DisablingAutomaticLeavesManualReadinessIntact()
    {
        using var kda = new GameKdaCoordinator();
        kda.Begin(default);
        var auto = kda.ScheduleAsync(_ => throw new Exception(), e => throw e);
        var manual = kda.WaitAsync(TimeSpan.FromSeconds(10), kda.RosterToken);
        kda.StopAutomatic();
        await auto.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(manual.IsCompleted);
        kda.MarkReady();
        await manual.WaitAsync(TimeSpan.FromSeconds(1));
        var token = kda.RosterToken;
        kda.Reset();
        Assert.True(token.IsCancellationRequested);
    }


    [Fact]
    public async Task CancelledBatchNeverGetsToForegroundOrInput()
    {
        using var sender = new LOL_GameAssistant.Helper.QuickMessageSenderController(null!);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendBatchToGameAsync(["test"], false, false, 2, requireForeground: true, cancellationToken: new(true)));
    }

    private sealed class Settings : IApplicationSettingsStore
    {
        public AssistantSettings Load() => new() { NotifyOnGameEnd = true, AutoHonor = true, HonorStrategy = "manual" };
        public string GetStoragePath() => "";
        public void Save(AssistantSettings settings) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SettlementIsOncePerMatchAndErrorDoesNotStartAutomation()
    {
        var automation = new PostGameAutomation(null!, null!);
        int notices = 0, logs = 0;
        var flow = new PostGameCoordinator(automation, new Settings(), () => notices++, _ => logs++, e => throw e);
        flow.Observe(GameFlowPhase.WaitingForStats);
        await flow.FinishAsync(default);
        int once = logs;
        Assert.True(once > 0);
        flow.ConnectionChanged();
        flow.Observe(GameFlowPhase.EndOfGame);
        await flow.FinishAsync(default);
        Assert.Equal((1, once), (notices, logs));
        flow.Observe(GameFlowPhase.InProgress);
        flow.Observe(GameFlowPhase.TerminatedInError);
        await flow.FinishAsync(default);
        Assert.Equal((2, once), (notices, logs));
        flow.Observe(GameFlowPhase.ChampSelect);
        flow.Observe(GameFlowPhase.EndOfGame);
        await flow.FinishAsync(new(true));
        Assert.Equal(2, notices);
        await flow.FinishAsync(default);
        Assert.Equal((3, once * 2), (notices, logs));
    }
}
