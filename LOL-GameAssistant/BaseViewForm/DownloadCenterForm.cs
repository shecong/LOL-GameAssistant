using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.Pengu;
using System.Diagnostics;

namespace LOL_GameAssistant.BaseViewForm;

internal enum DownloadCategory { App, FileSkins, Pengu, Replays, ClientUnlock }

internal sealed partial class DownloadCenterForm : UserControl, IThemeAware
{
    private static readonly string[] Categories = ["助手更新", "游戏外换肤资源", "Pengu 视觉组件", "对局回放", "客户端解锁"];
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
        Task<PenguGiteeRelease?>? penguStartupCheck = null, Action<bool>? penguUpdateChanged = null)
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
            }),
            () => new ReplayDownloadsPage(features),
            () => CreateClientUnlockPage()
        ];

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new(SizeType.Absolute, 220));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.SizeChanged += (_, _) =>
            layout.ColumnStyles[0].Width = Math.Min(230 * DeviceDpi / 96f, layout.ClientSize.Width * .30f);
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
        Load += async (_, _) =>
        {
            RefreshAppUpdateBadge();
            if (_selected < 0) SelectCategory(DownloadCategory.App);
            if (skins == null) return;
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

    private static Control CreatePenguPage(IPenguLocalLoaderService loader, IPenguPluginService plugin, Task? initialization,
        Task<PenguGiteeRelease?>? startupCheck, Action<bool> updateChanged)
    {
        var page = new UserControl { Dock = DockStyle.Fill };
        var lifetime = new UiRequestScope();
        var version = new AntdUI.Label { Name = "PenguDownloadVersion", Dock = DockStyle.Top, Height = 68, TextMultiLine = true };
        var status = new AntdUI.Label { Name = "PenguDownloadStatus", Dock = DockStyle.Top, Height = 96, TextMultiLine = true };
        var install = new AntdUI.Button { Name = "PenguDownloadInstall", Text = "从 Gitee 安装 / 更新", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Primary };
        var release = new AntdUI.Button { Text = "Gitee 发布页", AutoSize = true, Height = 38 };
        var refresh = new AntdUI.Button { Name = "PenguDownloadCheck", Text = "检查 Gitee 更新", AutoSize = true, Height = 38 };
        var source = new DownloadLocationControl("PenguDownloadLocation", "Gitee 安装包地址");
        source.SetLocation(null, "检查 Gitee 发行版后显示");
        PenguGiteeRelease? available = null;
        bool checking = false;
        var directory = new DownloadLocationControl("PenguInstallLocation", "当前 Loader 目录", directory: true);
        var pluginDirectory = new DownloadLocationControl("PenguPluginLocation", "视觉插件目录", directory: true);
        PreparedPenguLoader? currentLoader = null;
        var uninstall = new AntdUI.Button { Name = "PenguUninstall", Text = "卸载视觉插件", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Error };
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var content = new Panel { Dock = DockStyle.Top, AutoSize = true };
        content.Controls.AddRange([Actions(uninstall), pluginDirectory, directory, source, status, Actions(install, refresh, release), version]);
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
                install.Enabled = refresh.Enabled = false;
                try { await initialization; }
                catch (Exception ex) { if (!page.IsDisposed) status.Text = "首次安装未完成：" + ex.Message; }
                if (page.IsDisposed) return;
                refresh.Enabled = true;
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
            if (available is not { } selected) return;
            RefreshVersion();
            string previousDirectory = loader.SourceDirectory;
            bool previouslyInstalled = currentLoader != null;
            install.Enabled = refresh.Enabled = uninstall.Enabled = false;
            install.Loading = true;
            status.Text = "正在从 Gitee 下载并校验视觉组件…";
            try
            {
                var prepared = await loader.InstallFromGiteeAsync(lifetime.Token, selected);
                if (page.IsDisposed) return;
                plugin.SelectDirectory(prepared.PluginsDirectory);
                plugin.Install();
                plugin.SetEnabled(true);
                RefreshVersion();
                bool switched = !Path.TrimEndingDirectorySeparator(previousDirectory)
                    .Equals(Path.TrimEndingDirectorySeparator(loader.SourceDirectory), StringComparison.OrdinalIgnoreCase);
                status.Text = switched ? "已切换 Loader 目录并安装视觉插件。请在客户端工具中激活加载，然后重启 LOL 客户端。"
                    : previouslyInstalled ? "已复用当前 Loader 目录，视觉插件已刷新。重启 LOL 客户端后生效。"
                    : "已安装 Loader 和视觉插件。请在客户端工具中激活加载，然后重启 LOL 客户端。";
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
            catch (Exception ex) { if (!page.IsDisposed) { RefreshVersion(); status.Text = "安装未完成：" + ex.Message; } }
            finally
            {
                if (!page.IsDisposed)
                {
                    install.Loading = false;
                    install.Enabled = available != null;
                    refresh.Enabled = true;
                }
            }
        };
        page.Disposed += (_, _) => lifetime.Dispose();
        return page;

        async Task CheckReleaseAsync(Task<PenguGiteeRelease?>? existingCheck = null)
        {
            if (checking || page.IsDisposed) return;
            checking = true;
            install.Enabled = refresh.Enabled = false;
            if (available == null) source.SetLocation(null, "正在检查 Gitee 发行版…");
            RefreshVersion();
            status.Text = "正在检查 Gitee 发行版…";
            PenguGiteeRelease? latest = null;
            try
            {
                latest = existingCheck == null ? await loader.GetLatestReleaseAsync(lifetime.Token) : await existingCheck;
                if (page.IsDisposed) return;
                if (latest == null)
                {
                    source.SetLocation(null, "未取得下载地址");
                    status.Text = "自动检查 Gitee 更新失败，可手动重试。";
                    return;
                }
                available = latest;
                source.SetLocation(latest.DownloadUrl);
            }
            catch (OperationCanceledException) when (lifetime.Token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (page.IsDisposed) return;
                if (available == null) source.SetLocation(null, "未取得下载地址");
                status.Text = "检查 Gitee 发行版失败：" + ex.Message;
            }
            finally
            {
                checking = false;
                if (!page.IsDisposed)
                {
                    RefreshVersion();
                    var installedTag = currentLoader?.ReleaseTag;
                    var installed = PenguGiteeReleases.ParseVersion(installedTag);
                    install.Enabled = available != null && !(installed > PenguGiteeReleases.ParseVersion(available.Tag));
                    if (latest != null)
                    {
                        var found = PenguGiteeReleases.ParseVersion(latest.Tag);
                        status.Text = PenguGiteeReleases.IsUpdateAvailable(installedTag, latest.Tag)
                            ? string.Format(UiLanguage.T("发现新版 {0}（当前 {1}）。"), latest.Tag, installedTag)
                            : installed == found ? "当前 Loader 已是 Gitee 正式版，可刷新视觉插件。"
                            : installed > found ? "当前安装包比 Gitee 提供的版本更新。"
                            : $"Gitee 提供 {latest.Tag}。";
                    }
                    refresh.Enabled = true;
                }
            }
        }

        void RefreshVersion()
        {
            directory.SetLocation(loader.SourceDirectory, "尚未选择安装目录");
            currentLoader = null;
            try { currentLoader = loader.Prepare(); }
            catch (Exception error) { directory.AccessibleDescription = error.Message; }

            PenguPluginStatus? installed = null;
            try { installed = plugin.Inspect(); }
            catch (Exception error) { pluginDirectory.AccessibleDescription = error.Message; }
            uninstall.Enabled = installed?.Installed == true;

            string localRelease = currentLoader == null ? "未安装"
                : currentLoader.ReleaseTag ?? "本地组件";
            string pluginVersion = installed?.Installed == true ? installed.Version ?? "未知版本" : "未安装";
            version.Text = $"当前安装包：{localRelease}    ·    Gitee 可安装：{available?.Tag ?? (checking ? "正在查询" : "未获取")}\n"
                + $"Loader 内核版本：{currentLoader?.Version ?? "未安装"}    ·    已安装视觉插件：{pluginVersion}";
            string? plugins = string.IsNullOrWhiteSpace(plugin.PluginsDirectory) ? currentLoader?.PluginsDirectory : plugin.PluginsDirectory;
            pluginDirectory.SetLocation(plugins == null ? null
                : Path.Combine(plugins, PenguPluginService.PluginId), "尚未配置视觉插件目录");
            if (available != null)
                updateChanged(PenguGiteeReleases.IsUpdateAvailable(currentLoader?.ReleaseTag, available.Tag));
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

internal sealed class AppDownloadsControl : UserControl
{
    private readonly IUpdateReleaseService _updates;
    private readonly UiRequestScope _lifetime = new();
    private readonly AntdUI.Label _status = new() { Name = "AppDownloadVersion", Dock = DockStyle.Top, Height = 48, TextMultiLine = true };
    private readonly AntdUI.Button _check = new() { Name = "AppDownloadCheck", Text = "检查更新", Height = 38, AutoSize = true };
    private readonly Panel _transferHost = new() { Dock = DockStyle.Fill };
    private readonly DownloadLocationControl _releaseLocation = new("AppReleaseLocation", "助手下载安装地址");
    private readonly DownloadLocationControl _installLocation = new("AppInstallLocation", "当前安装目录", directory: true);
    private UpdateRelease? _shown;
    private AppUpdateTransferControl? _transfer;
    private bool _checking;

    internal bool IsInstalling => _transfer?.IsInstalling == true;

    internal AppDownloadsControl(IUpdateReleaseService updates)
    {
        _updates = updates;
        Dock = DockStyle.Fill;
        var uninstall = new AntdUI.Button { Name = "AppUninstall", Text = "卸载助手", AutoSize = true, Height = 38, Type = AntdUI.TTypeMini.Error };
        var maintenance = DownloadCenterForm.Actions(uninstall);
        Controls.AddRange([_transferHost, _releaseLocation, _installLocation, DownloadCenterForm.Actions(_check), _status, maintenance]);
        maintenance.Dock = DockStyle.Bottom;
        _releaseLocation.SetLocation("https://github.com/shecong/LOL-GameAssistant/releases/latest");
        _installLocation.SetLocation(AppContext.BaseDirectory);
        uninstall.Click += (_, _) => Uninstall();
        _status.Text = $"当前版本 {AppVersion.Current.ToString(3)}";
        _check.Click += async (_, _) => await CheckAsync();
        AppUpdateChecker.AvailabilityChanged += OnAvailabilityChanged;
        Load += (_, _) => ShowAvailable();
        Disposed += (_, _) =>
        {
            AppUpdateChecker.AvailabilityChanged -= OnAvailabilityChanged;
            _lifetime.Dispose();
        };
    }

    private void Uninstall()
    {
        if (_checking || _transfer?.IsBusy == true) return;
        try
        {
            var uninstaller = AppUninstall.Find(AppContext.BaseDirectory);
            if (uninstaller == null)
            {
                _status.Text = "当前目录没有注册的卸载程序。若使用便携版，退出助手后可删除该目录。";
                return;
            }
            if (DownloadLocationControl.Confirm(this, "卸载 sc助手",
                "启动安装包提供的卸载程序并退出助手？用户设置和已下载资源会保留。") &&
                AppUninstall.Start(uninstaller)) System.Windows.Forms.Application.Exit();
        }
        catch (Exception error) { _status.Text = "无法启动卸载程序：" + error.Message; }
    }

    private async Task CheckAsync()
    {
        if (_checking || _transfer?.IsBusy == true) return;
        _checking = true;
        _check.Loading = true;
        _status.Text = "正在检查助手更新…";
        try
        {
            var release = await _updates.GetLatestAsync(_lifetime.Token);
            if (IsDisposed) return;
            if (release == null) { _status.Text = "未获取到版本信息。"; return; }
            AppUpdateChecker.SetAvailableRelease(release);
            ShowAvailable();
            if (AppUpdateChecker.AvailableRelease == null)
                _status.Text = $"当前已是最新版本 ({AppVersion.Current.ToString(3)})";
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!IsDisposed) _status.Text = "检查更新失败：" + error.Message;
        }
        finally
        {
            _checking = false;
            if (!IsDisposed) _check.Loading = false;
        }
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(ShowAvailable);
        else ShowAvailable();
    }

    private void ShowAvailable()
    {
        if (IsDisposed || _transfer?.IsBusy == true) return;
        var release = AppUpdateChecker.AvailableRelease;
        _status.Text = release == null ? $"当前版本 {AppVersion.Current.ToString(3)}"
            : $"当前版本 {AppVersion.Current.ToString(3)} · 可更新至 {release.TagName}";
        if (_shown == release) return;
        _shown = release;
        _releaseLocation.SetLocation(release?.ReleaseUrl ?? "https://github.com/shecong/LOL-GameAssistant/releases/latest");
        _transfer?.Dispose();
        _transfer = null;
        if (release == null) return;
        _transfer = new AppUpdateTransferControl(release, new UpdatePackageService(),
            installerAddressChanged: address => _releaseLocation.SetLocation(address));
        _transferHost.Controls.Add(_transfer);
        UiTheme.Apply(_transfer);
        DownloadCenterForm.ApplySurface(_transfer, UiTheme.Palette);
        UiLanguage.Refresh(_transfer);
    }
}

internal sealed class ReplayDownloadsPage : UserControl
{
    private readonly IClientFeatureService _features;
    private readonly AntdUI.Input _gameId = new() { Name = "ReplayDownloadGameId", Width = 168, Height = 38, PlaceholderText = "对局 ID" };
    private readonly AntdUI.Select _recent = new() { Name = "ReplayDownloadRecent", Width = 174, Height = 38, List = true, DropDownArrow = true, PlaceholderText = "本次打开的回放" };
    private readonly AntdUI.Label _hint = new() { Dock = DockStyle.Top, Height = 48, TextMultiLine = true, Text = "输入对局 ID，或从战绩打开回放管理。" };
    private readonly UiRequestScope _requests = new();
    private readonly DownloadLocationControl _location = new("ReplayInstallLocation", "客户端回放保存目录", directory: true);
    private string? _directory;
    private ReplayDownloadControl? _current;
    private long _selected;

    internal ReplayDownloadsPage(IClientFeatureService features)
    {
        _features = features;
        var open = new AntdUI.Button { Name = "ReplayDownloadOpen", Text = "查看回放", AutoSize = true, Height = 38 };
        var help = new AntdUI.Label { Dock = DockStyle.Top, Height = 36, TextMultiLine = true, Text = "下载来源为 LOL 客户端，可在客户端设置的「回放」中更改保存目录。" };
        var folder = new AntdUI.Button { Text = "刷新保存目录", AutoSize = true, Height = 38 };
        Controls.AddRange([_location, help, _hint, DownloadCenterForm.Actions(_gameId, open, _recent, folder)]);
        _location.SetLocation(null, "正在读取 LOL 客户端的回放目录…");
        Load += async (_, _) => await ReadDirectoryAsync();
        folder.Click += async (_, _) => await ReadDirectoryAsync();
        Disposed += (_, _) => _requests.Dispose();
        open.Click += (_, _) => OpenGame();
        _gameId.KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            OpenGame();
        };
        _recent.SelectedIndexChanged += (_, _) =>
        {
            if (_recent.SelectedIndex >= 0 && _recent.Items[_recent.SelectedIndex] is string text && long.TryParse(text, out long gameId))
                SelectGame(gameId);
        };
    }

    private async Task ReadDirectoryAsync()
    {
        using var request = _requests.Begin();
        try
        {
            var path = await _features.GetReplayDirectoryAsync(request.Token);
            if (!request.IsCurrent) return;
            _directory = path;
            _location.SetLocation(path, "未能读取保存目录，请登录 LOL 客户端后刷新。");
            _current?.RefreshLocalFile();
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCurrent) return;
            _directory = null;
            _location.SetLocation(null, "回放目录读取失败：" + error.Message);
            _current?.RefreshLocalFile();
        }
    }

    private void OpenGame()
    {
        if (long.TryParse(_gameId.Text, out long id) && id > 0) SelectGame(id);
        else _hint.Text = "请输入有效的对局 ID。";
    }

    internal void SelectGame(long gameId)
    {
        string text = gameId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _gameId.Text = text;
        _hint.Text = $"对局 {text} · 回放由 LOL 客户端下载";
        if (_selected == gameId) return;
        _selected = gameId;
        if (!_recent.Items.Cast<object>().Any(item => Equals(item, text))) _recent.Items.Add(text);
        _current?.Dispose();
        _current = new ReplayDownloadControl(gameId, _features, () => _directory);
        Controls.Add(_current);
        _current.SendToBack();
        UiTheme.Apply(_current);
        DownloadCenterForm.ApplySurface(_current, UiTheme.Palette);
        UiLanguage.Refresh(_current);
    }
}
