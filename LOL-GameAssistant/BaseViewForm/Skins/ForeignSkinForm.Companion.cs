using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using Reply = LOL_GameAssistant.BaseViewForm.CompanionSkinPanel.Reply;

namespace LOL_GameAssistant.BaseViewForm;

public sealed partial class ForeignSkinForm
{
    private int _companionPage;
    private const string UnsupportedEnvironment = "当前电脑环境不支持外服换肤，请在电脑检查兼容性";
    internal bool CompanionBusy => _busy || _disposed;
    internal string? CompanionToggleReason => _engines.IsEnabled(SkinEngineMode.Foreign) ? null :
        !_foreign.Available ? "请在电脑端选择有效的外服安装目录" :
        _vanguardInstalled ? UnsupportedEnvironment : null;

    internal async Task SetCompanionModeAsync(bool enabled, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (enabled) RefreshVanguardState();
        if (CompanionBusy || !_enabled.Enabled || _state?.RecoveryPending == true ||
            enabled && CompanionToggleReason != null) throw new InvalidOperationException("外服当前不可切换");
        _busy = true;
        UpdateButtons();
        try { await _engines.SetEnabledAsync(SkinEngineMode.Foreign, enabled, token); }
        finally { _busy = false; SyncFromEngines(); }
    }

    internal void AddCompanionActions(CompanionSkinPanel panel, bool active, bool draft, bool canRestore)
    {
        string? reason = CompanionBusy ? "电脑正在处理外服换肤，请稍候" :
            _state?.RecoveryPending == true ? "等待电脑还原官方文件" :
            !active ? "请先启用外服换肤" : !draft ? "请在选人阶段读取英雄" : null;
        var current = _catalog is not null && IsCurrent(_catalog, _catalogPath) ? _catalog : null;
        var selection = _skins.SelectedIndex;
        var entries = current?.Entries ?? Array.Empty<ForeignSkinCatalogEntry>();
        panel.Track(new
        {
            _catalogPath, _foreign.GamePath, Champion = current?.ChampionId, selection, _companionPage,
            Items = entries.Select(e => e.SkinId), Recovery = _state?.RecoveryPending, Restore = _state?.NeedsRestore
        });
        panel.Add("foreign.refresh", "读取英雄与皮肤", reason, "从电脑当前选人会话读取", async (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            await RefreshCatalogAsync(token);
            token.ThrowIfCancellationRequested();
            _companionPage = 0;
            return _catalog is { } catalog && IsCurrent(catalog, _catalogPath)
                ? Reply.Done($"已读取「{CompanionSkinPanel.Label(catalog.ChampionName)}」的 {catalog.Entries.Count} 个选项")
                : Reply.Unknown("未能读取皮肤，请先选择英雄并检查电脑客户端");
        });

        reason ??= current == null ? "请先读取当前选人英雄的皮肤" : null;
        string? blocked = _vanguardInstalled ? UnsupportedEnvironment :
            !_foreign.Available ? "请在电脑检查外服安装目录" :
            !_apply.Enabled || !_skins.Enabled ? "皮肤不可用，请重新读取英雄" : null;
        if (_state is { RecoveryPending: true } or { NeedsRestore: true })
        {
            string? wait = CompanionBusy || !_restore.Enabled ? "电脑正在处理外服换肤，请稍候" :
                !canRestore ? "对局结束并退出游戏后才能还原官方文件" : null;
            panel.Status("foreign", wait ?? "外服文件有变更，可在手机请求还原官方文件。", "warning");
            panel.Add("foreign.restore", "还原官方文件", wait,
                "电脑将检查并还原本次换肤涉及的外服文件。请确认游戏已退出。", async (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (Infrastructure.Skins.CslolSkinService.IsGameRunning())
                        return Reply.Blocked("游戏进程仍在运行，请等待退出后再还原");
                    bool completed = await RestoreAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (completed && !_state.NeedsRestore && !_state.RecoveryPending)
                        return Reply.Done("电脑已确认外服官方文件无需继续还原");
                    return _state.CanConfirmRepair
                        ? Reply.Failed("未能完成还原，请在电脑端检查客户端修复提示")
                        : Reply.Unknown("还原尚未确认，请等待电脑更新文件状态");
                });
        }
        else if (CompanionBusy) panel.Status("foreign", "电脑正在处理外服换肤，请稍候");
        else if (active)
        {
            string? notice = reason ?? blocked;
            if (notice != null) panel.Status("foreign", notice, "warning");
            else
            {
                var champion = CompanionSkinPanel.Label(current?.ChampionName);
                string name = selection >= 0 && selection < entries.Count ? CompanionSkinPanel.Label(entries[selection].Name) : "未选择";
                panel.Status("foreign", $"{champion} · 电脑当前选项「{name}」，请在手机选择要应用的皮肤。");
            }
        }

        bool Select(ForeignSkinCatalogEntry entry)
        {
            if (current == null || current != _catalog || !IsCurrent(current, _catalogPath) || !_skins.Enabled) return false;
            int index = entries.ToList().IndexOf(entry);
            if (index < 0 || index >= _skins.Items.Count) return false;
            _skins.SelectedIndex = index;
            return _skins.SelectedIndex == index;
        }
        panel.Choices("foreign", "预选外服皮肤", reason, "只同步电脑选择，不改动游戏文件",
            entries, _companionPage, page => _companionPage = page, SkinLabel, entry =>
            {
                if (!Select(entry)) return Reply.Blocked("选人会话已变化，请重新读取");
                _status.Text = "手机已预选，尚未应用。";
                return Reply.Done($"已预选「{CompanionSkinPanel.Label(entry.Name)}」，尚未应用", "selected");
            },
            confirmTitle: "应用所选外服皮肤", confirmReason: blocked,
            confirmHint: "将变更外服游戏文件，可能需要重启客户端，存在账号处罚风险。对局结束后请检查文件还原状态。",
            apply: async (entry, token) =>
            {
                token.ThrowIfCancellationRequested();
                RefreshVanguardState();
                if (_vanguardInstalled) return Reply.Blocked(UnsupportedEnvironment);
                if (!_foreign.Available || !_apply.Enabled || !Select(entry))
                    return Reply.Blocked("安装目录或选人会话已变化，请重新读取");
                token.ThrowIfCancellationRequested();
                return await ApplyAsync(token)
                    ? Reply.Done($"电脑已处理「{CompanionSkinPanel.Label(entry.Name)}」，请检查实际效果和对局结束后的还原状态", "applied")
                    : Reply.Unknown("外服皮肤处理未确认，请检查选人状态和官方文件还原提示");
            });
    }
}
