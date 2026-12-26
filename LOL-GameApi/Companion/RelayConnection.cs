using LOL.Companion;
using Microsoft.AspNetCore.SignalR;
using System.Threading.Channels;

namespace LOL_GameApi.Companion;

internal sealed record Invitation(string Code, DateTimeOffset Expires);
internal sealed record PendingPair(string Id, RelayConnection Desktop, RelayConnection Mobile, DateTimeOffset Expires);

internal sealed class RelayConnection(string id, string ip, Action abort, DateTimeOffset deadline)
{
    public string Id { get; } = id;
    public string Ip { get; } = ip;
    public Action Abort { get; } = abort;
    public DateTimeOffset Deadline { get; set; } = deadline;
    public string? Key { get; set; }
    public string Name { get; set; } = "";
    public bool Desktop { get; set; }
    public bool Retired { get; set; }
    public Binding? Binding { get; set; }
    public Invitation? Invitation { get; set; }
    public PendingPair? Request { get; set; }
    public DateTimeOffset NextPublish { get; set; }
    public DateTimeOffset NextCode { get; set; }
    public int LoginAttempts { get; set; }
    public CompanionControls? Controls { get; set; }
    public DateTimeOffset ControlsUntil { get; set; }
    public DateTimeOffset NextReport { get; set; }
    public string? UsedTicket { get; set; }
    public Queue<string> RecentRequests { get; } = [];
    public volatile ControlCommand? Pending;
    public DateTimeOffset PendingUntil { get; set; }
    public string? LastPhase { get; set; }
    public DateTimeOffset SnapshotUntil { get; set; }
    public string? PeerKey => Desktop ? Binding?.Mobile : Binding?.Desktop;

    // 同一连接的确认、状态、快照必须有序送达。慢消费者只断开自身，不阻塞全局状态锁。
    private readonly Channel<(string Method, object?[] Args)> _output =
        Channel.CreateBounded<(string, object?[])>(new BoundedChannelOptions(16) { SingleReader = true });

    public void Send(string method, params object?[] args)
    {
        if (!_output.Writer.TryWrite((method, args))) Abort();
    }

    public void Complete() => _output.Writer.TryComplete();

    public async Task DeliverAsync(ISingleClientProxy client, ILogger logger, CancellationToken stopping)
    {
        try
        {
            await foreach (var message in _output.Reader.ReadAllAsync(stopping))
            {
                if (message.Method == "ExecuteControl" && !ReferenceEquals(message.Args[0], Pending)) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                await client.SendCoreAsync(message.Method, message.Args, timeout.Token);
            }
        }
        catch (OperationCanceledException) { Abort(); }
        catch (Exception ex)
        {
            logger.LogWarning("手机伴侣推送中断 ({Type})", ex.GetType().Name);
            Abort();
        }
    }
}
