using LOL_GameApi.Lounge;

namespace LOL_GameApi.Admin;

internal sealed record OnlineBreakdown(string Label, int Count);
internal sealed record OnlineMember(bool Identified, string Region, string Version, string Status, DateTimeOffset LastSeen);
internal sealed record LoungeOnlineSnapshot(DateTimeOffset At, int OnlineInstalls, int IdentifiedPlayers, int AnonymousInstalls,
    int Connections, int Capacity, long Disconnects, long PresenceTimeouts, OnlineBreakdown[] Versions,
    OnlineBreakdown[] Regions, OnlineMember[] Members);
internal sealed record EngagementCounts(long Messages, long SenderInstalls, long Recruitments);
internal sealed record LoungeEngagement(DateTimeOffset At, int RetentionDays, bool PartialSevenDays,
    EngagementCounts Today, EngagementCounts SevenDays);
internal sealed record OnlinePoint(DateTimeOffset At, int Installs, int Players);
internal sealed record ConnectionEvents(DateTimeOffset Since, long Disconnects, long PresenceTimeouts);

internal sealed class AdminMetrics(LoungeRoom room, TimeProvider clock) : BackgroundService
{
    private readonly object _gate = new();
    private readonly Queue<Sample> _samples = new();
    private readonly DateTimeOffset _startedAt = clock.GetUtcNow();
    private readonly SemaphoreSlim _engagementGate = new(1, 1);
    private LoungeEngagement? _engagement;
    private sealed record Sample(OnlinePoint Point, long Disconnects, long Timeouts);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            var online = room.ReadOnlineSnapshot();
            lock (_gate)
            {
                _samples.Enqueue(new(new(online.At, online.OnlineInstalls, online.IdentifiedPlayers),
                    online.Disconnects, online.PresenceTimeouts));
                while (_samples.Count > 61) _samples.Dequeue();
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public (DateTimeOffset StartedAt, OnlinePoint[] Points, ConnectionEvents Events) ReadRecent(LoungeOnlineSnapshot online)
    {
        lock (_gate)
        {
            var points = _samples.Where(s => s.Point.At >= online.At.AddHours(-1) && s.Point.At <= online.At)
                .Select(s => s.Point).ToArray();
            // Choose the first minute sample inside the window rather than claim exact event timestamps.
            var baseline = _samples.FirstOrDefault(s => s.Point.At >= online.At.AddMinutes(-15) && s.Point.At <= online.At);
            var events = baseline is null
                ? new ConnectionEvents(_startedAt, online.Disconnects, online.PresenceTimeouts)
                : new ConnectionEvents(baseline.Point.At, Math.Max(0, online.Disconnects - baseline.Disconnects),
                    Math.Max(0, online.PresenceTimeouts - baseline.Timeouts));
            return (_startedAt, points, events);
        }
    }

    public async Task<LoungeEngagement> ReadEngagementAsync(LoungeStore store, CancellationToken token)
    {
        await _engagementGate.WaitAsync(token);
        try
        {
            var now = clock.GetUtcNow();
            if (_engagement is {} previous && now >= previous.At && now - previous.At < TimeSpan.FromMinutes(1) &&
                now.ToOffset(TimeSpan.FromHours(8)).Date == previous.At.ToOffset(TimeSpan.FromHours(8)).Date)
                return previous;
            return _engagement = await store.ReadEngagementAsync(now, token);
        }
        finally { _engagementGate.Release(); }
    }
}
