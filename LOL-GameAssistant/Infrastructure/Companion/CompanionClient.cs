using LOL.Companion;
using LOL_GameAssistant.Helper;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using System.Net.WebSockets;

namespace LOL_GameAssistant.Infrastructure.Companion;

// 只有收到 PeerChanged 后才允许操作。界面只读取状态，不接触桌面令牌。
internal sealed record CompanionStatus(string Message, PeerState? Peer = null, string Code = "",
    PairRequest? Request = null, long Deadline = 0, DateTime? LastSent = null,
    bool MatchAllowed = false, bool SkinAllowed = false, string Operation = "", bool ControlsUnavailable = false,
    bool IndependentScan = false, string ScanNotice = "")
{
    internal int Remaining => (int)Math.Max(0, (Deadline - Environment.TickCount64 + 999) / 1000);
}

/// <summary>与应用同生命周期的出站连接。配对以服务端为准，退出管理窗口不会切断已绑定手机。</summary>
internal sealed partial class CompanionClient(CompanionSnapshotReader snapshots, CompanionMatchController matches,
    Func<CancellationToken, Task<(string Active, string Context, ControlAction[] Actions, SkinStatus[] Statuses)>> readSkins,
    Func<ControlCommand, string, CancellationToken, Task<ControlResult>> applySkin) : IDisposable
{
    private static readonly HttpMessageInvoker Transport = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });
    private readonly object _gate = new();
    private readonly SemaphoreSlim _publishSignal = new(0, 1);
    private CompanionSettings _settings = CompanionSettings.Load();
    private CancellationTokenSource? _lifetime;
    private HubConnection? _hub;
    private CompanionStatus _state = new("同步已关闭");
    internal CompanionStatus Status { get { lock (_gate) return _state; } }
    internal string Server => _settings.ServerUrl;
    internal bool Enabled => _settings.Enabled;
    internal bool WouldReplaceIdentity(string server) =>
        !string.IsNullOrEmpty(_settings.ProtectedIdentity) && CompanionSettings.Validate(server) != _settings.ServerUrl;

    internal void Start()
    {
        if (!Enabled || _lifetime != null) return;
        string token = _settings.ReadToken();
        try
        {
            if (token.Length == 0 || CompanionSettings.Validate(Server) != Server)
                throw new ArgumentException();
        }
        catch (ArgumentException)
        {
            lock (_gate) _state = new("本机设备凭据或地址已失效。请关闭同步，核对地址后重新启用。");
            return;
        }
        string server = Server;
        var lifetime = new CancellationTokenSource();
        lock (_gate)
        {
            _lifetime = lifetime;
            _state = new("正在连接服务器…");
        }
        _ = Task.Run(() => RunAsync(lifetime, server, token));
    }

    internal void Enable(string server)
    {
        if (Enabled) return;
        CompanionSettings next = _settings.Enable(server);
        next.Save();
        _settings = next;
        Start();
    }

    internal void Disable()
    {
        Stop();
        var next = _settings with { Enabled = false };
        next.Save();
        _settings = next;
    }

    private void Stop()
    {
        lock (_gate)
        {
            ResetScanLocked();
            ResetControlsLocked();
            _hub = null;
            _state = new("同步已关闭，已绑定的设备可在重新启用后继续使用。");
            _lifetime?.Cancel();
            _lifetime = null;
        }
    }

    public void Dispose() => Stop();

    private void RefreshSoonLocked()
    {
        if (_publishSignal.CurrentCount == 0) _publishSignal.Release();
    }

    private static HubConnection ConnectTo(string server)
    {
        var connection = new HubConnectionBuilder().WithUrl(server + CompanionProtocol.HubPath, options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.WebSocketFactory = async (context, token) =>
            {
                var socket = new TrafficWebSocket(NetworkModule.Companion, new ClientWebSocket());
                try { await socket.ConnectAsync(context.Uri, token, Transport).ConfigureAwait(false); return socket; }
                catch { socket.Dispose(); throw; }
            };
        }).Build();
        connection.ServerTimeout = TimeSpan.FromSeconds(45);
        return connection;
    }

    private void Observe(HubConnection connection, CancellationTokenSource lifetime)
    {
        void Change(CompanionStatus next)
        {
            lock (_gate)
            {
                if (_hub != connection) return;
                ResetScanLocked();
                ResetControlsLocked();
                // 暂时离线只清除当前票据。只有相同的配对才能恢复本机已保存的权限。
                _state = next.Peer == null ? next : RestorePermissionsLocked(next);
                if (_state.Peer?.Online == true) RefreshSoonLocked();
            }
        }
        connection.On<PeerState>("PeerChanged", peer =>
            Change(new(!peer.Bound ? "已连接服务器，等待配对" : peer.Online ? "手机在线" : "手机离线", peer)));
        connection.On<PairRequest>("PairPending", request =>
            Change(new("收到手机申请，请核对两端数字", new(false, false, ""), Request: request,
                Deadline: Environment.TickCount64 + request.ExpiresIn * 1000L)));
        connection.On<string>("PairClosed", reason => Change(new(reason, new(false, false, ""))));
        connection.On<ControlCommand>("ExecuteControl", command =>
        {
            // 不在 SignalR 回调内等待客户端或界面，断线和撤权仍须立即生效。
            _ = HandleControlAsync(connection, command);
        });
        connection.Closed += _ =>
        {
            Change(new("连接已断开，等待重连。"));
            return Task.CompletedTask;
        };
        connection.On("Replaced", () =>
        {
            lock (_gate)
            {
                if (_hub != connection) return;
                ResetScanLocked();
                ResetControlsLocked();
                _hub = null;
                _state = new("此电脑已在另一个实例连接。需恢复时，请关闭同步后再启用。");
                lifetime.Cancel();
            }
        });
    }

    private async Task RunAsync(CancellationTokenSource owner, string server, string identity)
    {
        var token = owner.Token;
        int retry = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                bool allowed = NetworkTrafficService.Shared.IsEnabled(NetworkModule.Companion);
                if (allowed)
                {
                    try
                    {
                        await using var hub = ConnectTo(server);
                        Observe(hub, owner);
                        lock (_gate)
                        {
                            if (_lifetime != owner) return;
                            _hub = hub;
                            _state = new("正在连接服务器…");
                        }
                        using (var registration = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            registration.CancelAfter(TimeSpan.FromSeconds(15));
                            await hub.StartAsync(registration.Token);
                            if (!await hub.InvokeAsync<bool>("HelloDesktop", identity, "我的游戏电脑", registration.Token))
                                throw new InvalidOperationException();
                        }
                        retry = 0;
                        while (hub.State == HubConnectionState.Connected && !token.IsCancellationRequested)
                        {
                            if (Status.Peer is { Bound: true, Online: true } peer)
                                await PublishAsync(hub, peer, token);
                            // 授权或操作完成时尽快发送新菜单，并遵守中转的快照频率限制。
                            if (await _publishSignal.WaitAsync(TimeSpan.FromSeconds(2), token))
                                await Task.Delay(TimeSpan.FromMilliseconds(520), token);
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception)
                    {
                        // 网络或远端错误可能包含服务端返回值，不回显或写入诊断日志。
                    }
                }
                int delay = allowed ? Math.Min(30, 1 << Math.Min(++retry, 5)) : 2;
                lock (_gate)
                {
                    if (_lifetime != owner || token.IsCancellationRequested) return;
                    ResetScanLocked();
                    ResetControlsLocked();
                    _hub = null;
                    _state = new(allowed ? $"连接中断，{delay} 秒后重试。请核对服务器地址、证书和中转服务。"
                        : "手机伴侣联网权限已关闭，可在「日志 → 流量监控」中恢复。");
                }
                await Task.Delay(TimeSpan.FromSeconds(delay), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                if (_lifetime == owner) { _lifetime = null; _hub = null; }
                owner.Dispose();
            }
        }
    }

    private async Task PublishAsync(HubConnection hub, PeerState destination, CancellationToken token)
    {
        var snapshot = await snapshots.ReadAsync(token);
        lock (_gate)
        {
            if (_hub != hub || !ReferenceEquals(_state.Peer, destination)) return;
            if (_state.IndependentScan) snapshot = WithIndependentScanLocked(snapshot, token);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        if (await hub.InvokeAsync<bool>("Publish", snapshot, deadline.Token))
        {
            lock (_gate)
            {
                if (_hub == hub && ReferenceEquals(_state.Peer, destination))
                    _state = _state with { LastSent = DateTime.Now };
            }
            try
            {
                using var report = CancellationTokenSource.CreateLinkedTokenSource(token);
                report.CancelAfter(TimeSpan.FromSeconds(5));
                await ReportControlsAsync(hub, destination, report.Token);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // 控件采样、超时或协议不兼容均不影响实时记分板。
                lock (_gate)
                {
                    if (_hub == hub && ReferenceEquals(_state.Peer, destination)) ReportFailedLocked();
                }
            }
        }
    }

    internal Task CreateCodeAsync() => ExecuteAsync(async (hub, token) =>
    {
        var code = await hub.InvokeAsync<PairCode>("CreateCode", token);
        lock (_gate)
        {
            if (_hub == hub && _state is { Peer.Bound: false, Request: null })
                _state = _state with { Code = code.Code, Deadline = Environment.TickCount64 + code.ExpiresIn * 1000L,
                    Message = "请在手机端输入下方配对码" };
        }
        return true;
    });

    internal Task DecideAsync(string requestId, bool approve, bool allowMatch, bool allowSkin)
    {
        lock (_gate)
        {
            if (_state.Request?.RequestId != requestId || _state.Remaining <= 0)
                throw new InvalidOperationException("配对申请已变化，请重新核对。");
            // 先按本次申请保存意向，只有服务器随后返回相同的已绑定 ID 时才激活。
            // 这样即使批准瞬间网络中断，重连后也不需要重做授权。
            if (approve) SavePermissionsLocked(requestId, allowMatch, allowSkin);
            return ExecuteAsync((hub, token) => hub.InvokeAsync<bool>("Decide", requestId, approve, token));
        }
    }
    internal Task CancelPairAsync() => ExecuteAsync((hub, token) => hub.InvokeAsync<bool>("CancelPair", token));
    internal Task UnbindAsync(PeerState displayed)
    {
        // 先在本机收回控制权，避免等待解绑回执时继续执行手机请求。
        lock (_gate)
        {
            if (!ReferenceEquals(_state.Peer, displayed) || !displayed.Bound)
                throw new InvalidOperationException("设备状态已变化，请重新确认解绑。");
            ResetScanLocked();
            ResetControlsLocked();
            _state = _state with { MatchAllowed = false, SkinAllowed = false, Operation = "" };
            _lastReceipt = null;
            ForgetPermissionsLocked();
            return ExecuteAsync((hub, token) => hub.InvokeAsync<bool>("Unbind", token));
        }
    }

    private async Task ExecuteAsync(Func<HubConnection, CancellationToken, Task<bool>> invoke)
    {
        HubConnection hub;
        CancellationToken cancellation;
        lock (_gate)
        {
            if (_lifetime == null || _hub == null || _state.Peer == null)
                throw new InvalidOperationException("请等待服务器连接。");
            hub = _hub;
            cancellation = _lifetime.Token;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (await invoke(hub, deadline.Token).ConfigureAwait(false)) return;
        }
        catch (Exception) { /* 仅显示本地提示，超时操作由重新同步的服务器状态判定。 */ }
        throw new InvalidOperationException("操作未确认，请检查连接和当前绑定状态。");
    }
}
