namespace LOL.Companion;

public static class CompanionProtocol
{
    public const string HubPath = "/hubs/companion";
}

public sealed record PairCode(string Code, int ExpiresIn);
public sealed record PairRequest(string RequestId, string VerifyCode, string Name, int ExpiresIn);
// BindingId 标识一次已核准的配对，只有电脑接收。断线后仍可匹配，解绑重配会换新。
public sealed record PeerState(bool Bound, bool Online, string Name, string BindingId = "");

// 只读白名单。这里不能直接引用客户端的原始响应、玩家凭据或可识别账号的字段。
public sealed record CompanionPlayer(bool Ally, bool Self, string Champion, string Position,
    int? Level, int? Kills, int? Deaths, int? Assists, int? Cs);

public sealed record CompanionSnapshot(bool ClientOnline, string Phase, string Mode, string Champion,
    int? GameSeconds, int? AllyKills, int? EnemyKills, int? Kills, int? Deaths, int? Assists, int? Cs,
    int? Level, int? Gold = null, CompanionPlayer[]? Players = null);

// 手机只提交已展示的操作 ID 和可选项 ID。显示文本与本地参数由电脑决定。
public sealed record ControlOption(string Id, string Name);
public sealed record ControlAction(string Id, string Label, bool Enabled, string Hint, ControlOption[]? Options = null);
public sealed record SkinStatus(string Mode, string Message, string Level = "info");
public sealed record CompanionControls(string Ticket, bool MatchAllowed, bool SkinAllowed,
    string ActiveSkin, ControlAction[] Actions, SkinStatus[]? SkinStatuses = null, ControlResult? LastResult = null,
    string BindingId = "");
public sealed record ControlCommand(string RequestId, string Ticket, string Action, string Option);
public sealed record ControlResult(string RequestId, bool Success, string Message, string Outcome = "");
