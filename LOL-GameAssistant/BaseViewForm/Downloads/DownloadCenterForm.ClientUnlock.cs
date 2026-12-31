using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Pengu;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 下载中心 · 选人页解锁页。
/// 国服客户端（腾讯 / WeGame）和外服客户端（Riot 直营）分开处理：两套目录、两个开关、各自读写自己的插件包。
/// 开启 = 把两个插件包替换成补丁版；关闭 = 还原官方原版。
/// 客户端只在启动时加载插件包，所以写入/还原后都要重启客户端才会生效。
/// </summary>
internal sealed partial class DownloadCenterForm
{
    internal sealed record ClientUnlockPageState(bool Patched, bool CanToggle, string Message, string? Directory = null);

    private sealed record ClientUnlockTarget(PenguRegion Region, string Title, Func<string?> Resolve, string Missing, string Hint)
    {
        public string Key => Region == PenguRegion.China ? "cn" : "intl";
        public PenguRegionalLoader Loader => Region == PenguRegion.China ? PenguRegionalLoaders.China : PenguRegionalLoaders.International;
    }

    private static readonly ClientUnlockTarget ChinaClient = new(PenguRegion.China, "国服客户端（腾讯 / WeGame）", ChinaClientDirectory,
        "未检测到国服客户端目录，请在设置里确认游戏安装路径。",
        "优先启用 Pengu 插件层的运行时解锁；不可用时才回退到同尺寸插件包补丁。");

