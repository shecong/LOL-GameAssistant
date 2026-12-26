using LOL.Companion;

namespace LOL_GameApi.Companion;

// 电脑按绑定保存授权。中转只使用当前连接、当前绑定和最新的操作票据。
internal sealed partial class CompanionRelay
{
    private static bool OpaqueId(string? id, int max) => !string.IsNullOrEmpty(id) &&
        id.Length <= max && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool Supported(string? action)
    {
        if (action is "match.start" or "match.cancel" or "match.accept" or "match.decline") return true;
        if (action is not { Length: > 2 and <= 24 }) return false;
        int dot = action.IndexOf('.');
        return dot > 0 && action[..dot] is "in" or "file" or "foreign" &&
            action[(dot + 1)..] is "enable" or "disable" or "apply" or "confirm" or "refresh" or "restore" or
                "stop" or "open" or "next" or "previous";
    }

    private static bool ValidResult(ControlResult? result) =>
        result != null && OpaqueId(result.RequestId, 40) && TextOk(result.Message, 128) &&
        result.Outcome is "" or "done" or "selected" or "prepared" or "applied" or "blocked" or "failed" or "unknown";

    private static bool ValidControls(CompanionControls controls)
    {
        if (controls.Ticket is not { Length: 32 } || !controls.Ticket.All(char.IsAsciiHexDigit) ||
            controls.ActiveSkin is not ("off" or "in" or "file" or "foreign") ||
            controls.Actions is not { Length: <= 28 } || controls.SkinStatuses is { Length: > 3 } ||
            (controls.LastResult != null && !ValidResult(controls.LastResult))) return false;
        if (controls.SkinStatuses != null)
        {
            HashSet<string> modes = [];
            foreach (var status in controls.SkinStatuses)
                if (status == null || status.Mode is not ("in" or "file" or "foreign") ||
                    !modes.Add(status.Mode) || !TextOk(status.Message, 128) ||
                    status.Level is not ("info" or "warning" or "success" or "error")) return false;
        }
        HashSet<string> ids = [];
        int count = 0;
        foreach (var action in controls.Actions)
        {
            if (action == null || !Supported(action.Id) || !ids.Add(action.Id) ||
                !TextOk(action.Label, 24) || !TextOk(action.Hint, 96)) return false;
            if (action.Options == null) continue;
            count += action.Options.Length;
            if (count > 48) return false;
            HashSet<string> options = [];
            foreach (var item in action.Options)
                if (item == null || !OpaqueId(item.Id, 32) || !options.Add(item.Id) || !TextOk(item.Name, 32))
                    return false;
        }
        return true;
    }

    private void ResetControls(RelayConnection conn)
    {
        var pc = conn.Desktop ? conn : Peer(conn);
        if (pc == null) return;
        pc.Pending = null;
        pc.Controls = null;
        pc.LastPhase = null;
        pc.SnapshotUntil = DateTimeOffset.MinValue;
        pc.NextReport = pc.NextPublish = DateTimeOffset.MinValue;
        // 本次桌面连接的 RecentRequests 不清空，防止重新配对后旧回执撞上重复编号。
    }

    public bool ReportControls(string id, CompanionControls controls)
    {
        lock (_gate)
        {
            var pc = Get(id);
            if (!pc.Desktop || pc.NextReport > Now || Peer(pc) is not { } phone ||
                pc.Binding == null || controls == null || controls.BindingId != pc.Binding.Id) return false;
            pc.NextReport = Now.AddMilliseconds(250);
            if (!ValidControls(controls))
            {
                pc.Controls = null;
                return false;
            }
            // 中转只保留操作校验所需的字段。提示与回执随当前消息下发，绑定标识仅供电脑核对。
            pc.Controls = controls with { SkinStatuses = null, LastResult = null, BindingId = "" };
            pc.ControlsUntil = Now.AddSeconds(10);
            phone.Send("Controls", controls with
            {
                BindingId = "",
                SkinStatuses = controls.SkinAllowed ? controls.SkinStatuses : null,
                LastResult = controls.MatchAllowed || controls.SkinAllowed ? controls.LastResult : null
            });
            return true;
        }
    }

    private static bool PhaseAllows(string action, string? phase) => action switch
    {
        "match.start" => phase == "lobby",
        "match.cancel" => phase == "searching",
        "match.accept" or "match.decline" => phase == "ready",
        _ => !action.StartsWith("match.", StringComparison.Ordinal)
    };

    public bool RunControl(string id, ControlCommand command)
    {
        lock (_gate)
        {
            var phone = Get(id);
            if (phone.Desktop || phone.Binding == null || command == null || !OpaqueId(command.RequestId, 40))
                return false;
            bool Blocked(string reason)
            {
                phone.Send("ControlFinished", new ControlResult(command.RequestId, false, reason, "blocked"));
                return false;
            }
            if (Peer(phone) is not { Desktop: true } pc) return Blocked("电脑已离线，请等待重新连接。");
            if (pc.Pending != null) return Blocked("电脑仍在处理上一条操作，请等待回执。");
            if (pc.RecentRequests.Contains(command.RequestId) || command.Ticket == pc.UsedTicket)
                return Blocked("该请求已提交，请核对电脑状态，勿重复操作。");
            if (pc.SnapshotUntil <= Now || pc.ControlsUntil <= Now || pc.Controls is not { } controls)
                return Blocked("电脑状态已过期，请等待最新信息。");
            if (command.Ticket != controls.Ticket) return Blocked("电脑状态已变化，请根据最新提示重新选择。");

            var action = controls.Actions.FirstOrDefault(a => a.Id == command.Action);
            if (action == null) return Blocked("电脑当前未提供此操作，请刷新后重试。");
            bool match = action.Id.StartsWith("match.", StringComparison.Ordinal);
            if (match ? !controls.MatchAllowed : !controls.SkinAllowed)
                return Blocked(match ? "本设备未获对局控制授权。" : "本设备未获换肤控制授权。");
            if (!PhaseAllows(action.Id, pc.LastPhase)) return Blocked("游戏阶段已变化，请查看当前可用操作。");
            if (!action.Enabled) return Blocked(string.IsNullOrWhiteSpace(action.Hint) ? "当前操作不可用。" : action.Hint);
            if (action.Options is { Length: > 0 } choices
                ? !choices.Any(option => option.Id == command.Option) : command.Option != "")
                return Blocked("所选内容已变化，请从当前列表重新选择。");

            pc.Pending = command;
            pc.PendingUntil = Now.AddSeconds(30);
            pc.UsedTicket = command.Ticket;
            pc.RecentRequests.Enqueue(command.RequestId);
            if (pc.RecentRequests.Count > 64) pc.RecentRequests.Dequeue();
            pc.Send("ExecuteControl", command);
            return true;
        }
    }

    public bool CompleteControl(string id, ControlResult result)
    {
        lock (_gate)
        {
            var pc = Get(id);
            if (!pc.Desktop || pc.Pending is not { } job || result == null || result.RequestId != job.RequestId ||
                !ValidResult(result) || Peer(pc) is not { } phone) return false;
            if (Now >= pc.PendingUntil)
            {
                FinishTimeout(pc);
                return false;
            }
            pc.Pending = null;
            phone.Send("ControlFinished", result);
            return true;
        }
    }

    private void FinishTimeout(RelayConnection pc)
    {
        if (pc.Pending is not { } job) return;
        pc.Pending = null;
        Peer(pc)?.Send("ControlFinished", new ControlResult(job.RequestId, false, "电脑回执超时，操作结果未知，请核对电脑状态。", "unknown"));
    }
}
