using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Pengu;
using System.Diagnostics;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed partial class DownloadCenterForm : UserControl, IThemeAware
{
    private static readonly string[] Categories = ["助手更新", "游戏外换肤资源", "Pengu 视觉组件", "对局回放", "选人页解锁"];
    private static readonly string[] Icons = ["CloudDownloadOutlined", "SkinOutlined", "AppstoreOutlined", "PlayCircleOutlined", "UnlockOutlined"];
    private readonly AntdUI.Panel _sidebar = new() { Name = "DownloadCategories", Dock = DockStyle.Fill, Radius = 10, BorderWidth = 1, Padding = new Padding(12) };
    private readonly AntdUI.Panel _detail = new() { Name = "DownloadDetails", Dock = DockStyle.Fill, Radius = 10, BorderWidth = 1, Padding = new Padding(16) };
    private readonly System.Windows.Forms.Panel _content = new() { Dock = DockStyle.Fill };
    private readonly AntdUI.Label _title = new() { Dock = DockStyle.Top, Height = 48, Font = new Font(UiMetrics.FontFamily, 16, FontStyle.Bold) };
    private readonly AntdUI.Button[] _buttons = new AntdUI.Button[Categories.Length];
    private readonly Control?[] _pages = new Control?[Categories.Length];
    private readonly Func<Control>[] _factories;
    private readonly UiRequestScope _lifetime = new();
    private int _selected = -1;

    internal bool IsInstallingAppUpdate => _pages[(int)DownloadCategory.App] is AppDownloadsControl { IsInstalling: true };

    internal DownloadCenterForm(IUpdateReleaseService updates, IFileSkinResourceInstaller? skins, IPenguLocalLoaderService loader,
        IPenguPluginService plugin, IClientFeatureService features, Action resourcesInstalled, Task? penguInitialization = null,
        Task<PenguGiteeRelease?>? penguStartupCheck = null, Action<bool>? penguUpdateChanged = null,
        Action<string>? penguInstalled = null)
    {
        Name = "DownloadCenter";
        Dock = DockStyle.Fill;
        Font = new Font(UiMetrics.FontFamily, 10);
        Task<FileSkinResourceUpdate?>? initialSkinCheck = null;
        // The detail page reuses the sidebar's first check instead of fetching the manifest twice.
        Task<FileSkinResourceUpdate?> GetInitialSkinCheck(IFileSkinResourceInstaller installer) =>
            initialSkinCheck ??= CheckInitialSkinUpdateAsync(installer);
        async Task<FileSkinResourceUpdate?> CheckInitialSkinUpdateAsync(IFileSkinResourceInstaller installer)
        {
            var update = await installer.CheckForUpdatesAsync(_lifetime.Token);
            if (update is { CheckedOnline: true } && !IsDisposed)
                SetUpdateBadge(DownloadCategory.FileSkins, update.UpdateAvailable);
            return update;
        }

        _factories =
        [
            () => new AppDownloadsControl(updates),
            () => skins == null
                ? new AntdUI.Label { Text = "换肤资源下载组件不可用。", Dock = DockStyle.Top, Height = 42 }
                : new FileSkinDownloadControl(skins, resourcesInstalled, () => GetInitialSkinCheck(skins),
                    available => SetUpdateBadge(DownloadCategory.FileSkins, available)),
            () => CreatePenguPage(loader, plugin, penguInitialization, penguStartupCheck, available =>
            {
                SetPenguUpdateAvailable(available);
                penguUpdateChanged?.Invoke(available);
            }, penguInstalled),
            () => new ReplayDownloadsPage(features),
            () => CreateClientUnlockPage()
        ];

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new(SizeType.Absolute, 220));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        void FitSidebar()
        {
            int width = layout.ClientSize.Width - layout.Padding.Horizontal;
            int sidebar = Math.Clamp(width - WindowLayout.Px(layout, 590),
                WindowLayout.Px(layout, 184), WindowLayout.Px(layout, 230));
            layout.ColumnStyles[0].Width = Math.Min(sidebar, Math.Max(0, width) * .30f);
        }
        layout.ClientSizeChanged += (_, _) => FitSidebar();
        layout.DpiChangedAfterParent += (_, _) => FitSidebar();
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        _sidebar.Margin = new Padding(0, 0, 12, 0);
        _detail.Margin = Padding.Empty;
        var navigation = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true };
        for (int i = Categories.Length - 1; i >= 0; i--)
        {
            var category = (DownloadCategory)i;
            var button = new AntdUI.Button
            {
                Name = "DownloadCategory" + category, Text = Categories[i], IconSvg = Icons[i], TextAlign = ContentAlignment.MiddleLeft,
                Height = 44, Dock = DockStyle.Top, Radius = 8, AutoEllipsis = true
            };
            button.Click += (_, _) => SelectCategory(category);
            navigation.Controls.Add(button);
            _buttons[i] = button;
        }
        var heading = new AntdUI.Label { Text = "下载中心", Dock = DockStyle.Top, Height = 44, Font = new Font(UiMetrics.FontFamily, 13, FontStyle.Bold) };
        _sidebar.Controls.AddRange([navigation, heading]);
        _detail.Controls.AddRange([_content, _title]);
        layout.Controls.Add(_sidebar, 0, 0);
        layout.Controls.Add(_detail, 1, 0);
        Controls.Add(layout);
        FitSidebar();
        Load += async (_, _) =>
        {
            RefreshAppUpdateBadge();
            if (_selected < 0) SelectCategory(DownloadCategory.App);
            // 节能模式等用户打开换肤资源分类后再读取清单，两条路径共用同一次检查。
            if (skins == null || Program.GameMain?.HighPerformanceEnabled == false) return;
            var token = _lifetime.Token;
            try { await GetInitialSkinCheck(skins); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { RuntimeDiagnostics.Report("换肤资源", "检查失败", error.Message); }
        };
        AppUpdateChecker.AvailabilityChanged += OnAppUpdateAvailabilityChanged;
        Disposed += (_, _) =>
        {
            AppUpdateChecker.AvailabilityChanged -= OnAppUpdateAvailabilityChanged;
            _lifetime.Dispose();
        };
    }

    private void OnAppUpdateAvailabilityChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(RefreshAppUpdateBadge);
        else RefreshAppUpdateBadge();
    }

    private void RefreshAppUpdateBadge()
    {
        if (!IsDisposed) SetUpdateBadge(DownloadCategory.App, AppUpdateChecker.AvailableRelease != null);
    }

    private void SetUpdateBadge(DownloadCategory category, bool available)
    {
        var button = _buttons[(int)category];
        button.BadgeBack = Color.FromArgb(200, 70, 25);
        button.Badge = available ? "!" : null;
        button.AccessibleDescription = available ? UiLanguage.T("有更新") : null;
    }

    internal void SetPenguUpdateAvailable(bool available) =>
        _buttons[(int)DownloadCategory.Pengu].Text = available ? "Pengu 视觉组件 · 有更新" : Categories[(int)DownloadCategory.Pengu];

    internal void SelectCategory(DownloadCategory category, long? gameId = null)
    {
        int index = (int)category;
        if (_selected != index)
        {
            var page = _pages[index];
            if (page == null)
            {
                page = _factories[index]();
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                _pages[index] = page;
                _content.Controls.Add(page);
                UiTheme.Apply(page);
                ApplySurface(page, UiTheme.Palette);
                UiLanguage.Refresh(page);
            }
            if (_selected >= 0) _pages[_selected]!.Hide();
            _selected = index;
            _title.Text = UiLanguage.T(Categories[index]);
            ApplyCategoryStyles(UiTheme.Palette);
            page.Show();
            page.BringToFront();
        }
        if (_pages[index] is ReplayDownloadsPage replays && gameId is > 0)
            replays.SelectGame(gameId.Value);
    }

    internal static bool TryOpen(Control origin, DownloadCategory category, long? gameId = null)
    {
        Form? owner = origin.FindForm();
        while (owner != null && owner is not GameMain) owner = owner.Owner;
        var main = owner as GameMain ?? Program.GameMain;
        if (main is not { IsDisposed: false, Disposing: false, IsHandleCreated: true }) return false;
        main.ShowDownloadCenter(category, gameId);
        return true;
    }

    internal static FlowLayoutPanel Actions(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
        row.Controls.AddRange(controls);
        return row;
    }

    // AntdUI.Label 的 AutoSize 按最长一行定宽，窄屏需要先由容器定宽再测量行高。
    internal static void WrapDownloadText(AntdUI.Label label, int minimum)
    {
        label.TextMultiLine = true;
        void Fit()
        {
            int width = label.ClientSize.Width - label.Padding.Horizontal;
            if (width <= 0 || label.IsDisposed) return;
            int measured = TextRenderer.MeasureText(label.Text, label.Font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl).Height;
            int height = Math.Max(WindowLayout.Px(label, minimum),
                measured + label.Padding.Vertical + WindowLayout.Px(label, 6));
            if (label.Height != height) label.Height = height;
        }
        label.ClientSizeChanged += (_, _) => Fit();
        label.TextChanged += (_, _) => Fit();
        label.FontChanged += (_, _) => Fit();
        label.DpiChangedAfterParent += (_, _) => Fit();
        Fit();
    }

    // 顶部操作换行后，给下载进度和底部按钮保留可滚动的空间。
    internal static void FitDownloadViewport(UserControl page, Func<int> detailHeight)
    {
        page.AutoScroll = true;
        void Fit()
        {
            if (!page.Visible || page.IsDisposed || page.Disposing) return;
            int height = WindowLayout.Px(page, detailHeight());
            foreach (Control control in page.Controls)
                if (control.Visible && control.Dock is DockStyle.Top or DockStyle.Bottom)
                    height += control.Height;
            if (page.AutoScrollMinSize.Height != height) page.AutoScrollMinSize = new Size(0, height);
        }
        page.Layout += (_, _) => Fit();
        page.VisibleChanged += (_, _) => Fit();
        page.DpiChangedAfterParent += (_, _) => Fit();
        Fit();
    }

    internal static bool HasPenguUpdate(PreparedPenguLoader? installed, string? pluginVersion, PenguGiteeRelease latest) =>
        (installed != null && PenguGiteeReleases.ParseVersion(installed.ReleaseTag) == null) ||
        PenguGiteeReleases.IsUpdateAvailable(installed?.ReleaseTag, pluginVersion, latest);

    private static Control CreatePenguPage(IPenguLocalLoaderService loader, IPenguPluginService plugin, Task? initialization,
        Task<PenguGiteeRelease?>? startupCheck, Action<bool> updateChanged, Action<string>? installedSuccessfully)
    {
        var page = new UserControl { Dock = DockStyle.Fill };
        var lifetime = new UiRequestScope();
        var version = new AntdUI.Label { Name = "PenguDownloadVersion", Dock = DockStyle.Top };
        var status = new AntdUI.Label { Name = "PenguDownloadStatus", Dock = DockStyle.Top };
        WrapDownloadText(version, 80);
        WrapDownloadText(status, 54);
        var install = new AntdUI.Button { Name = "PenguDownloadInstall", Text = "从 Gitee 安装 / 更新", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Primary };
        var release = new AntdUI.Button { Text = "Gitee 发布页", AutoSize = true, Height = 38 };
        var refresh = new AntdUI.Button { Name = "PenguDownloadCheck", Text = "检查 Gitee 更新", AutoSize = true, Height = 38 };
        var restart = PenguClientRestart.CreateButton((message, success) =>
        {
            if (page.FindForm() is not { } host) status.Text = message;
            else if (success) UiMessage.success(host, message);
            else UiMessage.warn(host, message);
        });
        restart.Name = "PenguDownloadRestartClient";
        restart.Height = 38;
        var source = new DownloadLocationControl("PenguDownloadLocation", "Gitee Loader 安装包地址");
        var pluginSource = new DownloadLocationControl("PenguPluginDownloadLocation", "Gitee 视觉插件地址") { Visible = false };
        source.SetLocation(null, "检查 Gitee 发行版后显示");
        PenguGiteeRelease? available = null;
        bool checking = false;
        var directory = new DownloadLocationControl("PenguInstallLocation", "当前 Loader 目录", directory: true);
        var pluginDirectory = new DownloadLocationControl("PenguPluginLocation", "视觉插件目录", directory: true);
        PreparedPenguLoader? currentLoader = null;
        PenguPluginStatus? currentPlugin = null;
        var uninstall = new AntdUI.Button { Name = "PenguUninstall", Text = "卸载视觉插件", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Error };
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var content = new Panel { Dock = DockStyle.Top, AutoSize = true };
        content.Controls.AddRange([Actions(uninstall), pluginDirectory, directory, pluginSource, source, status, Actions(install, refresh, restart, release), version]);
        viewport.Controls.Add(content);
        page.Controls.Add(viewport);
        uninstall.Click += (_, _) =>
        {
            if (!DownloadLocationControl.Confirm(page, "卸载视觉插件",
                "移除 sc助手的视觉插件，保留 Loader、其他插件和视觉设置。已打开的 LOL 客户端需重启。")) return;
            try
            {
                plugin.Uninstall();
                status.Text = "视觉插件已卸载，重启 LOL 客户端后生效。";
            }
            catch (Exception error) { status.Text = "卸载未完成：" + error.Message; }
            RefreshVersion();
        };
        page.Load += async (_, _) =>
        {
            if (initialization is { IsCompleted: false })
            {
                status.Text = "首次安装正在后台进行…";
                install.Enabled = refresh.Enabled = restart.Enabled = false;
                try { await initialization; }
                catch (Exception ex) { if (!page.IsDisposed) status.Text = "首次安装未完成：" + ex.Message; }
                if (page.IsDisposed) return;
                refresh.Enabled = restart.Enabled = true;
            }
            await CheckReleaseAsync(startupCheck);
        };
        refresh.Click += async (_, _) => await CheckReleaseAsync();
        release.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo((available?.ReleasePageUrl ?? PenguGiteeReleases.ReleasePage)) { UseShellExecute = true }); }
            catch (Exception ex) { status.Text = "无法打开发布页：" + ex.Message; }
        };
        install.Click += async (_, _) =>
        {
            if (available is not { } selected || install.Loading || restart.Loading) return;
            RefreshVersion();
            install.Enabled = refresh.Enabled = uninstall.Enabled = restart.Enabled = false;
            install.Loading = true;
            status.Text = "正在从 Gitee 下载并校验视觉组件…";
            try
            {
                var previous = currentPlugin ?? plugin.Inspect();
                bool activate = !previous.Installed || currentLoader != null &&
                    PenguLoaderActivation.Read(Path.GetDirectoryName(currentLoader.CorePath)!).Activated == true;
                var prepared = await loader.InstallFromGiteeAsync(lifetime.Token, selected);
                if (page.IsDisposed) return;
                plugin.SelectDirectory(prepared.PluginsDirectory);
                plugin.Install();
                plugin.SetEnabled(!previous.Installed || previous.Enabled);
                installedSuccessfully?.Invoke(plugin.PluginsDirectory);

                string result = FinishInstallation(previous, prepared, activate);
                RefreshVersion();
                status.Text = result;
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
            catch (Exception ex) { if (!page.IsDisposed) { RefreshVersion(); status.Text = "安装未完成：" + ex.Message; } }
            finally
            {
                if (!page.IsDisposed)
                {
                    install.Loading = false;
                    install.Enabled = CanInstall();
                    refresh.Enabled = restart.Enabled = true;
                }
            }
        };
        page.Disposed += (_, _) => lifetime.Dispose();
        return page;

        string FinishInstallation(PenguPluginStatus previous, PreparedPenguLoader prepared, bool activate)
        {
            // 仅首次安装或原来已激活的 Loader 迁移时更新加载入口，保留其它 Loader 的注册。
            if (activate && (!previous.Installed ||
                !string.Equals(currentLoader?.CorePath, prepared.CorePath, StringComparison.OrdinalIgnoreCase)))
            {
                try { loader.SetActivated(true); }
                catch (Exception ex) { return UiLanguage.T("视觉组件已安装，但未能自动激活客户端加载：") + ex.Message; }
            }
            if (previous.Installed && !previous.Enabled) return "视觉组件已更新，视觉插件仍处于停用状态。";
            return activate
                ? UiLanguage.T("视觉组件安装完成，已激活客户端加载。若 LOL 客户端已打开，请完整退出并重启后生效。")
                : "视觉组件已更新，保留原有启用状态。可在视觉设置中激活客户端加载。";
        }

        async Task CheckReleaseAsync(Task<PenguGiteeRelease?>? existingCheck = null)
        {
            if (checking || page.IsDisposed) return;
            checking = true;
            install.Enabled = refresh.Enabled = false;
            available = null;
            source.SetLocation(null, "正在检查 Gitee 发行版…");
            pluginSource.Visible = false;
            RefreshVersion();
            status.Text = "正在检查 Gitee 发行版…";
            PenguGiteeRelease? latest = null;
            try
            {
                // 切换模式或进入对局会取消后台检查，用户打开此页时仍需正常取数。
                if (existingCheck != null) latest = await existingCheck.WaitAsync(lifetime.Token);
                latest ??= await loader.GetLatestReleaseAsync(lifetime.Token);
                if (page.IsDisposed) return;
                if (latest == null)
                {
                    source.SetLocation(null, "未取得下载地址");
                    status.Text = "自动检查 Gitee 更新失败，可手动重试。";
                    return;
                }
                available = latest;
                source.SetLocation(latest.DownloadUrl);
                pluginSource.SetLocation(latest.PluginDownloadUrl);
                pluginSource.Visible = !string.IsNullOrWhiteSpace(latest.PluginDownloadUrl);
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (page.IsDisposed) return;
                source.SetLocation(null, "未取得下载地址");
                status.Text = "检查 Gitee 发行版失败：" + ex.Message;
            }
            finally
            {
                checking = false;
                if (!page.IsDisposed)
                {
                    RefreshVersion();
                    install.Enabled = CanInstall();
                    if (latest != null) status.Text = DescribeRelease(latest);
                    refresh.Enabled = true;
                }
            }
        }

        bool CanInstall() => available != null && (available.PluginDownloadUrl != null ||
            !(PenguGiteeReleases.ParseVersion(currentLoader?.ReleaseTag) > PenguGiteeReleases.ParseVersion(available.Tag)));

        string DescribeRelease(PenguGiteeRelease latest)
        {
            if (currentLoader == null) return $"可从 Gitee 安装 {latest.Tag} 和视觉插件。";
            string? tag = currentLoader.ReleaseTag;
            if (PenguGiteeReleases.ParseVersion(tag) == null) return "检测到旧版组件，请从 Gitee 安装以接收后续更新。";
            if (PenguGiteeReleases.IsUpdateAvailable(tag, latest.Tag))
                return string.Format(UiLanguage.T("发现新版 {0}（当前 {1}）。"), latest.Tag, tag);
            if (!CanInstall()) return "当前安装包比 Gitee 提供的版本更新。";
            if (currentPlugin?.Installed != true) return "可从 Gitee 重新安装视觉插件。";
            if (PenguGiteeReleases.IsUpdateAvailable(tag, currentPlugin.Version, latest))
                return $"发现新版视觉插件 {latest.PluginVersion}（当前 {currentPlugin.Version ?? "未知版本"}），保留当前 Loader。";
            if (Version.TryParse(currentPlugin.Version, out var local) && Version.TryParse(latest.PluginVersion, out var remote) && local > remote)
                return "已安装的视觉插件比 Gitee 正式版更新，继续保留当前版本。";
            return "视觉组件已是最新版本，可从 Gitee 重新安装。";
        }

        void RefreshVersion()
        {
            directory.SetLocation(loader.SourceDirectory, "尚未安装 Loader");
            currentLoader = null;
            try { currentLoader = loader.Prepare(); }
            catch (Exception error) { directory.AccessibleDescription = error.Message; }

            currentPlugin = null;
            try { currentPlugin = plugin.Inspect(); }
            catch (Exception error) { pluginDirectory.AccessibleDescription = error.Message; }
            uninstall.Enabled = !checking && currentPlugin?.Installed == true;

            string missing = UiLanguage.T("未安装");
            string pending = UiLanguage.T(checking ? "正在查询" : "未获取");
            string localRelease = currentLoader == null ? missing : currentLoader.ReleaseTag ?? UiLanguage.T("旧版组件（待迁移）");
            string pluginVersion = currentPlugin?.Installed == true ? currentPlugin.Version ?? UiLanguage.T("未知版本") : missing;
            string remotePlugin = available == null ? pending : available.PluginVersion ?? UiLanguage.T("随 Loader 提供");
            version.Text = string.Join("\n",
                string.Format(UiLanguage.T("当前安装包：{0}    ·    Gitee 可安装：{1}"), localRelease, available?.Tag ?? pending),
                string.Format(UiLanguage.T("Loader 内核版本：{0}"), currentLoader?.Version ?? missing),
                string.Format(UiLanguage.T("已安装视觉插件：{0}    ·    Gitee 插件版本：{1}"), pluginVersion, remotePlugin));
            string? plugins = string.IsNullOrWhiteSpace(plugin.PluginsDirectory) ? currentLoader?.PluginsDirectory : plugin.PluginsDirectory;
            pluginDirectory.SetLocation(plugins == null ? null
                : Path.Combine(plugins, PenguPluginService.PluginId), "尚未配置视觉插件目录");
            if (available != null)
                updateChanged(HasPenguUpdate(currentLoader, currentPlugin?.Version, available));
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        _sidebar.Back = _detail.Back = palette.SurfaceRaised;
        _sidebar.BackColor = _detail.BackColor = palette.SurfaceRaised;
        ApplySurface(_sidebar, palette);
        ApplySurface(_detail, palette);
        ApplyCategoryStyles(palette);
        _sidebar.BorderColor = _detail.BorderColor = palette.Border;
        _title.ForeColor = palette.TextPrimary;
    }

    private void ApplyCategoryStyles(ThemePalette palette)
    {
        for (int i = 0; i < _buttons.Length; i++)
        {
            var button = _buttons[i];
            bool selected = i == _selected;
            button.Type = selected ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
            button.BackColor = selected ? palette.Accent : palette.SurfaceRaised;
            button.DefaultBack = palette.SurfaceRaised;
            button.DefaultBorderColor = palette.Border;
            button.ForeColor = selected ? Color.White : palette.TextPrimary;
            button.ForeHover = button.ForeActive = button.ForeColor;
        }
    }

    internal static void ApplySurface(Control root, ThemePalette palette)
    {
        if (root is UserControl or Panel or AntdUI.Label) root.BackColor = palette.SurfaceRaised;
        foreach (Control child in root.Controls) ApplySurface(child, palette);
    }
}

internal enum DownloadCategory { App, FileSkins, Pengu, Replays, ClientUnlock }
