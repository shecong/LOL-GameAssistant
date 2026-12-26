using LOL.Companion;
using Microsoft.AspNetCore.SignalR;

namespace LOL_GameApi.Companion;

// WebSocket 只负责传输。每个方法都在 Relay 内检查当前连接的身份和角色。
// 不接受房间号、对端设备 ID、公开频道凭据或任意消息转发。
internal sealed class CompanionHub(CompanionRelay relay) : Hub
{
    public override Task OnConnectedAsync()
    {
        var context = Context;
        var ip = context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!relay.Connect(context.ConnectionId, ip, context.Abort)) context.Abort();
        return Task.CompletedTask;
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        relay.Disconnect(Context.ConnectionId);
        return Task.CompletedTask;
    }

    public bool HelloDesktop(string token, string name) => relay.Hello(Context.ConnectionId, token, name);
    public bool HelloMobile(string token) => relay.Hello(Context.ConnectionId, token, null, mobile: true);
    public PairCode CreateCode() => relay.CreateCode(Context.ConnectionId);
    public bool RequestPair(string code, string name) => relay.RequestPair(Context.ConnectionId, code, name);
    public bool Decide(string requestId, bool approve) => relay.Decide(Context.ConnectionId, requestId, approve);
    public bool CancelPair() => relay.CancelPair(Context.ConnectionId);
    public bool Unbind() => relay.Unbind(Context.ConnectionId);
    public bool Publish(CompanionSnapshot snapshot) => relay.Publish(Context.ConnectionId, snapshot);
    public bool ReportControls(CompanionControls controls) => relay.ReportControls(Context.ConnectionId, controls);
    public bool RunControl(ControlCommand command) => relay.RunControl(Context.ConnectionId, command);
    public bool CompleteControl(ControlResult result) => relay.CompleteControl(Context.ConnectionId, result);
}
