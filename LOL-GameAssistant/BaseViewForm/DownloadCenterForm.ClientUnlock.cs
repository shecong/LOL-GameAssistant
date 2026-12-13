using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 下载中心 · 选人页解锁页：一个开关完成补丁包的写入与还原。
/// 开启 = 把两个插件包替换成补丁版；关闭 = 还原官方原版。
///
/// 注意：国服启动器会校验客户端目录，补丁版可能被判定为文件异常（1400015）而拒绝启动客户端。
/// 真遇到这种情况，把开关关掉就会写回官方文件（也可以用 WeGame 的游戏修复）。
/// 详细机制见 docs/选人页解锁.md。
/// </summary>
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
            Height = 340,
            Radius = 14,
            Padding = new Padding(22),
            BorderWidth = 1
        };
        var status = new AntdUI.Label
        {
            Name = "ClientUnlockStatus",
            Dock = DockStyle.Top,
            Height = 150,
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
        card.Controls.Add(status);
        card.Controls.Add(row);
        card.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 88,
            TextMultiLine = true,
            Text = "开启：把选人页插件包替换成补丁版，未拥有皮肤不再显示锁。"
                + "关闭：写回官方原版。客户端运行时不能切换，请先完全退出 LeagueClient / LeagueClientUx / UxRender。"
        });
        card.Controls.Add(new AntdUI.Label
        {
            Text = "选人页解锁",
            Dock = DockStyle.Top,
            Height = 46,
            Font = new Font(UiMetrics.FontFamily, 15, FontStyle.Bold)
        });
        page.Controls.Add(card);
        bool busy = false;
        bool checkedState = false;

        async Task RunAsync(Func<ClientUnlockPageState> operation, string pending)
        {
            // 快速切页和重复输入共用当前检查/操作，不排队重复读取 WAD。
            if (busy || page.IsDisposed || page.Disposing) return;
            busy = true;
            bool canToggle = false;
            unlockSwitch.Enabled = false;
            status.Text = pending;
            try
            {
                var state = await Task.Run(operation);
                checkedState = state.Patched;
                canToggle = state.CanToggle;
                if (!page.IsDisposed && !page.Disposing) status.Text = state.Message;
            }
            catch (Exception error)
            {
                if (!page.IsDisposed && !page.Disposing)
                    status.Text = "操作失败：" + error.Message;
                RuntimeDiagnostics.WriteException(error);
            }
            finally
            {
                busy = false;
                if (!page.IsDisposed && !page.Disposing)
                {
                    unlockSwitch.Checked = checkedState;
                    unlockSwitch.Enabled = canToggle;
                }
            }
        }

        // 只响应实际点击，开关始终显示上一次已确认的磁盘状态。
        unlockSwitch.Click += (_, _) =>
        {
            if (page.Visible && unlockSwitch.Enabled) _ = RunAsync(() => toggle(!checkedState),
                checkedState ? "正在还原官方原版…" : "正在写入补丁…");
        };
        page.VisibleChanged += (_, _) =>
        {
            if (page.Visible) _ = RunAsync(inspect, "正在检查客户端插件包…");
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
        var lines = new List<string>();
        foreach (var item in states) lines.Add($"{item.Target.Title}：{DescribePackageState(item.State)}");
        lines.Add(ClientPluginUnlock.IsClientRunning()
            ? "客户端正在运行：切换前请完全退出客户端。"
            : "客户端未运行：可以直接切换。");
        if (patched && states.Any(item => item.State != "patched")) lines.Add("两个插件包状态不一致，关闭再开启可重新写入。");
        if (patched) lines.Add("补丁版在位：启动器若提示 1400015，关闭本开关即可写回官方原版。");
        return new(patched, true, string.Join("\n", lines));
    }

    internal static string DescribePackageState(string state) => state switch
    {
        "patched" => "补丁版（已替换）",
        "original" => "官方原版",
        "missing" => "插件包缺失",
        _ => "版本不匹配"
    };

    private static ClientUnlockPageState ToggleClientUnlock(bool target)
    {
        string? directory = ClientUnlockDirectory();
        if (directory is null) return MissingClientDirectory();

        bool current = ClientPluginUnlock.Inspect(directory).Any(item => item.State == "patched");
        if (ClientPluginUnlock.IsClientRunning())
            return new(current, true, "客户端正在运行。请完全退出 LeagueClient / LeagueClientUx / UxRender 后再切换。");

        var outcomes = target ? ClientPluginUnlock.Apply(directory) : ClientPluginUnlock.Restore(directory);
        var lines = outcomes.Select(item => $"{item.Title}：{item.Message}").ToList();
        bool ok = outcomes.All(item => item.Ok);
        if (target)
            lines.Add(ok ? "补丁已写入，重启客户端后生效。" : "写入未完成，请查看以上原因。");
        else
            lines.Add(ok ? "已写回官方原版，可以重新启动客户端。" : "还原未完成：若启动器仍报 1400015，请使用 WeGame 的游戏修复。");
        RuntimeDiagnostics.Report("选人页解锁", target ? "写入替换包" : "还原官方包", string.Join("；", lines));

        // 重新核对磁盘状态（包含部分成功的情形），但保留本次操作结果，不用状态刷新覆盖它。
        try
        {
            return new(ClientPluginUnlock.Inspect(directory).Any(item => item.State == "patched"), true, string.Join("\n", lines));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
            return new(current, false, string.Join("\n", lines) + "\n无法重新检查插件包，请重新打开此页：" + error.Message);
        }
    }
}
