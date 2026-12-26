using LOL.Companion;
using LOL_GameAssistant.Application.Matches;
using Microsoft.AspNetCore.SignalR.Client;
using System.Security.Cryptography;

namespace LOL_GameAssistant.Infrastructure.Companion;

internal sealed partial class CompanionClient
{
    private sealed record Grant(CompanionControls Controls, MatchContext Match, string SkinContext, long Issued);
    private sealed record Receipt(string BindingId, bool IsMatch, ControlResult Result, long Time);
    private readonly Queue<string> _requests = new();
    private Grant? _grant;
    private Receipt? _lastReceipt;
    private long _controlRevision;
    private CancellationTokenSource? _executing;

    // 票据、在途指令和绑定授权分开管理，重连不复用旧指令。
    private void ResetControlsLocked()
    {
        _controlRevision++;
        _grant = null;
        _requests.Clear();
        if (_executing != null) _ = _executing.CancelAsync();
    }

    private void SavePermissionsLocked(string bindingId, bool match, bool skin)
    {
        if (!match && !skin && string.IsNullOrEmpty(_settings.ProtectedGrant)) return;
        try
        {
            var next = _settings.WithGrant(bindingId, match, skin);
            next.Save();
            _settings = next;
        }
        catch (Exception)
        {
            throw new InvalidOperationException("未能保存设备授权，设置未变更。请检查本机存储，必要时先关闭同步或解绑。");
        }
    }

    private void ForgetPermissionsLocked()
    {
        if (string.IsNullOrEmpty(_settings.ProtectedGrant)) return;
        _settings = _settings with { ProtectedGrant = "" };
        // 解绑优先撤销服务端访问。即使本机存储不可写，重新配对也不会复用这个标识。
        try { _settings.Save(); }
        catch (Exception) { /* 已在内存清除，不能阻止服务端撤销。 */ }
    }

    private CompanionStatus RestorePermissionsLocked(CompanionStatus next)
    {
        var peer = next.Peer!;
        if (!peer.Bound)
        {
            _lastReceipt = null;
            ForgetPermissionsLocked();
            return next;
        }
        if (!CompanionSettings.ValidBinding(peer.BindingId))
        {
            _lastReceipt = null;
            return next with { Operation = "当前中转服务未提供绑定标识，仅可查看。请升级手机伴侣服务端。" };
        }
        if (_lastReceipt?.BindingId != peer.BindingId) _lastReceipt = null;
        var (match, skin) = _settings.Permissions(peer.BindingId);
        if (!match && !skin) ForgetPermissionsLocked();
        return next with { MatchAllowed = match, SkinAllowed = skin };
    }

    internal void AllowControls(PeerState displayed, bool matchAllowed, bool skinAllowed)
    {
        lock (_gate)
        {
            if (_hub?.State != HubConnectionState.Connected || !ReferenceEquals(displayed, _state.Peer) ||
                !displayed.Bound || !CompanionSettings.ValidBinding(displayed.BindingId))
                throw new InvalidOperationException("绑定状态已变化，请重新核对设备。");
            if (_state.MatchAllowed == matchAllowed && _state.SkinAllowed == skinAllowed) return;
            SavePermissionsLocked(displayed.BindingId, matchAllowed, skinAllowed);
            ResetControlsLocked();
            _lastReceipt = null;
            _state = _state with { MatchAllowed = matchAllowed, SkinAllowed = skinAllowed, Operation = "" };
            RefreshSoonLocked();
        }
    }

    private ControlResult? RecentResultLocked(PeerState peer, CompanionStatus state)
    {
        if (_lastReceipt is not { } receipt || receipt.BindingId != peer.BindingId ||
            Environment.TickCount64 - receipt.Time > 90_000 ||
            !(receipt.IsMatch ? state.MatchAllowed : state.SkinAllowed)) return null;
        return receipt.Result;
    }

    private static bool SameActions(ControlAction[] previous, ControlAction[] current) =>
        previous.Length == current.Length && previous.Zip(current).All(x =>
            x.First.Id == x.Second.Id && x.First.Enabled == x.Second.Enabled &&
            (x.First.Options ?? []).SequenceEqual(x.Second.Options ?? []));

