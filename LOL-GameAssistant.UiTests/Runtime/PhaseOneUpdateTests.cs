using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using System.IO.Pipes;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class PhaseOneUpdateTests : IDisposable
{
    private readonly string _install = Directory.CreateTempSubdirectory("助手 启动交接 ").FullName;
    private readonly string _token = Guid.NewGuid().ToString("N");
    private string Root => Path.Combine(_install, ".update");
    private string Job => Path.Combine(Root, _token);
    private string Marker => Path.Combine(Root, UpdateRecovery.Marker);
    private string State => Path.Combine(Job, "state.txt");

    public void Dispose() => Directory.Delete(_install, true);

    [Theory]
    [InlineData(null)]
    [InlineData("ready")]
    [InlineData("backing_up")]
    [InlineData("failed")]
    [InlineData("rolledback")]
    [InlineData("completed")]
    public void NormalStartupAcceptsOnlyInactiveTransactions(string? state)
    {
        Assert.True(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe"], out var initial, out _));
        Assert.Null(initial);
        Directory.CreateDirectory(Job);
        if (state != null) File.WriteAllText(State, state);
        File.WriteAllText(Path.Combine(Root, "active-job.txt.tmp"), "unfinished write");
        Assert.True(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe"], out var confirmation, out _));
        Assert.Null(confirmation);
        Assert.False(File.Exists(Marker));
    }

    [Theory]
    [InlineData("starting")]
    [InlineData("applying")]
    [InlineData("recovery_failed")]
    [InlineData("")]
    [InlineData("unrecognized")]
    [InlineData(null)]
    public void MissingMarkerDoesNotHidePendingRollback(string? state)
    {
        Directory.CreateDirectory(Job);
        if (state != null) File.WriteAllText(State, state);
        File.WriteAllText(Path.Combine(Job, "rollback.tsv"), "keep this");
        Assert.False(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe"], out var confirmation, out var error));
        Assert.Null(confirmation);
        Assert.Contains("Updater.exe", error);
        Assert.Equal("keep this", File.ReadAllText(Path.Combine(Job, "rollback.tsv")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("incomplete")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public void DamagedOrForeignMarkerDoesNotAuthorizeStartup(string bad)
    {
        Directory.CreateDirectory(Job);
        File.WriteAllText(Marker, bad);
        File.WriteAllText(State, "starting");
        Assert.False(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe", "--update-confirm", _token], out _, out _));
        Assert.Equal(bad, File.ReadAllText(Marker));
    }

    [Fact]
    public void OrphanedChecksumAlsoBlocksAnUnconfirmedStartup()
    {
        Directory.CreateDirectory(Job);
        File.WriteAllText(Path.Combine(Job, "rollback.sha256"), new string('a', 64));
        Assert.False(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe"], out _, out _));
        Assert.Throws<IOException>(() => UpdateRecovery.EnsureIdle(_install));
    }

    [Fact]
    public void ConfirmationRequiresMatchingMarkerPhaseAndAnActualWaitingUpdater()
    {
        Directory.CreateDirectory(Job);
        File.WriteAllText(Marker, _token);
        File.WriteAllText(State, "starting");
        string[] args = ["sc助手.exe", "--update-confirm", _token];
        Assert.False(UpdateInstaller.TryBeginStartup(_install, args, out _, out _));
        using var waiter = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\LOLGameAssistant.Update.Confirm." + _token);
        Assert.False(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe"], out _, out _));
        Assert.False(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe", "--update-confirm"], out _, out _));
        Assert.False(UpdateInstaller.TryBeginStartup(_install, ["sc助手.exe", "--update-rollback"], out _, out _));
        File.WriteAllText(State, "applying");
        Assert.False(UpdateInstaller.TryBeginStartup(_install, args, out _, out _));
        File.WriteAllText(State, "starting");
        string other = Directory.CreateDirectory(Path.Combine(Root, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(other, "state.txt"), "recovery_failed");
        Assert.False(UpdateInstaller.TryBeginStartup(_install, args, out _, out _));
        File.WriteAllText(Path.Combine(other, "state.txt"), "rolledback");
        Assert.True(UpdateInstaller.TryBeginStartup(_install, args, out var confirmation, out var error), error);
        using (confirmation)
        {
            Assert.NotNull(confirmation);
            Assert.False(waiter.WaitOne(0));
            confirmation.Set();
            Assert.True(waiter.WaitOne(1000));
        }
    }

    [Fact]
    public void DirectoryLockDoesNotBlockUnrelatedInstallationsOrRemainActiveAfterDisposal()
    {
        Directory.CreateDirectory(Job);
        var other = Directory.CreateDirectory(Path.Combine(_install, "便携版", ".update")).FullName;
        using (UpdateRecovery.Lock(Root))
        {
            Assert.True(UpdateRecovery.IsLocked(_install));
            Assert.ThrowsAny<IOException>(() => UpdateRecovery.Lock(Root));
            using var independent = UpdateRecovery.Lock(other);
        }
        Assert.False(UpdateRecovery.IsLocked(_install));
        using var reopened = UpdateRecovery.Lock(Root);
    }

    [Fact]
    public async Task ForeignInstallJobIsRejectedBeforeItCanPublishAMarker()
    {
        Directory.CreateDirectory(Job);
        var foreign = new PreparedUpdate(Job, Path.Combine(Job, "job.ini"), _token, "99.1.1");
        await Assert.ThrowsAsync<IOException>(() => UpdateInstaller.LaunchAsync(foreign));
        Assert.False(File.Exists(Marker));
        Assert.False(UpdateInstaller.IsHandingOff);
    }

    [Fact]
    public async Task IncompleteRequestsDoNotDisableSingleInstanceListeningOrReplaceDuringRecovery()
    {
        string pipe = "sc-startup-test-" + _token;
        using var received = new SemaphoreSlim(0);
        using var owner = SingleInstanceCoordinator.StartOrReplace(pipe, () => received.Release(), false);
        Assert.NotNull(owner);
        using var duplicate = SingleInstanceCoordinator.StartOrReplace(pipe, () => { }, false);
        Assert.Null(duplicate);
        Assert.Equal(0, received.CurrentCount);
        async Task<NamedPipeClientStream> Open()
        {
            var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(5000);
            return client;
        }
        using (await Open()) { } // connected, then EOF
        using (var invalid = await Open()) invalid.WriteByte(0);
        using var stalled = await Open(); // no data; server must time out and rearm
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var client = await Open();
            client.WriteByte(1);
            Assert.True(await received.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        Assert.Equal(0, received.CurrentCount);
    }
}
