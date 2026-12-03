using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>下载中心 · 客户端解锁页：一个开关完成 WAD 补丁的写入与还原。</summary>
internal sealed partial class DownloadCenterForm
{
    private AntdUI.Switch? _unlockSwitch;
    private AntdUI.Label? _unlockStatus;
    private bool _unlockUpdating;

    private Control CreateClientUnlockPage()
    {
        var page = new Panel
        {
            Name = "ClientUnlockPage",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(4)
        };
        var card = new AntdUI.Panel
        {
            Dock = DockStyle.Top,
            Height = 260,
            Radius = 14,
            Padding = new Padding(22),
            BorderWidth = 1
        };
        _unlockStatus = new AntdUI.Label
        {
            Name = "ClientUnlockStatus",
            Dock = DockStyle.Top,
            Height = 110,
            TextMultiLine = true,
            Text = "正在检查客户端插件包…"
        };
        _unlockSwitch = new AntdUI.Switch
        {
            Name = "ClientUnlockSwitch",
            Width = 56,
            Height = 30,
            Text = "",
            Checked = false
        };
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 56,
            WrapContents = false
        };
        row.Controls.Add(new AntdUI.Label
        {
            Text = "解锁选人页皮肤与炫彩",
            Width = 260,
            Height = 34
        });
        row.Controls.Add(_unlockSwitch);
        card.Controls.Add(_unlockStatus);
        card.Controls.Add(row);
        card.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 88,
            TextMultiLine = true,
            Text = "打开后在本机客户端里重建选人页插件包，解锁皮肤与炫彩的显示和点击；关闭则从备份还原原版。"
                + "需要先完全退出客户端。请用 TCLS 启动客户端，别在 WeGame 里点“修复”，否则补丁会被还原。"
        });
        card.Controls.Add(new AntdUI.Label
        {
            Text = "客户端解锁",
            Dock = DockStyle.Top,
            Height = 46,
            Font = new Font(UiMetrics.FontFamily, 15, FontStyle.Bold)
        });
        page.Controls.Add(card);
        // 只在用户真正点击时动作：Switch 在初始化/绑定 Checked 时也会发 CheckedChanged，
        // 用它会在页面首次打开时误触发“还原”。
        _unlockSwitch.Click += (_, _) => BeginInvoke(new Action(() => _ = OnClientUnlockToggledAsync()));
        page.VisibleChanged += (_, _) =>
        {
            if (page.Visible) RefreshClientUnlockState();
        };
        Load += (_, _) => RefreshClientUnlockState();
        return page;
    }

    private static string? ClientUnlockDirectory() =>
        ClientPluginUnlock.ResolveClientDirectory(Bootstrap.AppCompositionRoot.ApplicationSettingsStore.Load().CslolGamePath);

    private void RefreshClientUnlockState()
    {
        if (_unlockSwitch is null || _unlockStatus is null) return;
        string? directory = ClientUnlockDirectory();
        if (directory is null)
        {
            _unlockStatus.Text = "未找到客户端目录，请先在设置里确认游戏安装路径。";
            SetSwitchSilently(false);
            return;
        }
        var states = ClientPluginUnlock.Inspect(directory);
        bool patched = states.All(item => item.State == "patched");
        string running = ClientPluginUnlock.IsClientRunning() ? "客户端运行中：操作前请完全退出。" : "客户端未运行：可以直接切换。";
        var lines = new List<string> { $"路径：{directory}" };
        foreach (var item in states)
        {
            lines.Add($"{item.Target.Title}：{DescribeClientUnlockState(item.State)}");
        }
        lines.Add(running);
        _unlockStatus.Text = string.Join("\n", lines);
        SetSwitchSilently(patched);
    }

    private static string DescribeClientUnlockState(string state) => state switch
    {
        "patched" => "已解锁（补丁版）",
        "original" => "原版",
        "missing" => "插件包缺失",
        _ => "版本不匹配"
    };

    private void SetSwitchSilently(bool value)
    {
        if (_unlockSwitch is null || _unlockSwitch.Checked == value) return;
        _unlockUpdating = true;
        try { _unlockSwitch.Checked = value; }
        finally { _unlockUpdating = false; }
    }

    private async Task OnClientUnlockToggledAsync()
    {
        if (_unlockUpdating || _unlockSwitch is null || _unlockStatus is null) return;
        bool target = _unlockSwitch.Checked;
        string? directory = ClientUnlockDirectory();
        if (directory is null)
        {
            RefreshClientUnlockState();
            return;
        }
        if (ClientPluginUnlock.IsClientRunning())
        {
            SetSwitchSilently(!target);
            _unlockStatus.Text = "客户端正在运行。请完全退出 LeagueClient / LeagueClientUx / UxRender 后再切换。";
            return;
        }
        _unlockUpdating = true;
        try
        {
            _unlockSwitch.Enabled = false;
            _unlockStatus.Text = target ? "正在写入补丁…" : "正在还原原版…";
            var outcomes = await Task.Run(() => target
                ? ClientPluginUnlock.Apply(directory, message => BeginInvoke(() => _unlockStatus.Text = message))
                : ClientPluginUnlock.Restore(directory));
            var lines = outcomes.Select(item => $"{item.Title}：{item.Message}").ToList();
            bool ok = outcomes.All(item => item.Ok);
            if (ok && target) lines.Add("已完成：启动客户端后生效（用 TCLS 启动，别点修复）。");
            if (ok && !target) lines.Add("已还原原版，客户端恢复默认。");
            _unlockStatus.Text = string.Join("\n", lines);
            RuntimeDiagnostics.Report("客户端解锁", target ? "写入补丁" : "还原原版", string.Join("；", lines));
        }
        catch (Exception error)
        {
            _unlockStatus.Text = "操作失败：" + error.Message;
            RuntimeDiagnostics.WriteException(error);
        }
        finally
        {
            _unlockSwitch.Enabled = true;
            _unlockUpdating = false;
            RefreshClientUnlockState();
        }
    }
}
