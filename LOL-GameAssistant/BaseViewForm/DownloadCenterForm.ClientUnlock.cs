using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>下载中心 · 客户端解锁页：一个开关完成 WAD 补丁的写入与还原。</summary>
internal sealed partial class DownloadCenterForm
{
    internal sealed record ClientUnlockPageState(bool Patched, bool CanToggle, string Message);

    private static Control CreateClientUnlockPage() => CreateClientUnlockPage(ReadClientUnlockState, ToggleClientUnlock);

    internal static Control CreateClientUnlockPage(Func<ClientUnlockPageState> inspect,
        Func<bool, ClientUnlockPageState> toggle)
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
            Height = 372,
            Radius = 14,
            Padding = new Padding(22),
            BorderWidth = 1
        };
        var status = new AntdUI.Label
        {
            Name = "ClientUnlockStatus",
            Dock = DockStyle.Top,
            Height = 140,
            TextMultiLine = true,
            Text = "正在检查客户端插件包…"
        };
        var unlockSwitch = new AntdUI.Switch
        {
            Name = "ClientUnlockSwitch",
            Width = 56,
            Height = 30,
            Text = "",
            Checked = false,
            AutoCheck = false,
            Enabled = false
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
        row.Controls.Add(unlockSwitch);
        var restore = new AntdUI.Button
        {
            Name = "ClientUnlockRestore",
            Text = "还原原版",
            Width = 112,
            Height = 34,
            Enabled = false
        };
        row.Controls.Add(restore);
        card.Controls.Add(status);
        card.Controls.Add(row);
        card.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 88,
            TextMultiLine = true,
            Text = "关闭开关或点击“还原原版”可检查并还原选人页和 Jade 插件包。请先完全退出客户端。"
                + "若 WeGame 仍提示损坏，请使用 WeGame 的游戏修复功能。"
        });
        card.Controls.Add(new AntdUI.Label
        {
            Text = "客户端解锁",
            Dock = DockStyle.Top,
            Height = 46,
            Font = new Font(UiMetrics.FontFamily, 15, FontStyle.Bold)
        });
        page.Controls.Add(card);
        bool busy = false;
        bool checkedState = false;

        async Task RunAsync(bool? target)
        {
            // 快速切页和重复输入共用当前检查/操作，不排队重复读取 WAD。
            if (busy || page.IsDisposed || page.Disposing) return;
            busy = true;
            unlockSwitch.Enabled = restore.Enabled = false;
            status.Text = target switch
            {
                true => "正在写入补丁…",
                false => "正在还原原版…",
                null => "正在检查客户端插件包…"
            };
            bool canToggle = false;
            try
            {
                var state = await Task.Run(() => target is bool value ? toggle(value) : inspect());
                checkedState = state.Patched;
                canToggle = state.CanToggle;
                if (!page.IsDisposed && !page.Disposing) status.Text = state.Message;
            }
            catch (Exception error)
            {
                if (!page.IsDisposed && !page.Disposing)
                    status.Text = (target is null ? "检查失败：" : "操作失败：") + error.Message;
                RuntimeDiagnostics.WriteException(error);
            }
            finally
            {
                busy = false;
                if (!page.IsDisposed && !page.Disposing)
                {
                    unlockSwitch.Checked = checkedState;
                    unlockSwitch.Enabled = restore.Enabled = canToggle;
                }
            }
        }

        // 只响应实际点击，开关始终显示上一次已确认的磁盘状态。
        unlockSwitch.Click += (_, _) =>
        {
            if (page.Visible && unlockSwitch.Enabled) _ = RunAsync(!checkedState);
        };
        restore.Click += (_, _) =>
        {
            if (page.Visible && restore.Enabled) _ = RunAsync(false);
        };
        page.VisibleChanged += (_, _) =>
        {
            if (page.Visible) _ = RunAsync(null);
        };
        return page;
    }

    private static string? ClientUnlockDirectory() =>
        ClientPluginUnlock.ResolveClientDirectory(Bootstrap.AppCompositionRoot.ApplicationSettingsStore.Load().CslolGamePath);

    private static ClientUnlockPageState MissingClientDirectory() =>
        new(false, false, "未找到客户端目录，请先在设置里确认游戏安装路径。");

    private static ClientUnlockPageState ReadClientUnlockState()
    {
        string? directory = ClientUnlockDirectory();
        return directory is null ? MissingClientDirectory() : ReadClientUnlockState(directory);
    }

    private static ClientUnlockPageState ReadClientUnlockState(string directory)
    {
        var states = ClientPluginUnlock.Inspect(directory);
        bool patched = states.Any(item => item.State == "patched");
        string running = ClientPluginUnlock.IsClientRunning() ? "客户端运行中：操作前请完全退出。" : "客户端未运行：可以直接切换。";
        var lines = new List<string> { $"路径：{directory}" };
        foreach (var item in states)
        {
            lines.Add($"{item.Target.Title}：{DescribeClientUnlockState(item.State)}");
        }
        lines.Add(running);
        if (patched && states.Any(item => item.State != "patched")) lines.Add("检测到部分解锁，可直接还原原版。");
        return new(patched, true, string.Join("\n", lines));
    }

    private static string DescribeClientUnlockState(string state) => state switch
    {
        "patched" => "已解锁（补丁版）",
        "original" => "原版",
        "missing" => "插件包缺失",
        _ => "版本不匹配"
    };

    private static ClientUnlockPageState ToggleClientUnlock(bool target)
    {
        string? directory = ClientUnlockDirectory();
        if (directory is null) return MissingClientDirectory();

        string message;
        if (ClientPluginUnlock.IsClientRunning())
        {
            message = "客户端正在运行。请完全退出 LeagueClient / LeagueClientUx / UxRender 后再切换。";
        }
        else
        {
            var outcomes = target ? ClientPluginUnlock.Apply(directory) : ClientPluginUnlock.Restore(directory);
            var lines = outcomes.Select(item => $"{item.Title}：{item.Message}").ToList();
            bool ok = outcomes.All(item => item.Ok);
            if (ok && target) lines.Add("已完成：重启客户端后生效。");
            if (!target) lines.Add(ok ? "两个插件包均为原版；若 WeGame 仍报损坏，请执行游戏修复。" : "还原未完成，请查看以上原因。");
            message = string.Join("\n", lines);
            RuntimeDiagnostics.Report("客户端解锁", target ? "写入补丁" : "还原原版", string.Join("；", lines));
        }
        // 重新核对磁盘状态（包含部分成功的情形），但保留本次操作结果，不用状态刷新覆盖它。
        try
        {
            return new(ClientPluginUnlock.Inspect(directory).Any(item => item.State == "patched"), true, message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
            return new(false, false, message + "\n无法重新检查插件包，请重新打开此页：" + error.Message);
        }
    }
}