    private void ReportFailedLocked()
    {
        _grant = null;
        _state = _state with { ControlsUnavailable = true };
    }

    private async Task ReportControlsAsync(HubConnection hub, PeerState peer, CancellationToken token)
    {
        CompanionStatus state;
        long revision;
        bool busy;
        lock (_gate)
        {
            if (_hub != hub || !ReferenceEquals(_state.Peer, peer) || !CompanionSettings.ValidBinding(peer.BindingId)) return;
            state = _state;
            revision = _controlRevision;
            busy = _executing != null;
        }

        CompanionControls controls;
        if (busy)
        {
            lock (_gate)
            {
                if (_controlRevision != revision || _grant == null) return;
                controls = _grant.Controls with
                {
                    Actions = _grant.Controls.Actions.Select(a => a with { Enabled = false, Hint = "电脑正在处理操作" }).ToArray()
                };
            }
        }
        else
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(token);
            read.CancelAfter(TimeSpan.FromSeconds(3));
            MatchContext match;
            (string Active, string Context, ControlAction[] Actions, SkinStatus[] Statuses) skins;
            try
            {
                var lobby = matches.ReadAsync(state.MatchAllowed || state.SkinAllowed, read.Token);
                var skin = readSkins(read.Token);
                await Task.WhenAll(lobby, skin).WaitAsync(read.Token);
                match = lobby.Result;
                skins = skin.Result;
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // 一次采样失败也不能沿用上一次的可执行清单，实时记分板的连接仍然保留。
                lock (_gate) { if (_controlRevision == revision) ReportFailedLocked(); }
                return;
            }
            string? blocked = !state.SkinAllowed ? "请在电脑端开启换肤控制" :
                !match.IdentityKnown ? "正在等待客户端核对当前账号" : null;
            ControlAction[] actions = [.. match.Actions(state.MatchAllowed), .. skins.Actions.Select(a =>
                blocked == null ? a : a with { Enabled = false, Hint = blocked, Options = null })];
            lock (_gate)
            {
                if (_controlRevision != revision || _hub != hub || !ReferenceEquals(_state.Peer, peer) ||
                    !matches.Current(match)) return;
                long now = Environment.TickCount64;
                bool same = _grant is { } old && now - old.Issued < 10_000 && old.Match == match &&
                    old.SkinContext == skins.Context && old.Controls.ActiveSkin == skins.Active &&
                    SameActions(old.Controls.Actions, actions);
                string ticket = same ? _grant!.Controls.Ticket : Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                controls = new(ticket, state.MatchAllowed, state.SkinAllowed, skins.Active, actions,
                    blocked == null ? skins.Statuses : null, RecentResultLocked(peer, state), peer.BindingId);
                _grant = new(controls, match, skins.Context, now);
            }
        }
        bool published = await hub.InvokeAsync<bool>("ReportControls", controls, token);
        lock (_gate)
        {
            if (_controlRevision != revision) return;
            if (!published) ReportFailedLocked();
            else if (_state.ControlsUnavailable) _state = _state with { ControlsUnavailable = false };
        }
    }

    private static bool IsMatch(string id) => id is "match.start" or "match.cancel" or "match.accept" or "match.decline";

    private bool AllowedLocked(Grant grant, ControlCommand command)
    {
        if (_executing != null || command.Ticket != grant.Controls.Ticket ||
            grant.Controls.BindingId != _state.Peer?.BindingId ||
            Environment.TickCount64 - grant.Issued >= 10_000 || _requests.Contains(command.RequestId) ||
            !matches.Current(grant.Match)) return false;
        var action = grant.Controls.Actions.FirstOrDefault(a => a.Id == command.Action);
        if (action is not { Enabled: true }) return false;
        if (IsMatch(action.Id) ? !_state.MatchAllowed : !_state.SkinAllowed ||
            !(action.Id.StartsWith("in.", StringComparison.Ordinal) ||
              action.Id.StartsWith("file.", StringComparison.Ordinal) ||
              action.Id.StartsWith("foreign.", StringComparison.Ordinal))) return false;
        return action.Options is { Length: > 0 } options ? options.Any(o => o.Id == command.Option) : command.Option == "";
    }

    private async Task<ControlResult> ApplyAsync(Grant grant, ControlCommand command, CancellationToken token)
    {
        if (IsMatch(command.Action))
            return await matches.ExecuteAsync(command, grant.Match, token);
        var current = await matches.ReadAsync(true, token);
        if (!current.IdentityKnown || current != grant.Match || !matches.Current(current))
            return new(command.RequestId, false, "电脑端账号或游戏阶段已变化，请刷新后重试。", "blocked");
        token.ThrowIfCancellationRequested();
        // 换肤适配器会在 UI 线程复核当前英雄、所选资源和引擎状态。
        return await applySkin(command, grant.SkinContext, token);
    }

    private async Task HandleControlAsync(HubConnection hub, ControlCommand command)
    {
        if (command == null || command.RequestId is not { Length: > 0 and <= 40 }) return;
        PeerState peer;
        Grant? grant;
        CancellationTokenSource? work = null;
        CancellationToken connection;
        lock (_gate)
        {
            if (_hub != hub || hub.State != HubConnectionState.Connected || _lifetime == null ||
                _state.Peer is not { Bound: true, Online: true } active) return;
            peer = active;
            connection = _lifetime.Token;
            grant = _grant;
            if (grant != null && AllowedLocked(grant, command))
            {
                _requests.Enqueue(command.RequestId);
                if (_requests.Count > 64) _requests.Dequeue();
                _controlRevision++;
                work = CancellationTokenSource.CreateLinkedTokenSource(connection, PlayerHistorySession.Current.Capture().Token);
                work.CancelAfter(TimeSpan.FromSeconds(25));
                _executing = work;
                _state = _state with { Operation = "正在处理手机操作…" };
            }
            else if (_executing == null && grant != null && grant.Controls.Ticket == command.Ticket)
            {
                // 中转在转发时已消耗票据。本机复核不通过也应换发，避免手机一直等待新菜单。
                _controlRevision++;
                _grant = null;
                RefreshSoonLocked();
            }
        }

        await Task.Yield();
        ControlResult result = new(command.RequestId, false, "授权或操作条件已变化，请查看最新状态。", "blocked");
        try
        {
            if (work != null && grant != null)
            {
                try
                {
                    work.Token.ThrowIfCancellationRequested();
                    result = await ApplyAsync(grant, command, work.Token).WaitAsync(work.Token);
                    work.Token.ThrowIfCancellationRequested();
                    if (result.RequestId != command.RequestId || result.Message is not { Length: > 0 and <= 128 } ||
                        result.Message.Any(char.IsControl)) throw new InvalidOperationException();
                }
                catch (OperationCanceledException)
                {
                    result = new(command.RequestId, false, "操作超时或授权已变更，执行结果未确认，请检查当前状态。", "unknown");
                }
                catch (Exception)
                {
                    result = new(command.RequestId, false, "电脑端未能确认操作结果，请查看客户端状态。", "unknown");
                }
            }
            lock (_gate)
            {
                if (work != null && (IsMatch(command.Action) ? _state.MatchAllowed : _state.SkinAllowed) &&
                    _state.Peer?.BindingId == peer.BindingId)
                    _lastReceipt = new(peer.BindingId, IsMatch(command.Action), result, Environment.TickCount64);
                if (_hub != hub || !ReferenceEquals(_state.Peer, peer)) return;
                if (work != null) _state = _state with { Operation = result.Message };
            }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(connection);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            await hub.InvokeAsync<bool>("CompleteControl", result, deadline.Token);
        }
        catch (Exception) { /* 回执丢失不可自动重放操作。 */ }
        finally
        {
            if (work != null)
            {
                lock (_gate)
                {
                    _controlRevision++;
                    _executing = null;
                    _grant = null;
                    RefreshSoonLocked();
                }
                work.Dispose();
            }
        }
    }
}
