using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class PenguClientRestartTests
{
    [Theory]
    [InlineData("None", true)]
    [InlineData("\"Lobby\"", true)]
    [InlineData("EndOfGame", false)]
    public async Task ManualRestartSubmitsOnceEvenWhenTheResponseIsUnconfirmed(string phase, bool accepted)
    {
        using var lifetime = new CancellationTokenSource();
        var calls = new List<string>();
        var lcu = Service<ILcuRequestSender>((method, args) =>
        {
            Assert.Equal(lifetime.Token, (CancellationToken)args[^1]!);
            calls.Add(method.Name + " " + args[0]);
            if (method.Name == nameof(ILcuRequestSender.GetStringAsync)) return Task.FromResult(phase);
            Assert.Equal("{}", args[1]);
            return Task.FromResult(accepted);
        });

        var result = await ClientRestartPolicy.RequestAsync(lcu, () => false, () => true, lifetime.Token);
        Assert.Equal(accepted ? ClientRestartResult.Requested : ClientRestartResult.Unconfirmed, result);
        Assert.Equal(["GetStringAsync /lol-gameflow/v1/gameflow-phase", "PostAsync /riotclient/kill-and-restart-ux"], calls);
    }

    [Theory]
    [InlineData("Matchmaking")]
    [InlineData("ReadyCheck")]
    [InlineData("ChampSelect")]
    [InlineData("InProgress")]
    [InlineData("FuturePhase")]
    public async Task BothPoliciesRejectBusyOrUnknownPhases(string phase)
    {
        var lcu = Service<ILcuRequestSender>((method, _) =>
        {
            Assert.Equal(nameof(ILcuRequestSender.GetStringAsync), method.Name);
            return Task.FromResult(phase);
        });
        foreach (bool strict in new[] { false, true })
            Assert.Equal(ClientRestartResult.Busy,
                await ClientRestartPolicy.RequestAsync(lcu, () => false, () => true, default, requireKnownPhase: strict));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("Closed")]
    public async Task MissingPhaseNeverAuthorizesManualRestart(string? phase)
    {
        int posts = 0;
        var lcu = Service<ILcuRequestSender>((method, _) =>
        {
            if (method.Name == nameof(ILcuRequestSender.GetStringAsync)) return Task.FromResult(phase);
            Assert.Equal(nameof(ILcuRequestSender.PostAsync), method.Name);
            posts++;
            return Task.FromResult(true);
        });
        Assert.Equal(ClientRestartResult.PhaseUnavailable,
            await ClientRestartPolicy.RequestAsync(lcu, () => false, () => true, default));
        Assert.Equal(0, posts);

        // 老版本的自动加载流程允许空阶段，但不接受显式的 Closed 或 null 文本。
        bool legacyEmpty = phase is null or "" or "\"\"";
        var automatic = await ClientRestartPolicy.RequestAsync(lcu, () => false, () => true, default, requireKnownPhase: false);
        Assert.Equal(legacyEmpty ? ClientRestartResult.Requested : ClientRestartResult.Busy, automatic);
        Assert.Equal(legacyEmpty ? 1 : 0, posts);
    }

    [Fact]
    public async Task BothProcessChecksAreRepeatedBeforeSendingAndCancellationWins()
    {
        using var lifetime = new CancellationTokenSource();
        int reads = 0;
        var lcu = Service<ILcuRequestSender>((method, _) =>
        {
            Assert.Equal(nameof(ILcuRequestSender.GetStringAsync), method.Name);
            if (++reads == 3) lifetime.Cancel();
            return Task.FromResult("Lobby");
        });
        Assert.Equal(ClientRestartResult.Busy, await ClientRestartPolicy.RequestAsync(lcu, () => true, () => true, default));
        Assert.Equal(ClientRestartResult.NotRunning, await ClientRestartPolicy.RequestAsync(lcu, () => false, () => false, default));
        Assert.Equal(0, reads);
        Assert.Equal(ClientRestartResult.Busy, await ClientRestartPolicy.RequestAsync(lcu, () => reads == 1, () => true, default));
        Assert.Equal(ClientRestartResult.NotRunning, await ClientRestartPolicy.RequestAsync(lcu, () => false, () => reads < 2, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClientRestartPolicy.RequestAsync(lcu, () => false, () => true, lifetime.Token));
        Assert.Equal(3, reads);
    }

    [Fact]
    public void SettingsAndDownloadButtonsCannotSubmitConcurrently() => MatchListScrollingTests.OnUiThread(() =>
    {
        int requests = 0;
        var pending = new TaskCompletionSource<ClientRestartResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ClientRestartResult> Request(CancellationToken token)
        {
            Interlocked.Increment(ref requests);
            return pending.Task.WaitAsync(token);
        }

        var reports = new List<bool>();
        using var settings = PenguClientRestart.CreateButton((_, ok) => reports.Add(ok), Request);
        using var downloads = PenguClientRestart.CreateButton((_, ok) => reports.Add(ok), Request);
        settings.PerformClick();
        try
        {
            PumpUntil(() => Volatile.Read(ref requests) == 1);
            Assert.False(settings.Enabled);
            downloads.PerformClick();
            Assert.False(Assert.Single(reports));
            Assert.True(downloads.Enabled);
        }
        finally { pending.TrySetResult(ClientRestartResult.Busy); }
        PumpUntil(() => reports.Count == 2);
        Assert.False(reports[1]);
        Assert.Equal(1, requests);
        Assert.True(settings.Enabled);
        Assert.False(settings.Loading);
    });
}
