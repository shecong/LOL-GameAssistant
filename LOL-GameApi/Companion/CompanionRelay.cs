using LOL.Companion;
using Microsoft.AspNetCore.SignalR;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LOL_GameApi.Companion;

internal sealed partial class CompanionRelay(BindingStore store, CompanionOptions options,
    IHubContext<CompanionHub> hub, TimeProvider clock, IHostApplicationLifetime lifetime,
    ILogger<CompanionRelay> logger) : BackgroundService
{
    private const int CodeSeconds = 120, ReviewSeconds = 60;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, RelayConnection> _connections = [];
    private readonly Dictionary<string, RelayConnection> _online = [];
    private readonly Dictionary<string, RelayConnection> _codes = [];
    private readonly Dictionary<string, (DateTimeOffset End, int Count)> _attempts = [];
    private DateTimeOffset Now => clock.GetUtcNow();

    public bool Connect(string id, string ip, Action abort)
    {
        lock (_gate)
        {
            if (_connections.Count >= options.MaxConnections ||
                _connections.Values.Count(c => c.Ip == ip) >= options.MaxConnectionsPerIp) return false;
            var client = new RelayConnection(id, ip, abort, Now.AddSeconds(20));
            _connections.Add(id, client);
            _ = client.DeliverAsync(hub.Clients.Client(id), logger, lifetime.ApplicationStopping);
            return true;
        }
    }

    public void Disconnect(string id)
    {
        lock (_gate)
        {
            if (!_connections.Remove(id, out var conn)) return;
            conn.Complete();
            if (conn.Retired) return;
            ResetControls(conn);
            if (conn.Key is not null) _online.Remove(conn.Key);
            ClosePair(conn, "对方已断开，配对取消", notifyCaller: false);
            if (Peer(conn) is { } peer) Notify(peer);
        }
    }

    private RelayConnection Get(string id)
    {
        if (!_connections.TryGetValue(id, out var conn) || conn.Retired ||
            (conn.Key is null && conn.Deadline <= Now))
            throw new HubException("连接已失效");
        return conn;
    }

    private RelayConnection? Peer(RelayConnection conn) =>
        conn.PeerKey is { } key && _online.TryGetValue(key, out var peer) && peer.PeerKey == conn.Key &&
        peer.Binding?.Id == conn.Binding?.Id ? peer : null;

    private void Notify(RelayConnection conn)
    {
        var name = conn.Desktop ? conn.Binding?.MobileName : conn.Binding?.DesktopName;
        string bindingId = conn.Desktop ? conn.Binding?.Id ?? "" : "";
        conn.Send("PeerChanged", new PeerState(conn.Binding != null, Peer(conn) != null, name ?? "", bindingId));
    }

    private static bool TextOk(string? value, int max) =>
        value != null && value.Length <= max && !value.Any(char.IsControl);
    private static bool NameOk(string? name) => !string.IsNullOrWhiteSpace(name) && TextOk(name, 32);

    // 设备持有随机 256 位密钥。只把角色隔离后的摘要持久化，不记录原始令牌。
    private static string Key(string token, bool desktop) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes((desktop ? "desktop:" : "mobile:") + token)));

    public bool Hello(string id, string token, string? name, bool mobile = false)
    {
        lock (_gate)
        {
            var conn = Get(id);
            if (conn.Key != null || conn.Request != null || ++conn.LoginAttempts > 3 || token is not { Length: 64 } ||
                !token.All(char.IsAsciiHexDigit) || (!mobile && !NameOk(name))) return false;
            string key = Key(token, !mobile);
            var binding = store.Find(key, !mobile);
            if (mobile && binding == null) return false;
            conn.Key = key;
            conn.Name = mobile ? binding!.MobileName : name!.Trim();
            conn.Desktop = !mobile;
            conn.Binding = binding;

            if (_online.TryGetValue(key, out var old))
            {
                var other = Peer(old);
                ResetControls(old);
                ClosePair(old, "设备已重新连接", notifyCaller: false);
                old.Send("Replaced");
                Retire(old);
                if (other != null) Notify(other);
            }
            _online[key] = conn;
            Notify(conn);
            if (Peer(conn) is { } peer) Notify(peer);
            return true;
        }
    }

    // 先使旧连接失权，再留出送达 Replaced 或解绑通知的短暂窗口。
    private void Retire(RelayConnection conn)
    {
        if (conn.Key != null) _online.Remove(conn.Key);
        conn.Retired = true;
        conn.Deadline = Now.AddSeconds(2);
    }

    public PairCode CreateCode(string id)
    {
        lock (_gate)
        {
            var conn = Get(id);
            if (!conn.Desktop || conn.Binding != null || conn.NextCode > Now)
                throw new HubException("当前无法生成配对码");
            ClosePair(conn, "电脑已更换配对码", notifyCaller: false);
            string code;
            do code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", CultureInfo.InvariantCulture);
            while (!_codes.TryAdd(code, conn));
            conn.Invitation = new(code, Now.AddSeconds(CodeSeconds));
            conn.NextCode = Now.AddSeconds(2);
            return new(code, CodeSeconds);
        }
    }

    private bool AllowAttempt(string ip)
    {
        var (end, count) = _attempts.GetValueOrDefault(ip);
        if (end <= Now) (end, count) = (Now.AddMinutes(1), 0);
        if (count >= 10) return false;
        _attempts[ip] = (end, count + 1);
        return true;
    }

    public bool RequestPair(string id, string code, string name)
    {
        lock (_gate)
        {
            var phone = Get(id);
            if (phone.Key != null || phone.Request != null || !AllowAttempt(phone.Ip) ||
                !NameOk(name) || code is not { Length: 8 } ||
                !_codes.TryGetValue(code, out var pc) || pc.Invitation is not { } invite ||
                invite.Expires <= Now || pc.Binding != null) return false;
            // 验证码只能被一个连接消费。最终授权还必须在同一个桌面连接上明确确认。
            ClearCode(pc);
            phone.Name = name.Trim();
            var review = new PendingPair(Guid.NewGuid().ToString("N"), pc, phone, Now.AddSeconds(ReviewSeconds));
            pc.Request = phone.Request = review;
            phone.Deadline = review.Expires.AddSeconds(5);
            var pending = new PairRequest(review.Id,
                RandomNumberGenerator.GetInt32(10000).ToString("D4", CultureInfo.InvariantCulture),
                phone.Name, ReviewSeconds);
            phone.Send("PairPending", pending with { RequestId = "" });
            pc.Send("PairPending", pending);
            return true;
        }
    }

    public bool Decide(string id, string requestId, bool approve)
    {
        lock (_gate)
        {
            var pc = Get(id);
            if (!pc.Desktop || pc.Request is not { } request || request.Id != requestId ||
                pc.Binding != null || request.Desktop != pc) return false;
            if (request.Expires <= Now)
            {
                ClosePair(pc, "配对申请已过期");
                return false;
            }
            if (!approve) return ClosePair(pc, "电脑已拒绝申请");
            var phone = request.Mobile;
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var binding = new Binding(pc.Key!, Key(token, false), pc.Name, phone.Name, request.Id);
            store.Add(binding);
            pc.Request = phone.Request = null;
            phone.Key = binding.Mobile;
            _online.Add(binding.Mobile, phone);
            pc.Binding = phone.Binding = binding;
            phone.Send("Paired", token);
            Notify(phone);
            Notify(pc);
            return true;
        }
    }

    private void ClearCode(RelayConnection pc)
    {
        if (pc.Invitation != null) _codes.Remove(pc.Invitation.Code);
        pc.Invitation = null;
    }

    private bool ClosePair(RelayConnection conn, string reason, bool notifyCaller = true)
    {
        if (conn.Invitation != null)
        {
            ClearCode(conn);
            if (notifyCaller) conn.Send("PairClosed", reason);
            return true;
        }
        if (conn.Request is not { } request) return false;
        request.Desktop.Request = request.Mobile.Request = null;
        request.Mobile.Deadline = Now.AddSeconds(5);
        if (notifyCaller || conn != request.Mobile) request.Mobile.Send("PairClosed", reason);
        if (notifyCaller || conn != request.Desktop) request.Desktop.Send("PairClosed", reason);
        return true;
    }

    public bool CancelPair(string id)
    {
        lock (_gate) return ClosePair(Get(id), "配对已取消");
    }

    public bool Unbind(string id)
    {
        lock (_gate)
        {
            var conn = Get(id);
            if (conn.Binding is not { } binding) return false;
            store.Remove(binding);
            var other = Peer(conn);
            ResetControls(conn);
            Revoke(conn);
            if (other != null) Revoke(other);
            return true;
        }
    }

    private void Revoke(RelayConnection conn)
    {
        conn.Binding = null;
        Notify(conn);
        if (!conn.Desktop) Retire(conn);
    }

    public bool Publish(string id, CompanionSnapshot snapshot)
    {
        lock (_gate)
        {
            var pc = Get(id);
            if (!pc.Desktop || pc.NextPublish > Now || Peer(pc) is not { } phone || !Valid(snapshot)) return false;
            pc.NextPublish = Now.AddMilliseconds(500);
            if (pc.LastPhase != snapshot.Phase) pc.Controls = null;
            pc.LastPhase = snapshot.Phase;
            pc.SnapshotUntil = Now.AddSeconds(10);
            phone.Send("Snapshot", snapshot);
            return true;
        }
    }

    private static bool NonNegative(int? n) => n is null or >= 0 and <= 10_000_000;
    private static bool Valid(CompanionSnapshot? s) => s != null &&
        s.Phase is "disconnected" or "idle" or "lobby" or "searching" or "ready" or "draft" or "playing" or "results" or "unknown" &&
        TextOk(s.Mode, 48) && TextOk(s.Champion, 48) &&
        NonNegative(s.GameSeconds) && NonNegative(s.AllyKills) && NonNegative(s.EnemyKills) &&
        NonNegative(s.Kills) && NonNegative(s.Deaths) && NonNegative(s.Assists) && NonNegative(s.Cs) &&
        NonNegative(s.Level) && NonNegative(s.Gold) && ValidMayhem(s.Mayhem, s.Phase) &&
        (s.Players == null || (s.Players.Length <= 16 && s.Players.All(p => p != null && TextOk(p.Champion, 48) &&
            TextOk(p.Position, 16) && NonNegative(p.Level) && NonNegative(p.Kills) &&
            NonNegative(p.Deaths) && NonNegative(p.Assists) && NonNegative(p.Cs) &&
            (p.ItemIds == null || (s.Mayhem != null && s.Phase == "playing" && ValidIds(p.ItemIds, 8))))));

    private static bool ValidIds(int[]? ids, int limit, int min = 1) =>
        ids != null && ids.Length <= limit && ids.All(id => id >= min && id <= 10_000_000);

    private static bool ValidItem(CompanionItem? item) => item != null &&
        item.Id is > 0 and <= 10_000_000 && item.Count is > 0 and <= 999 && TextOk(item.Name, 48);

    private static bool ValidMayhem(CompanionMayhem? data, string phase)
    {
        if (data == null) return true;
        if (phase is not ("draft" or "playing") || data.MatchKey is not { Length: 32 } ||
            !data.MatchKey.All(char.IsAsciiHexDigitLower) || !NonNegative(data.ChampionId) ||
            !NonNegative(data.RespawnSeconds)) return false;
        if (data.Offer is { } offer &&
            (phase != "playing" || offer.RemainingSeconds is < 1 or > 15 ||
             !CompanionOffer.ValidCards(offer.Cards))) return false;
        return (data.Items == null || (data.Items.Length <= 8 && data.Items.All(ValidItem))) &&
            data.Shop is { Length: <= 36 } && data.Shop.All(ValidItem) &&
            ValidIds(data.AugmentIds, 64, 1000) &&
            data.Routes is { Length: <= 6 } && data.Routes.All(route => route != null &&
                ValidIds(route.Starter, 5) && ValidIds(route.Core, 3) && ValidIds(route.Optional, 6));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            List<Action> abort = [];
            lock (_gate)
            {
                var now = Now;
                foreach (var conn in _connections.Values)
                {
                    if (conn.Invitation?.Expires <= now) ClosePair(conn, "配对码已过期");
                    if (conn.Request?.Expires <= now) ClosePair(conn, "配对申请已过期");
                    if (conn.Pending != null && conn.PendingUntil <= now) FinishTimeout(conn);
                    if ((conn.Retired || conn.Key == null) && conn.Deadline <= now) abort.Add(conn.Abort);
                }
                foreach (var (ip, value) in _attempts)
                    if (value.End <= now) _attempts.Remove(ip);
            }
            foreach (var close in abort) close();
        }
    }
}
