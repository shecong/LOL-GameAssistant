using LOL.Companion;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.BaseViewForm;

namespace LOL_GameAssistant;

public partial class GameMain
{
    // 目录和控件只允许在 UI 线程读取。Context 包含本机标识，仅用于比较，不进入网络 DTO。
    private CompanionSkinPanel CurrentCompanionSkins() =>
        _skinTools.BuildCompanionSkinPanel(gameFlowPhase, GameFlowRevision, PlayerHistorySession.Key);

    private Task<(string Active, string Context, ControlAction[] Actions, SkinStatus[] Statuses)> ReadCompanionSkinsAsync(CancellationToken token) =>
        this.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var panel = CurrentCompanionSkins();
            return (panel.Active, panel.Context, panel.Actions, panel.Statuses);
        }, token);

    private Task<ControlResult> ApplyCompanionSkinAsync(ControlCommand command, string expectedContext, CancellationToken token) =>
        this.InvokeAsync<ControlResult>(async ct =>
        {
            ControlResult Blocked(string reason) => new(command.RequestId, false, reason, "blocked");
            ct.ThrowIfCancellationRequested();
            if (Disposing || IsDisposed || !Enabled) return Blocked("电脑正在处理其他窗口，请稍后再试");
            // 绑定授权与票据已由 CompanionClient 检查。此处用最新界面重新构建操作和选项，避免对旧英雄执行。
            var panel = CurrentCompanionSkins();
            if (!panel.TryGet(command, out var item))
                return Blocked(item?.Action.Hint is { Length: > 0 } reason && !item.Action.Enabled
                    ? reason : "此操作或选项已变化，请重新选择");
            if (panel.Context != expectedContext)
                return Blocked("电脑上的模式、英雄或选项已变化，请重新选择");
            ct.ThrowIfCancellationRequested();
            if (item.OpenPage is int page)
            {
                if (!Visible || WindowState == FormWindowState.Minimized) ShowWindow();
                ct.ThrowIfCancellationRequested();
                ShowSkinManagementPage(page);
            }
            ct.ThrowIfCancellationRequested();
            var result = await item.Run(command.Option, ct);
            ct.ThrowIfCancellationRequested();
            return new ControlResult(command.RequestId, result.Ok, result.Message, result.Outcome);
        }, token);
}
