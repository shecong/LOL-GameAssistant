using LOL.Lounge;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace LOL_GameApi.Lounge;

public sealed class LoungeRoom(IOptionsMonitor<LoungeOptions> settings, TimeProvider? clock = null,
    ILogger<LoungeRoom>? logger = null)
{
    private sealed record Connection(string Session, string Address, LoungePresence Presence,
        DateTimeOffset Seen, Action Abort, bool Closing = false, bool Reported = false);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, Connection> _connections = [];
    private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _rates = [];
    private readonly Dictionary<string, DateTimeOffset> _announced = [];
    private long _disconnects;
    private long _presenceTimeouts;

    public bool ShouldAnnounceOnline(string connection)
    {
        lock (_gate)
        {
            var value = Get(connection);
            if (!value.ShareActivity || string.IsNullOrWhiteSpace(value.Puuid)) return false;
            string key = LoungeRules.PlayerId(value);
            var now = _clock.GetUtcNow();
            if (_connections.Any(c => c.Key != connection && !c.Value.Closing && c.Value.Seen >= now.AddSeconds(-45) &&
                LoungeRules.PlayerId(c.Value.Presence) == key)) return false;
            if (_announced.TryGetValue(key, out var last) && last > now.AddMinutes(-10)) return false;
            _announced[key] = now;
            foreach (var stale in _announced.Where(p => p.Value < now.AddDays(-1)).Select(p => p.Key).ToArray())
                _announced.Remove(stale);
            return true;
        }
    }

    public void Connect(string connection, string session, string address, Action abort)
    {
        ArgumentNullException.ThrowIfNull(abort);
        lock (_gate)
        {
            if (_connections.Count >= settings.CurrentValue.MaxConnections ||
                _connections.Values.Count(c => c.Session == session) >= 3 ||
                _connections.Values.Count(c => c.Address == address) >= settings.CurrentValue.MaxConnectionsPerIp)
                throw new HubException("聊天室连接数已达上限，请稍后重试。");
            _connections[connection] = new(session, address, new("", "未登录玩家", "", "未知大区", "未登录 LOL"), _clock.GetUtcNow(), abort);
        }
    }

    public bool Update(string connection, LoungePresence value)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection, out var old) || old.Closing) throw new HubException("请重新连接聊天室。");
            value = new(LoungeRules.Clean(value.Puuid, 128), LoungeRules.Clean(value.Name, 80),
                LoungeRules.Clean(value.Platform, 40), LoungeRules.Clean(value.Region, 40),
                LoungeRules.Clean(value.Status, 30), value.ShareActivity, LoungeRules.Clean(value.Rank, 80), LoungeRules.Clean(value.AppVersion, 32),
                value.ShareActivity ? LoungeRules.Clean(value.GameMode, LoungeRules.MaxGameModeLength).Trim() : "");
            if (string.IsNullOrWhiteSpace(value.Name)) value = value with { Name = "未登录玩家" };
            if (!value.ShareActivity) value = value with { Status = "活动已隐藏" };
            _connections[connection] = old with { Presence = value, Seen = _clock.GetUtcNow(), Reported = true };
            return old.Presence != value;
        }
    }

    public LoungePresence Get(string connection, bool allowStale = false)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection, out var entry) || entry.Closing || (!allowStale && entry.Seen < _clock.GetUtcNow().AddSeconds(-45)))
                throw new HubException("状态已过期，请等待重新同步。");
            return entry.Presence;
        }
    }

    public LoungeMember[] Members()
    {
        lock (_gate)
        {
            return _connections.Values.Where(c => !c.Closing && c.Seen >= _clock.GetUtcNow().AddSeconds(-45))
                .GroupBy(c => string.IsNullOrEmpty(c.Presence.Puuid) ? c.Session : LoungeRules.PlayerId(c.Presence))
                .Select(g =>
                {
                    var latest = g.OrderByDescending(c => c.Seen).First().Presence;
                    return new LoungeMember(g.Key, latest.Name, latest.Region, latest.Status, latest.Rank, latest.AppVersion, latest.GameMode);
                }).OrderBy(m => m.Name, StringComparer.Ordinal).ToArray();
        }
    }

    public void Remove(string connection)
    {
        lock (_gate)
        {
            if (!_connections.Remove(connection, out var entry) || entry.Closing) return;
            if (entry.Seen < _clock.GetUtcNow().AddSeconds(-45)) _presenceTimeouts++;
            else _disconnects++;
        }
    }

    internal (int Installs, int Players) ReadPublicOnlineCounts()
    {
        Connection[] active;
        lock (_gate)
            active = ActiveHeartbeats(_clock.GetUtcNow());

        return (active.Select(c => c.Session).Distinct().Count(),
            active.Where(c => !string.IsNullOrWhiteSpace(c.Presence.Puuid))
                .Select(c => LoungeRules.PlayerId(c.Presence)).Distinct().Count());
    }

    // Only called under _gate. Both views use the same heartbeat eligibility rules.
    private Connection[] ActiveHeartbeats(DateTimeOffset now) => _connections.Values
        .Where(c => c.Reported && !c.Closing && c.Seen >= now.AddSeconds(-45)).ToArray();

    internal Admin.LoungeOnlineSnapshot ReadOnlineSnapshot()
    {
        Connection[] active;
        DateTimeOffset now;
        int connections, capacity;
        long disconnects, presenceTimeouts;
        lock (_gate)
        {
            now = _clock.GetUtcNow();
            active = ActiveHeartbeats(now);
            connections = _connections.Count;
            capacity = settings.CurrentValue.MaxConnections;
            disconnects = _disconnects;
            presenceTimeouts = _presenceTimeouts;
        }

        var installs = active.GroupBy(c => c.Session).ToArray();
        var anonymous = installs.Where(g => g.All(c => string.IsNullOrWhiteSpace(c.Presence.Puuid)))
            .Select(g => g.MaxBy(c => c.Seen)!).ToArray();
        var players = active.Where(c => !string.IsNullOrWhiteSpace(c.Presence.Puuid))
            .GroupBy(c => LoungeRules.PlayerId(c.Presence)).Select(g => g.MaxBy(c => c.Seen)!).ToArray();
        var versions = installs.Select(g => g.MaxBy(c => c.Seen)!.Presence.AppVersion)
            .GroupBy(Normalize).Select(g => new Admin.OnlineBreakdown(g.Key, g.Count()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Label, StringComparer.Ordinal).ToArray();
        var regions = players.GroupBy(c => Normalize(c.Presence.Region))
            .Select(g => new Admin.OnlineBreakdown(g.Key, g.Count()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Label, StringComparer.Ordinal).ToArray();
        var members = players.Select(c => ToRow(c, true)).Concat(anonymous.Select(c => ToRow(c, false)))
            .OrderByDescending(c => c.LastSeen).ToArray();
        return new(now, installs.Length, players.Length, anonymous.Length, connections, capacity,
            disconnects, presenceTimeouts, versions, regions, members);

        static string Normalize(string value) => string.IsNullOrWhiteSpace(value) ? "未知" : value.Trim();
        static Admin.OnlineMember ToRow(Connection entry, bool identified) => new(identified,
            identified ? Normalize(entry.Presence.Region) : "未知", Normalize(entry.Presence.AppVersion),
            identified && entry.Presence.ShareActivity ? Normalize(entry.Presence.Status) :
                identified ? "活动已隐藏" : "未识别账号", entry.Seen);
    }

    public string[] StaleConnections()
    {
        KeyValuePair<string, Connection>[] stale;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            stale = _connections.Where(c => c.Value.Closing || c.Value.Seen < now.AddSeconds(-45)).ToArray();
            foreach (var entry in stale)
            {
                if (!entry.Value.Closing) _presenceTimeouts++;
                _connections[entry.Key] = entry.Value with { Closing = true };
            }
            foreach (var key in _rates.Where(r => r.Value.Start < now.AddMinutes(-5)).Select(r => r.Key).ToArray())
                _rates.Remove(key);
        }
        // Abort outside the lock; OnDisconnectedAsync alone releases the transport's quota.
        foreach (var entry in stale)
        {
            try { entry.Value.Abort(); }
            catch (Exception ex) { logger?.LogWarning(ex, "Failed to abort stale lounge connection {Connection}", entry.Key); }
        }
        return stale.Select(entry => entry.Key).ToArray();
    }

    public void Check(string session, string action, int limit, TimeSpan window, bool writing = false)
    {
        lock (_gate)
        {
            if (settings.CurrentValue.BannedSessions.Contains(session)) throw new HubException("此会话已被封禁。");
            if (writing && settings.CurrentValue.MutedSessions.Contains(session)) throw new HubException("此会话已被禁言。");
            string key = session + ":" + action;
            var now = _clock.GetUtcNow();
            var current = _rates.GetValueOrDefault(key);
            if (now - current.Start >= window) current = (now, 0);
            if (current.Count >= limit) throw new HubException("操作过于频繁，请稍后重试。");
            _rates[key] = (current.Start, current.Count + 1);
        }
    }
}

public sealed class LoungePresenceReaper(LoungeRoom room, IHubContext<LoungeHub> hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            if (room.StaleConnections().Length > 0)
                await hub.Clients.All.SendAsync("Members", room.Members(), stoppingToken);
    }
}
