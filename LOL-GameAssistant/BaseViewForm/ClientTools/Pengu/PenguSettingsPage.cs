using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Pengu;
using static LOL_GameAssistant.BaseViewForm.ClientToolControls;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class PenguSettingsPage : UserControl, IThemeAware
{
    private readonly AntdUI.Label _feedback = new() { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(12, 7, 12, 0) };
    private readonly Control _card;
    private readonly UiToolTip _tip = new() { AutoPopDelay = 16000, InitialDelay = 320, ReshowDelay = 120, ShowAlways = true };

    public PenguSettingsPage(IPenguPluginService plugin, IPenguLocalLoaderService loader, Func<Control, bool>? confirmUninstall = null)
    {
        Name = "penguSettingsPage";
        var viewport = new AntdUI.Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 0, 8, 0), Radius = 0 };
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Padding = new Padding(12)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _card = CreatePenguPluginCard(plugin, loader, confirmUninstall ?? (origin => DownloadLocationControl.Confirm(origin,
            UiLanguage.T("卸载视觉插件"), UiLanguage.T("此操作将删除插件文件、视觉设置及导入的壁纸，保留 Loader 和其他插件。请先完全退出 LOL 客户端。"))));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, _card.Height + 12));
        content.Controls.Add(_card, 0, 0);
        viewport.Controls.Add(content);
        Controls.Add(viewport);
        Controls.Add(_feedback);
        Disposed += (_, _) => _tip.Dispose();
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        _card.BackColor = palette.SurfaceRaised;
        _card.ForeColor = palette.TextPrimary;
        _feedback.BackColor = palette.Surface;
        _feedback.ForeColor = palette.TextSecondary;
    }

    private void SetStatus(string text, bool success)
    {
        _feedback.Text = text;
        _feedback.ForeColor = success ? Color.FromArgb(42, 125, 74) : Color.FromArgb(190, 55, 55);
    }

    private Control CreatePenguPluginCard(IPenguPluginService plugin, IPenguLocalLoaderService loader, Func<Control, bool> confirmUninstall)
    {
        var settingsService = new PenguVisualSettingsService(() => plugin.PluginsDirectory);
        var clientOptions = new PenguClientOptionsService(() => Path.Combine(Path.GetDirectoryName(loader.Prepare().CorePath)!, "config"));
        PenguPluginStatusForm? checkWindow = null;
        var card = Card("客户端视觉插件（Pengu）", 610, out FlowLayoutPanel body);
        var status = Caption("", 650);
        status.TextMultiLine = true;
        status.Height = 80;
        var enabled = new AntdUI.Checkbox { Text = "启用视觉功能", AutoSize = true, Checked = true };
        var badges = new AntdUI.Checkbox { Text = "英雄评级", AutoSize = true, Checked = true };
        var players = new AntdUI.Checkbox { Text = "开黑 / KDA / 胜率", AutoSize = true, Checked = true };
        var counters = new AntdUI.Checkbox { Text = "英雄克制", AutoSize = true, Checked = true };
        var unlock = new AntdUI.Checkbox { Text = "解锁未拥有皮肤", AutoSize = true, Checked = true };
        var navigation = new AntdUI.Checkbox { Text = "隐藏客户端导航", AutoSize = true };
        var wallpaperEnabled = new AntdUI.Checkbox { Text = "启用壁纸", AutoSize = true, Checked = true };
        var optimized = new AntdUI.Checkbox { Text = "客户端优化", AutoSize = true };
        var lowSpec = new AntdUI.Checkbox { Text = "低配模式", AutoSize = true };
        var silent = new AntdUI.Checkbox { Text = "静默模式", AutoSize = true };
        var riotApi = new AntdUI.Checkbox { Text = "Riot Client API", AutoSize = true };
        var insecure = new AntdUI.Checkbox { Text = "不安全模式", AutoSize = true };
        _tip.SetToolTip(optimized, "调整客户端浏览器的后台调度，关闭部分统计、组件更新等后台功能。实际效果因设备而异。\n自动保存，重启 LOL 客户端后生效。");
        _tip.SetToolTip(lowSpec, "减少客户端界面过渡动画，关闭平滑滚动，并开启客户端低配设置，适合希望减少界面特效的设备。\n自动保存，重启 LOL 客户端后生效。");
        _tip.SetToolTip(silent, "抑制客户端自动激活和置顶，减少窗口抢占焦点；对局结束后可能需要手动切回客户端。此选项用于窗口行为，不控制音量。\n自动保存，重启 LOL 客户端后生效。");
        _tip.SetToolTip(unlock, "插件层解锁：改写皮肤列表响应、拦截锁按钮点击并上报选肤意图。\n外服这条解锁由「外服换肤」开关自动打开；国服仍可在下载中心「选人页解锁」用 WAD 通道单独开关。关掉这里后，换肤意图仍来自会话与日志通道。\n自动保存：点击拦截立即生效，皮肤列表改写从下次进入选人页起生效。");
        bool loadingSettings = true;
        bool updatingImage = false;
        var saveDelay = new System.Windows.Forms.Timer { Interval = 600 };
        var mode = CreateSelect(180);
        AddSelectItems(mode, "自动识别", "峡谷 / 排位", "极地大乱斗", "斗魂竞技场", "无限火力");
        mode.SelectedIndex = 0;
        var wallpaper = Input("图片直链，或选择本地图片", 620, "");
        wallpaper.Name = "penguWallpaper";
        var imageName = Caption("未设置壁纸", 620);
        string selectedName = "";
        string refreshNonce = "";
        var uninstall = new AntdUI.Button
        {
            Name = "penguUninstall", Text = "卸载视觉插件", AutoSize = true, Height = 32,
            Margin = new Padding(4), Padding = new Padding(9, 2, 9, 2), Type = AntdUI.TTypeMini.Error, Enabled = false
        };
        var visualControls = new List<Control> { enabled, badges, players, counters, unlock, navigation, wallpaperEnabled, mode, wallpaper };
        var nativeControls = new[] { optimized, lowSpec, silent, riotApi, insecure };
        string? displayedDirectory = null;
        bool installed = false;
        void Refresh(bool reload = false)
        {
            var state = plugin.Inspect();
            status.Text = state.Installed ? state.Message : "请前往下载中心，从 Gitee 安装 Pengu 视觉组件。";
            bool changed = displayedDirectory != plugin.PluginsDirectory || installed != state.Installed;
            displayedDirectory = plugin.PluginsDirectory;
            installed = state.Installed;
            uninstall.Enabled = installed;
            foreach (Control control in visualControls) control.Enabled = installed;
            foreach (Control control in nativeControls) control.Enabled = installed;
            if (changed || reload) ReadSettings();
        }
        void Run(Action action, string message)
        {
            try { action(); Refresh(); SetStatus(message, true); }
            catch (PenguLoaderConflictException error)
            {
                SetStatus(PenguLoaderConflictException.Summary, false);
                MessageBox.Show(FindForm(), error.Message, "客户端加载冲突", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception error) { status.Text = error.Message; SetStatus(error.Message, false); }
        }
        PenguVisualSettings Values() => new()
        {
            Enabled = enabled.Checked,
            ShowBadges = badges.Checked,
            ShowPlayerStats = players.Checked,
            ShowCounters = counters.Checked,
            UnlockLockedSkins = unlock.Checked,
            HideNavigation = navigation.Checked,
            WallpaperEnabled = wallpaperEnabled.Checked,
            TierMode = new[] { "auto", "ranked", "aram", "arena", "urf" }[Math.Clamp(mode.SelectedIndex, 0, 4)],
            WallpaperUrl = wallpaper.Text,
            WallpaperName = selectedName,
            RefreshNonce = refreshNonce
        };
        void ActivateInstalledPlugin()
        {
            // 这里只启用已经安装好的发行版，安装和修复统一从下载中心进行。
            PreparedPenguLoader? prepared = null;
            try { prepared = loader.Prepare(); }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { RuntimeDiagnostics.WriteException(error); }
            if (prepared == null || PenguGiteeReleases.ParseVersion(prepared.ReleaseTag) == null || !plugin.Inspect().Installed ||
                !string.Equals(prepared.PluginsDirectory, plugin.PluginsDirectory, StringComparison.OrdinalIgnoreCase))
            {
                DownloadCenterForm.TryOpen(this, DownloadCategory.Pengu);
                throw new InvalidOperationException("请先在下载中心从 Gitee 安装或修复 Pengu 视觉组件。");
            }
            plugin.SetEnabled(true);
            loader.SetActivated(true, replaceLocalPengu: true);
        }
        void ReadSettings()
        {
            bool previousLoading = loadingSettings;
            loadingSettings = true;
            try
            {
                var settings = installed ? settingsService.Read() : new PenguVisualSettings();
                refreshNonce = settings.RefreshNonce;
                enabled.Checked = settings.Enabled; badges.Checked = settings.ShowBadges;
                players.Checked = settings.ShowPlayerStats; counters.Checked = settings.ShowCounters; navigation.Checked = settings.HideNavigation;
                unlock.Checked = settings.UnlockLockedSkins;
                wallpaperEnabled.Checked = settings.WallpaperEnabled;
                mode.SelectedIndex = Array.IndexOf(new[] { "auto", "ranked", "aram", "arena", "urf" }, settings.TierMode);
                wallpaper.Text = settings.WallpaperUrl; selectedName = settings.WallpaperName;
                imageName.Text = selectedName.Length > 0 ? selectedName : "";
                var native = installed && plugin.PluginsDirectory.Length > 0 ? clientOptions.Read() : new PenguClientOptions();
                optimized.Checked = native.OptimizedClient; lowSpec.Checked = native.LowSpecMode;
                silent.Checked = native.SilentMode; riotApi.Checked = native.RiotClientApi; insecure.Checked = native.InsecureMode;
            }
            finally { loadingSettings = previousLoading; }
        }
        void SaveNow()
        {
            saveDelay.Stop();
            if (loadingSettings || updatingImage || !installed) return;
            Run(() =>
            {
                if (!plugin.Inspect().Installed)
                    throw new InvalidOperationException("视觉插件已卸载，未保存设置。");
                settingsService.Save(Values());
            }, "视觉设置已更新。");
        }

        body.Controls.Add(Button("从 Gitee 安装 / 更新", (_, _) => DownloadCenterForm.TryOpen(this, DownloadCategory.Pengu)));
        body.Controls.Add(Button("激活客户端加载", (_, _) => Run(ActivateInstalledPlugin,
            "已激活，请重启 LOL 客户端。此后直接从本软件控制视觉功能。")));
        body.Controls.Add(Button("停用客户端加载", (_, _) => Run(() => loader.SetActivated(false), "已停用加载入口，下次启动客户端生效。")));
        uninstall.Click += (_, _) =>
        {
            if (!confirmUninstall(this)) return;
            saveDelay.Stop();
            Run(() =>
            {
                plugin.Uninstall(deletePluginData: true);
                if (checkWindow is { IsDisposed: false }) checkWindow.Close();
            }, UiLanguage.T("已卸载视觉插件并删除其设置与导入的壁纸。"));
        };
        body.Controls.Add(uninstall);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(Button("检查加载状态", (_, _) => Run(() =>
        {
            if (checkWindow is { IsDisposed: false }) { checkWindow.Activate(); return; }
            checkWindow = new PenguPluginStatusForm(plugin, message => { if (!status.IsDisposed) status.Text = message; });
            checkWindow.Show(FindForm());
        }, "正在检查视觉组件加载状态。")));
        var restart = PenguClientRestart.CreateButton(SetStatus);
        _tip.SetToolTip(restart, UiLanguage.T("通过 LOL 客户端重启界面。匹配、选人或对局期间不可用。"));
        body.Controls.Add(restart);
        body.SetFlowBreak(restart, true);
        body.Controls.Add(enabled); body.Controls.Add(badges); body.Controls.Add(players); body.Controls.Add(counters);
        body.Controls.Add(unlock);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(navigation); body.Controls.Add(FieldLabel("评级模式")); body.Controls.Add(mode);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(optimized); body.Controls.Add(lowSpec); body.Controls.Add(silent);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(riotApi); body.Controls.Add(insecure);
        body.SetFlowBreak(body.Controls[^1], true);
        var notice = Caption("以上五项自动保存，重启 LOL 客户端生效；不安全模式会关闭网页安全限制。", 650);
        notice.TextMultiLine = true;
        body.Controls.Add(notice);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(wallpaperEnabled);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(wallpaper);
        body.SetFlowBreak(body.Controls[^1], true);
        var pickImage = Button("选择本地图片", (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = "选择客户端壁纸", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*" };
            if (picker.ShowDialog(FindForm()) != DialogResult.OK) return;
            Run(() =>
            {
                var settings = settingsService.ImportWallpaper(picker.FileName, Values());
                updatingImage = true;
                try { wallpaper.Text = settings.WallpaperUrl; selectedName = settings.WallpaperName; wallpaperEnabled.Checked = true; }
                finally { updatingImage = false; }
                imageName.Text = selectedName;
                settingsService.Save(Values());
            }, "壁纸已更新。");
        });
        body.Controls.Add(pickImage); visualControls.Add(pickImage);
        var clearImage = Button("清除壁纸", (_, _) =>
        {
            updatingImage = true;
            try { wallpaper.Text = ""; selectedName = ""; imageName.Text = ""; }
            finally { updatingImage = false; }
            SaveNow();
        });
        body.Controls.Add(clearImage); visualControls.Add(clearImage);
        body.SetFlowBreak(body.Controls[^1], true);
        var refreshData = Button("刷新视觉数据", (_, _) => Run(() =>
        {
            refreshNonce = Guid.NewGuid().ToString("N"); settingsService.Save(Values());
        }, "已发送刷新请求，客户端加载后会重新获取数据并重试壁纸。"));
        body.Controls.Add(refreshData); visualControls.Add(refreshData);
        var reset = Button("恢复默认视觉", (_, _) => Run(() => { settingsService.Save(new()); ReadSettings(); }, "已恢复默认视觉设置。"));
        body.Controls.Add(reset); visualControls.Add(reset);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(imageName);
        body.SetFlowBreak(body.Controls[^1], true);
        body.Controls.Add(status);
        // Reflow the four wide rows and let the outer viewport scroll vertically.
        int lastWidth = 0;
        void FitRows()
        {
            int width = body.ClientSize.Width - body.Padding.Horizontal;
            if (width < 80 || width == lastWidth) return;
            lastWidth = width;
            body.SuspendLayout();
            foreach (Control row in new Control[] { notice, wallpaper, imageName, status })
                row.Width = Math.Min(body.LogicalToDeviceUnits(row == notice || row == status ? 650 : 620),
                    width - row.Margin.Horizontal);
            notice.Height = body.LogicalToDeviceUnits(width < body.LogicalToDeviceUnits(500) ? 64 : 42);
            body.ResumeLayout(true);
        }
        body.ClientSizeChanged += (_, _) => FitRows();
        body.DpiChangedAfterParent += (_, _) => { lastWidth = 0; FitRows(); };
        card.VisibleChanged += (_, _) => { if (card.Visible) { lastWidth = 0; FitRows(); } };
        void RefreshSafely(bool reload = false)
        {
            try { Refresh(reload); }
            catch (Exception error) { status.Text = error.Message; }
        }
        RefreshSafely(reload: true);
        loadingSettings = false;
        card.VisibleChanged += (_, _) =>
        {
            if (card.Visible) RefreshSafely(reload: true);
        };
        foreach (var option in new[] { enabled, badges, players, counters, unlock, navigation, wallpaperEnabled }) option.CheckedChanged += (_, _) => SaveNow();
        foreach (var option in nativeControls) option.CheckedChanged += (_, _) =>
        {
            if (loadingSettings || !installed) return;
            try
            {
                clientOptions.Save(new()
                {
                    OptimizedClient = optimized.Checked,
                    LowSpecMode = lowSpec.Checked,
                    SilentMode = silent.Checked,
                    RiotClientApi = riotApi.Checked,
                    InsecureMode = insecure.Checked
                });
                SetStatus("客户端选项已保存，重启 LOL 客户端后生效。", true);
            }
            catch (Exception error)
            {
                SetStatus(error.Message, false);
                try { ReadSettings(); } catch { /* Keep the save error visible if the source is unavailable. */ }
            }
        };
        mode.SelectedIndexChanged += (_, _) => SaveNow();
        wallpaper.TextChanged += (_, _) =>
        {
            if (loadingSettings || updatingImage || !installed) return;
            selectedName = ""; imageName.Text = "";
            saveDelay.Stop(); saveDelay.Start();
        };
        saveDelay.Tick += (_, _) => SaveNow();
        wallpaper.Leave += (_, _) => { if (saveDelay.Enabled) SaveNow(); };
        var refresh = new System.Windows.Forms.Timer { Interval = 3000 };
        refresh.Tick += (_, _) => { if (card.Visible) RefreshSafely(); };
        refresh.Start();
        card.Disposed += (_, _) => { refresh.Dispose(); saveDelay.Dispose(); if (checkWindow is { IsDisposed: false }) checkWindow.Close(); };
        return card;
    }
}
