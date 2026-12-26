using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using Reply = LOL_GameAssistant.BaseViewForm.CompanionSkinPanel.Reply;

namespace LOL_GameAssistant.BaseViewForm;

public sealed partial class SkinToolsForm
{
    private int _companionPage;
    private SkinEntry? _companionPreview;

    internal CompanionSkinPanel BuildCompanionSkinPanel(GameFlowPhase phase, long revision, string session)
    {
        T? Page<T>() where T : Control => Controls.OfType<DeferredPageHost>()
            .SelectMany(host => host.Controls.OfType<T>()).FirstOrDefault(c => !c.IsDisposed && !c.Disposing);
        var files = Page<FileSkinBrowserForm>();
        var foreign = Page<ForeignSkinForm>();
        var settings = _settings.Load();
        string active = _skinEngines.IsEnabled(SkinEngineMode.Foreign) ? "foreign"
            : _skinEngines.IsEnabled(SkinEngineMode.File) ? "file"
            : _skinEngines.IsEnabled(SkinEngineMode.Memory) ? "in" : "off";
        var panel = new CompanionSkinPanel(active);
        var foreignState = AppCompositionRoot.ForeignSkins as IForeignSkinState;
        bool pending = foreignState?.RecoveryPending == true || foreignState?.NeedsRestore == true;
        bool busy = _busy || _refreshing || files?.CompanionBusy == true || foreign?.CompanionBusy == true;
        bool inLobby = phase is GameFlowPhase.Closed or GameFlowPhase.None or GameFlowPhase.Lobby;
        panel.Track(new
        {
            phase, revision, session, settings.SkinEngineMode, settings.SkinCoreMode, settings.CslolGamePath,
            settings.ForeignSkinGamePath, pending, busy, _selectionChampion, _fileDraftChampion, _fileLockedChampion,
            _revision, CatalogSession = _catalog?.Session, Model = _catalog?.Model, Selected = SelectedSkinEntry?.EntryId,
            Preview = _companionPreview?.EntryId, _companionPage
        });

        // 手机上分别列出三种模式，仅已有授权且满足原模式条件时可操作。
        void Mode(string id, int page, string title, bool initialize, string? blocked, string risk,
            Func<bool, CancellationToken, Task> toggle)
        {
            panel.Open(id, page, title, initialize);
            bool enable = active != id;
            string? reason = busy ? "电脑正在处理换肤请求，请稍候" :
                pending ? "外服文件待还原，请在「外服」页核对还原状态后再切换" :
                settings.SkinEngineMode == SkinEngineMode.Patch ? "请先在电脑关闭其他换肤模式" :
                enable && active != "off" ? "三种模式互斥，请先停用当前模式" :
                enable && !inLobby ? "请在开始匹配前启用" : blocked;
            string text = (enable ? "启用" : "停用") + title;
            string impact = enable ? risk : id switch
            {
                "in" => "停用后不再接受新请求，已生效的外观不会自动恢复。",
                "file" => "停用将结束正在运行的游戏外换肤任务。",
                _ => "停用将关闭外服换肤，待还原文件请在电脑检查。"
            };
            panel.Status(id, reason ?? (enable ? "可在手机启用" : "已启用"), reason == null ? "info" : "warning");
            panel.Add(id + (enable ? ".enable" : ".disable"), text, reason, impact, async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (enable && Infrastructure.Skins.CslolSkinService.IsGameRunning())
                    return Reply.Blocked("检测到游戏进程，请先退出对局");
                await toggle(enable, token);
                token.ThrowIfCancellationRequested();
                bool now = _skinEngines.IsEnabled(id switch
                {
                    "in" => SkinEngineMode.Memory, "file" => SkinEngineMode.File, _ => SkinEngineMode.Foreign
                });
                return now == enable ? Reply.Done("电脑已" + text + (enable ? "，可继续选择皮肤" : "")) :
                    Reply.Unknown("未确认开关状态，请等待最新状态");
            });
        }

        Mode("in", 0, "游戏内换肤", false, !_inGameSkinSupported ? WindowsInGameSkinSupport.UnsupportedMessage : null,
            "后续对局会使用电脑已有配置，第三方换肤存在账号处罚风险。", SetMemoryEnabledAsync);
        var saved = _catalog == null ? null : settings.RememberedHeroSkins.GetValueOrDefault(_catalog.Model);
        AddCompanionPreviews(panel, active == "in", saved);

        Mode("file", 4, "游戏外换肤", files == null, files == null ? "点「载入游戏外换肤」获取本机资源" : files.CompanionToggleReason,
            "后续对局将使用电脑上配置的资源。", (enabled, token) => files!.SetManagementEnabledAsync(enabled, token));
        files?.AddCompanionActions(panel, active == "file", inLobby || phase == GameFlowPhase.ChampSelect);

