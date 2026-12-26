using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using Reply = LOL_GameAssistant.BaseViewForm.CompanionSkinPanel.Reply;

namespace LOL_GameAssistant.BaseViewForm;

public sealed partial class FileSkinBrowserForm
{
    private int _companionPage;
    private sealed record Pick(string Name, CslolSkinEntry? Skin, string[]? Preset);
    internal bool CompanionBusy => !IsIdle || _catalogRefreshPending;
    internal string? CompanionToggleReason => _engines.IsEnabled(SkinEngineMode.File) ? null :
        !_loaded || !_files.IsAvailable ? "请刷新本地资源并检查游戏外换肤组件" :
        string.IsNullOrWhiteSpace(_path.Text) ? "请在电脑选择游戏安装目录" : null;

    internal void AddCompanionActions(CompanionSkinPanel panel, bool active, bool beforeGame)
    {
        var selected = _model.Selected;
        var running = _files.IsRunning;
        static int Champion(CslolSkinEntry skin) => skin.ChampionId > 0 ? skin.ChampionId : skin.SkinId / 1000;
        bool Matches(CslolSkinEntry skin) => LockedChampionId <= 0 || Champion(skin) == LockedChampionId;
        string? reason = CompanionBusy ? "电脑正在处理资源，请稍候" :
            !_loaded ? "请刷新本地皮肤资源" :
            !beforeGame ? "请在大厅或选人阶段修改预选" : null;
        var choices = new List<Pick>();
        if (reason == null)
        {
            foreach (var (key, files) in _preferences.Presets)
                if (files.Length > 0) choices.Add(new("预设 · " + CompanionSkinPanel.Label(key), null, files));

            // 电脑页面隐藏时筛选控件可能仍停在上一位英雄。选人阶段优先依据本局英雄。
            int champion = LockedChampionId > 0 ? LockedChampionId : _draftChampionId;
            var available = champion > 0
                ? _model.Catalog.Where(e => Champion(e) == champion && e.ChromaId == null)
                : _filtered;
            foreach (var entry in available.Where(Matches))
                choices.Add(new(_names.Display(entry), entry, null));
        }
        panel.Track(new
        {
            _champion, _draftChampionId, _companionPage, LockedChampionId, running, Path = _path.Text,
            Selected = selected.Select(s => s.FileName), Items = choices.Select(p => new { p.Name, File = p.Skin?.FileName, p.Preset })
        });
        var summary = string.Join("、", selected.Select(p => CompanionSkinPanel.Label(_names.Display(p))));
        string? blocked = reason ?? (!active ? "请先启用游戏外换肤" :
            selected.Count == 0 ? "请先选择皮肤或预设" :
            !selected.Any(Matches) ? "已选列表不含本局锁定的英雄，请重新选择" :
            !_files.IsAvailable ? "游戏外换肤组件或资源不可用，请在电脑检查" :
            !_apply.Enabled ? "当前不能准备皮肤，请检查游戏进程与资源" : null);
        if (_catalogRequest != null) panel.Status("file", "正在读取本地皮肤资源…");
        else if (_applyRequest != null) panel.Status("file", $"正在准备 {selected.Count} 位英雄的皮肤…");
        else if (running) panel.Status("file", "游戏外换肤任务运行中，请在游戏中检查效果。更改预选后需重新准备。", "success");
        else if (active || selected.Count > 0)
            panel.Status("file", blocked == null ? $"已预选 {selected.Count} 位英雄，等待准备 · {summary}" :
                selected.Count == 0 ? blocked : $"{blocked} · 已选 {selected.Count} 位 · {summary}", blocked == null ? "info" : "warning");

        panel.Add("file.refresh", "刷新本地资源",
            CompanionBusy ? "电脑正在处理资源，请稍候" : running || !beforeGame ? "请先结束对局和换肤任务" : null,
            "重新读取电脑已有资源和预设，失效的选项会被移除", async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (_gameRunning() || _files.IsRunning) return Reply.Blocked("请先结束对局和换肤任务");
                bool loaded = await RefreshCatalogAsync(remoteToken: token);
                token.ThrowIfCancellationRequested();
                _companionPage = 0;
                return loaded ? Reply.Done($"已读取 {_model.Catalog.Count} 个本地皮肤资源") :
                    Reply.Unknown("未能载入资源，请检查电脑上的皮肤资源与安装目录");
            });
        panel.Choices("file", "预选皮肤或加载预设", reason, $"电脑已选 {selected.Count} 位英雄，预设将替换已有选择",
            choices, _companionPage, page => _companionPage = page, p => p.Name, choice =>
            {
                if (choice.Preset is { } files)
                {
                    // 在临时模型中核对完整预设，若资源变更或不包含锁定英雄则不清空原有选择。
                    var candidate = new FileSkinBrowserModel();
                    candidate.SetCatalog(_model.Catalog);
                    candidate.Restore(files);
                    if (candidate.Selected.Count != files.Length)
                        return Reply.Blocked("预设有缺失或重复的资源，请在电脑重新保存");
                    if (!candidate.Selected.Any(Matches))
                        return Reply.Blocked("预设不含本局已锁定的英雄，请重新选择");
                    _model.Restore(files);
                }
                else if (choice.Skin is { } skin && !_model.IsSelected(skin)) _model.Toggle(skin);
                RefreshSelection();
                FilterCards();
                _status.Text = $"手机预选 · {_model.Selected.Count} 位英雄，等待准备。";
                return Reply.Done($"已预选「{CompanionSkinPanel.Label(choice.Name)}」，共 {_model.Selected.Count} 位英雄，尚未准备", "selected");
            });
        panel.Add("file.confirm", "准备所选皮肤", blocked,
            $"使用电脑默认槽位准备 {selected.Count} 位英雄，存在账号处罚风险。实际效果需进入游戏检查。{summary}", async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!_apply.Enabled || _gameRunning()) return Reply.Blocked("已进入对局或资源发生变化");
                return await ApplyAsync(sourceSlot: null, remoteToken: token)
                    ? Reply.Done($"已准备 {selected.Count} 位英雄的皮肤，请进游戏检查效果", "prepared")
                    : Reply.Unknown("未确认准备完成，请检查本局锁定的英雄、游戏目录与资源状态");
            });
        panel.Add("file.stop", "停止本次运行",
            !running ? "当前没有进行中的游戏外换肤" : CompanionBusy ? "电脑正在处理资源，请稍候" : null,
            "结束当前游戏外换肤任务，保留模式开关和预设", async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                await StopRunningAsync();
                return !_files.IsRunning ? Reply.Done("本次运行已停止，模式开关保持不变") :
                    Reply.Unknown("未能确认停止，请检查电脑上的任务状态");
            });
    }
}