    private static Control CreateClientUnlockPage()
    {
        // 外服解锁已并入「外服换肤」开关：历史上被替换过的外服插件包在后台还原成官方原版。
        _ = Task.Run(RestoreLegacyForeignUnlock);
        var page = new Panel
        {
            Name = "ClientUnlockPage",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(14, 12, 14, 12)
        };
        var intro = new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 44,
            TextMultiLine = true,
            ForeColor = Color.FromArgb(132, 138, 150),
            Text = "优先使用运行时解锁，客户端插件包保持官方原版；仅在 Pengu 不可用时回退到同尺寸插件包补丁（字节数与官方一致、mtime 回填官方值）。"
        };
        var cards = new List<(Control Card, Action Refresh)>
        {
            BuildClientUnlockCard(ChinaClient)
        };
        // Dock.Top 后加的在上层：先放国服卡，再放外服说明，最后放页首说明。
        foreach (var item in cards) page.Controls.Add(item.Card);
        page.Controls.Add(BuildForeignUnlockNotice());
        page.Controls.Add(intro);
        WrapDownloadText(intro, 44);
        page.VisibleChanged += (_, _) =>
        {
            if (!page.Visible) return;
            foreach (var item in cards) item.Refresh();
        };
        return page;
    }

    /// <summary>外服解锁并入「外服换肤」后，历史遗留的外服 WAD 补丁包在这里还原成官方原版。</summary>
    private static void RestoreLegacyForeignUnlock()
    {
        try
        {
            if (ClientPluginUnlock.IsClientRunning()) return;
            var settings = Bootstrap.AppCompositionRoot.ApplicationSettingsStore.Load();
            string? directory = ClientPluginUnlock.ResolveClientDirectory(settings.ForeignSkinGamePath);
            if (directory is null) return;
            if (!ClientPluginUnlock.Inspect(directory).Any(item => item.State == "patched")) return;
            var outcomes = ClientPluginUnlock.Restore(directory);
            RuntimeDiagnostics.Report("选人页解锁", "外服遗留包还原",
                string.Join("；", outcomes.Select(item => item.Title + "：" + item.Message)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
        }
    }

    /// <summary>外服解锁已并入「外服换肤」开关：这里只说明，不再提供独立的 WAD 补丁开关。</summary>
    private static Control BuildForeignUnlockNotice()
    {
        var card = new AntdUI.Panel
        {
            Dock = DockStyle.Top,
            Radius = 14,
            Padding = new Padding(20, 14, 20, 14),
            BorderWidth = 1,
            Margin = new Padding(0, 0, 0, 12)
        };
        var body = new AntdUI.Label
        {
            Name = "ClientUnlockNotice_intl",
            Dock = DockStyle.Top,
            TextMultiLine = true,
            ForeColor = Color.FromArgb(132, 138, 150),
            Text = "外服客户端（Riot 直营）：选人页解锁已并入「高级功能 → 外服换肤」开关，不再单独替换客户端插件包。\r\n"
                + "打开外服换肤时会自动启用国际区 Pengu Loader 的插件层解锁（改写皮肤列表响应、拦截锁定皮肤点击），"
                + "客户端正在运行且处于大厅 / 结算时助手会请求一次重启；失败请以管理员身份运行助手。"
        };
        var title = new AntdUI.Label
        {
            Text = "外服客户端（Riot 直营）",
            Dock = DockStyle.Top,
            Height = 30,
            Font = new Font(UiMetrics.FontFamily, 13, FontStyle.Bold)
        };
        card.Controls.Add(body);
        card.Controls.Add(title);
        void Fit() => card.Height = title.Height + body.Height + card.Padding.Vertical + WindowLayout.Px(card, 6);
        body.SizeChanged += (_, _) => Fit();
        title.SizeChanged += (_, _) => Fit();
        WrapDownloadText(body, 60);
        WrapDownloadText(title, 30);
        Fit();
        return card;
    }

    private static (Control Card, Action Refresh) BuildClientUnlockCard(ClientUnlockTarget target)
    {
        var card = new AntdUI.Panel
        {
            Dock = DockStyle.Top,
            Radius = 14,
            Padding = new Padding(20, 14, 20, 14),
            BorderWidth = 1,
            Margin = new Padding(0, 0, 0, 12)
        };
        var title = new AntdUI.Label
        {
            Text = target.Title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(UiMetrics.FontFamily, 13, FontStyle.Bold)
        };
        var unlockSwitch = new AntdUI.Switch
        {
            Name = "ClientUnlockSwitch_" + target.Key,
            Width = 52,
            Height = 28,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 4, 8, 0),
            AutoCheck = false,
            Enabled = false
        };
        var head = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 36,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        head.Controls.Add(title, 0, 0);
        head.Controls.Add(unlockSwitch, 1, 0);

        var path = new AntdUI.Label
        {
            Name = "ClientUnlockPath_" + target.Key,
            Dock = DockStyle.Top,
            Height = 22,
            ForeColor = Color.FromArgb(132, 138, 150),
            Text = "正在检测客户端目录…"
        };
        var hint = new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 34,
            TextMultiLine = true,
            ForeColor = Color.FromArgb(132, 138, 150),
            Text = target.Hint
        };
        var status = new AntdUI.Label
        {
            Name = "ClientUnlockStatus_" + target.Key,
            Dock = DockStyle.Top,
            Height = 60,
            TextMultiLine = true,
            Text = "正在检查…"
        };
        card.Controls.Add(status);
        card.Controls.Add(hint);
        card.Controls.Add(path);
        card.Controls.Add(head);

        bool busy = false;
        bool checkedState = false;
        bool fitting = false;

        void Fit()
        {
            if (fitting || card.IsDisposed) return;
            fitting = true;
            try
            {
                int width = Math.Max(1, card.DisplayRectangle.Width);
                int titleWidth = Math.Max(1, width - (int)head.ColumnStyles[1].Width - title.Margin.Horizontal);
                head.Height = Math.Max(WindowLayout.Px(card, 36), Measure(title.Text, title.Font, titleWidth) + title.Margin.Vertical);
                hint.Height = Math.Max(WindowLayout.Px(card, 30), Measure(hint.Text, hint.Font, width));
                status.Height = Math.Max(WindowLayout.Px(card, 40), Measure(status.Text, status.Font, width));
                card.Height = card.Padding.Vertical + head.Height + path.Height + hint.Height + status.Height + WindowLayout.Px(card, 10);
            }
            finally { fitting = false; }
        }

        void Show(ClientUnlockPageState state)
        {
            checkedState = state.Patched;
            unlockSwitch.Checked = state.Patched;
            unlockSwitch.Enabled = state.CanToggle;
            path.Text = state.Directory ?? target.Missing;
            status.Text = state.Message;
            Fit();
        }

        void ShowText(string text)
        {
            status.Text = text;
            Fit();
        }

        async Task RefreshAsync()
        {
            if (busy || card.IsDisposed || card.Disposing) return;
            busy = true;
            unlockSwitch.Enabled = false;
            ShowText("正在检查客户端状态…");
            try
            {
                var state = await Task.Run(() => ReadClientUnlockState(target));
                if (!card.IsDisposed && !card.Disposing) Show(state);
            }
            catch (Exception error)
            {
                if (!card.IsDisposed && !card.Disposing) ShowText("检查失败：" + error.Message);
                RuntimeDiagnostics.WriteException(error);
            }
            finally { busy = false; }
        }

        unlockSwitch.Click += async (_, _) =>
        {
            if (busy || !unlockSwitch.Enabled) return;
            busy = true;
            unlockSwitch.Enabled = false;
            ShowText(checkedState ? "正在关闭并还原…" : "正在准备独立 Loader…");
            try
            {
                var state = await Task.Run(() => ToggleClientUnlock(target, !checkedState));
                if (!card.IsDisposed && !card.Disposing) Show(state);
            }
            catch (Exception error)
            {
                if (!card.IsDisposed && !card.Disposing) ShowText("操作失败：" + error.Message);
                RuntimeDiagnostics.WriteException(error);
            }
            finally
            {
                busy = false;
                if (!card.IsDisposed && !card.Disposing) unlockSwitch.Enabled = true;
            }
        };

        card.Resize += (_, _) => Fit();
        card.DpiChangedAfterParent += (_, _) => Fit();
        title.TextChanged += (_, _) => Fit();
        hint.TextChanged += (_, _) => Fit();
        Fit();
        return (card, () => _ = RefreshAsync());
    }

    private static int Measure(string text, Font font, int width) =>
        TextRenderer.MeasureText(text ?? "", font, new Size(Math.Max(120, width), 10000),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + 6;
    private static string? ChinaClientDirectory()
    {
        var settings = Bootstrap.AppCompositionRoot.ApplicationSettingsStore.Load();
        return ClientPluginUnlock.ResolveClientDirectory(settings.CslolGamePath)
            ?? ClientPluginUnlock.ResolveClientDirectory(settings.GameClientPath)
            ?? ClientPluginUnlock.ResolveClientDirectory(
                LOL_GameAssistant.Infrastructure.LeagueClient.LocalGameClientLauncher.ResolveExecutable(settings.GameClientPath) ?? "")
            ?? DetectChinaClient();
    }

    /// <summary>WeGame 安装根下逐个目录找 LeagueClient\Plugins（设置里没写路径时兜底）。</summary>
    private static string? DetectChinaClient()
    {
        foreach (string root in new[] { @"E:\WeGameApps", @"D:\WeGameApps", @"C:\WeGameApps" })
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string install in Directory.EnumerateDirectories(root))
                {
                    string client = Path.Combine(install, "LeagueClient");
                    if (Directory.Exists(Path.Combine(client, "Plugins"))) return client;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                RuntimeDiagnostics.WriteException(error);
            }
        }
        return null;
    }

    private static ClientUnlockPageState ReadClientUnlockState(ClientUnlockTarget target)
    {
        string? directory = target.Resolve();
        if (directory is null) return new(false, false, target.Missing);
        bool runtimeUnlock = false;
        try { runtimeUnlock = target.Loader.IsUnlockEnabled; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        var states = ClientPluginUnlock.Inspect(directory);
        bool patched = runtimeUnlock || states.Any(item => item.State == "patched");
        var lines = new List<string>
        {
            "插件包：" + string.Join("，", states.Select(item => item.Target.Title + " " + DescribePackageState(item.State))),
            runtimeUnlock ? "状态：运行时解锁已启用（Pengu 插件层），插件包保持官方原版"
                : patched ? "状态：补丁版在位（字节数与官方一致，mtime 已回填）" : "状态：官方原版"
        };
        bool running = ClientPluginUnlock.IsClientRunning();
        lines.Add(running ? "客户端正在运行：切换前请完全退出客户端。" : "客户端未运行：可以直接切换。");
        return new(patched, true, string.Join("\n", lines), directory);
    }

    private static ClientUnlockPageState ToggleClientUnlock(ClientUnlockTarget target, bool enabled)
    {
        string? directory = target.Resolve();
        if (directory is null) return new(false, false, target.Missing);
        if (ClientPluginUnlock.IsClientRunning())
            return new(ReadClientUnlockState(target).Patched, true,
                "客户端正在运行。请完全退出 LeagueClient / LeagueClientUx / UxRender 后再切换。", directory);
        if (enabled && TryEnableRuntimeUnlock(target, directory, out string runtimeMessage))
        {
            // 运行时解锁生效后，清理之前可能留下的 WAD 补丁，避免两套解锁叠在一起。
            if (ClientPluginUnlock.Inspect(directory).Any(item => item.State == "patched"))
            {
                var cleanup = ClientPluginUnlock.Restore(directory);
                if (cleanup.Any(item => !item.Ok))
                    runtimeMessage += "\n旧插件包补丁还原未完成：" + string.Join("；", cleanup.Where(item => !item.Ok).Select(item => item.Message));
            }
            RuntimeDiagnostics.Report("选人页解锁", (target.Key == "cn" ? "国服 " : "外服 ") + "启用运行时解锁", runtimeMessage);
            return new(true, true, runtimeMessage, directory);
        }
        if (!enabled)
        {
            try { target.Loader.SetUnlock(false, out _); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        var outcomes = enabled ? ClientPluginUnlock.Apply(directory) : ClientPluginUnlock.Restore(directory);
        var lines = outcomes.Select(item => $"{item.Title}：{item.Message}").ToList();
        bool ok = outcomes.All(item => item.Ok);
        if (enabled)
        {
            lines.Add(ok
                ? "补丁已写入：文件字节数与官方一致、mtime 回填官方值，启动器快检放行；重启客户端后生效。"
                : "写入未完成，请查看以上原因。");
        }
        else
        {
            lines.Add(ok ? "已写回官方原版，可以重新启动客户端。" : "还原未完成：启动器仍报错时请使用游戏修复。");
        }
        RuntimeDiagnostics.Report("选人页解锁", (target.Key == "cn" ? "国服 " : "外服 ") + (enabled ? "写入替换包" : "还原官方包"),
            string.Join("；", lines));
        try
        {
            return new(ClientPluginUnlock.Inspect(directory).Any(item => item.State == "patched"), true,
                string.Join("\n", lines), directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
            return new(enabled, false, string.Join("\n", lines) + "\n无法重新检查插件包：" + error.Message, directory);
        }
    }

    private static bool TryEnableRuntimeUnlock(ClientUnlockTarget target, string directory, out string message)
    {
        try
        {
            PenguRegionalLoader loader = target.Loader;
            if (!loader.EnsurePrepared(out message)) return false;
            if (loader.Activation.Activated != true && !loader.TryActivate(directory, out message)) return false;
            if (!loader.SetUnlock(true, out message)) return false;
            message = "已启用运行时解锁（Pengu 插件层），插件包保持官方原版；重启客户端后生效。";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Security.SecurityException or ArgumentException)
        {
            message = "运行时解锁不可用：" + error.Message;
            return false;
        }
    }
    internal static string DescribePackageState(string state) => state switch
    {
        "patched" => "补丁版（已替换）",
        "original" => "官方原版",
        "missing" => "插件包缺失",
        _ => "版本不匹配"
    };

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
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, WrapContents = false };
        row.Controls.Add(new AntdUI.Label { Text = "解锁选人页皮肤与炫彩", Width = 260, Height = 34 });
        row.Controls.Add(unlockSwitch);
        card.Controls.Add(status);
        card.Controls.Add(row);
        card.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 88,
            TextMultiLine = true,
            Text = "开启：把选人页插件包替换成补丁版；关闭：写回官方原版。客户端运行时不能切换。"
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
            if (busy || page.IsDisposed || page.Disposing) return;
            busy = true;
            unlockSwitch.Enabled = false;
            status.Text = pending;
            try
            {
                var state = await Task.Run(operation);
                checkedState = state.Patched;
                if (!page.IsDisposed && !page.Disposing) status.Text = state.Message;
                if (!page.IsDisposed && !page.Disposing)
                {
                    unlockSwitch.Checked = state.Patched;
                    unlockSwitch.Enabled = state.CanToggle;
                }
            }
            catch (Exception error)
            {
                if (!page.IsDisposed && !page.Disposing) status.Text = "操作失败：" + error.Message;
                RuntimeDiagnostics.WriteException(error);
            }
            finally { busy = false; }
        }

        unlockSwitch.Click += (_, _) =>
        {
            if (page.Visible && unlockSwitch.Enabled)
                _ = RunAsync(() => toggle(!checkedState), checkedState ? "正在还原官方原版…" : "正在写入补丁…");
        };
        page.VisibleChanged += (_, _) =>
        {
            if (page.Visible) _ = RunAsync(inspect, "正在检查客户端插件包…");
        };
        return page;
    }
}