        Mode("foreign", 5, "外服换肤", foreign == null, foreign == null ? "点「载入外服换肤」检查安装目录" : foreign.CompanionToggleReason,
            "启用后已有选人设置可能修改外服游戏文件，可能需要重启客户端。", (enabled, token) =>
                foreign!.SetCompanionModeAsync(enabled, token));
        foreign?.AddCompanionActions(panel, active == "foreign", phase == GameFlowPhase.ChampSelect,
            !busy && (inLobby || phase == GameFlowPhase.EndOfGame));
        return panel;
    }

    private void AddCompanionPreviews(CompanionSkinPanel panel, bool active, SkinEntry? saved)
    {
        // 桌面列表会随可见性禁用，手机只依据真实游戏阶段、工作状态与有效目录判断。
        bool draft = _champSelect && !_inProgress;
        string? unavailable = !_inGameSkinSupported ? WindowsInGameSkinSupport.UnsupportedMessage :
            !active || !_core.Enabled ? "请先启用游戏内换肤" :
            _busy || _refreshing ? "电脑正在处理游戏内换肤，请稍候" :
            _disposing || _inProgress && _pageRequests == null ? "等待电脑进入可用状态" :
            !draft && !_inProgress ? "锁定英雄或进入对局后可选择皮肤" : null;
        string? reason = unavailable ?? (_catalog == null ? draft ? "请先锁定英雄，等待皮肤目录" :
            "等待英雄目录，必要时点「重新读取英雄」" : null);
        var choices = reason == null ? SkinGroupRepresentatives() : [];
        panel.Track(new { Saved = saved?.SkinNum, Items = choices.Select(e => new { e.EntryId, e.SkinNum, e.Model }) });
        if (active)
        {
            string detail = draft ? "已锁定英雄，选择后可保存预选" : "已读取当前英雄，可选择皮肤";
            if (_companionPreview is { } preview)
                detail = $"已选择预览「{CompanionSkinPanel.Label(GetSkinDisplayName(preview))}」，尚未应用";
            else if (draft && saved != null)
                detail = $"已保存预选「{CompanionSkinPanel.Label(GetSkinDisplayName(saved))}」，进入对局后请核对效果";
            else if (!draft && _catalog != null && CurrentSkinEntry() is { } current)
                detail = $"当前皮肤 · {CompanionSkinPanel.Label(GetSkinDisplayName(current))}";
            panel.Status("in", reason ?? detail, reason == null ? "info" : "warning");
        }

        panel.Choices("in", "预览英雄皮肤", reason, "只同步到电脑预览，预览不是应用的前提",
            choices, _companionPage, page => _companionPage = page, GetSkinDisplayName, entry =>
            {
                _companionPreview = entry;
                _status.Text = "手机预览 · " + GetSkinDisplayName(entry) + "。尚未应用。";
                _ = UpdatePreviewAsync(entry);
                return Reply.Done("已请求预览「" + CompanionSkinPanel.Label(GetSkinDisplayName(entry)) + "」，未应用", "selected");
            },
            confirmTitle: draft ? "保存英雄预选" : "应用所选皮肤",
            confirmHint: draft ? "保存当前英雄的预选，后续使用该英雄进入对局时将尝试自动应用。" :
                "切换当前英雄的本地外观并记住选择，实际画面需在游戏中检查。",
            apply: async (entry, token) =>
            {
                token.ThrowIfCancellationRequested();
                SelectSkinInControls(entry, clearSearch: true);
                if (SelectedSkinEntry?.EntryId != entry.EntryId)
                    return Reply.Blocked("未找到该皮肤，请重新读取英雄");
                var name = CompanionSkinPanel.Label(GetSkinDisplayName(entry));
                token.ThrowIfCancellationRequested();
                bool done = await ChangeWithCancellationAsync(false, token);
                _companionPreview = null;
                if (!done) return draft ? Reply.Failed("预选未保存，请检查当前英雄与电脑设置") :
                    Reply.Unknown("电脑未能确认结果，请检查当前英雄和换肤状态");
                return draft ? Reply.Done($"已保存「{name}」预选，进入对局后核对效果", "selected") :
                    Reply.Done($"电脑已核验「{name}」状态，请在游戏中检查画面", "applied");
            });
        panel.Add("in.refresh", "重新读取英雄", unavailable ?? (!_inProgress ? "进入对局后才可重新读取" : null),
            "从当前对局重新读取英雄与皮肤，首次读取时可能自动应用已保存的预选", async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                await RefreshWithCancellationAsync(token);
                token.ThrowIfCancellationRequested();
                return _catalog is { } catalog ? Reply.Done($"已读取 {catalog.Entries.Count} 个皮肤与形态") :
                    Reply.Unknown("未能读取当前英雄，请等待对局载入后重试");
            });
        panel.Add("in.restore", "恢复基础皮肤", reason ?? (!_inProgress ? "进入对局后才可恢复" : null),
            "将当前英雄恢复为基础皮肤并清除已记住的选择，保持游戏内换肤开启", async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                bool done = await ChangeWithCancellationAsync(true, token);
                _companionPreview = null;
                return done ? Reply.Done("电脑已核验恢复状态，请在游戏中检查画面", "applied") :
                    Reply.Unknown("未能确认恢复结果，请刷新后核对状态");
            });
    }
}
