using LOL_GameAssistant.Application.ApplicationInfo;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class DownloadCenterTests
{
    [Fact]
    public void AppAndFileSkinUpdatesAreMarkedBeforeOpeningTheirDetails() => MatchListScrollingTests.OnUiThread(() =>
    {
        var previous = AppUpdateChecker.AvailableRelease;
        var release = new UpdateRelease(new Version(99, 7, 1), "v99.7.1", "https://example.test/releases", "");
        var resourceRelease = new FileSkinResourceRelease("26.1202.1", "16.23", "", []);
        var available = new FileSkinResourceUpdate(resourceRelease, "26.1116.1", true, true, "");
        var initial = new TaskCompletionSource<FileSkinResourceUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int checks = 0;
        var next = available with { CheckedOnline = false, UpdateAvailable = false, Message = "离线" };
        var files = Service<IFileSkinResourceInstaller>((method, _) => method.Name switch
        {
            "CheckForUpdatesAsync" => ++checks == 1 ? initial.Task : Task.FromResult<FileSkinResourceUpdate?>(next),
            "DownloadResourcesAsync" => Task.CompletedTask,
            _ => throw new InvalidOperationException(method.Name)
        });
        try
        {
            AppUpdateChecker.SetAvailableRelease(release);
            using var page = new DownloadCenterForm(
                Service<IUpdateReleaseService>((_, _) => throw new InvalidOperationException()), files,
                Service<IPenguLocalLoaderService>((_, _) => throw new InvalidOperationException()),
                Service<IPenguPluginService>((_, _) => throw new InvalidOperationException()),
                Service<IClientFeatureService>((_, _) => Task.FromResult<string?>(null)), () => { });
            using var host = new Form { ClientSize = new Size(1000, 650), ShowInTaskbar = false };
            page.SelectCategory(DownloadCategory.Replays);
            host.Controls.Add(page);
            host.Show();

            var app = Find<AntdUI.Button>(page, "DownloadCategoryApp");
            var skins = Find<AntdUI.Button>(page, "DownloadCategoryFileSkins");
            Assert.Equal("!", app.Badge);
            Assert.Null(skins.Badge);
            Assert.Equal(1, checks);
            Assert.Empty(page.Controls.Find("AppDownloadVersion", true));
            Assert.Empty(page.Controls.Find("FileSkinResourceUpdate", true));
            initial.SetResult(available);
            PumpUntil(() => skins.Badge == "!");
            Assert.Equal("!", app.Badge);
            foreach (var button in new[] { app, skins })
            {
                using var image = new Bitmap(button.Width, button.Height);
                button.DrawToBitmap(image, new Rectangle(Point.Empty, button.Size));
                Assert.True(Enumerable.Range(button.Width / 2, button.Width - button.Width / 2)
                    .Any(x => Enumerable.Range(0, button.Height)
                        .Any(y => image.GetPixel(x, y).ToArgb() == Color.FromArgb(200, 70, 25).ToArgb())),
                    $"The update badge for {button.Name} must be painted on the right of the label.");
            }

            skins.PerformClick();
            Assert.Equal(1, checks);
            Assert.Contains("26.1116.1 → 26.1202.1", Find<AntdUI.Label>(page, "FileSkinResourceUpdate").Text);
            Find<AntdUI.Button>(page, "FileSkinCheckResourceUpdates").PerformClick();
            Assert.Equal("!", skins.Badge); // An offline result cannot overwrite a confirmed update.
            next = available with { InstalledVersion = resourceRelease.Version, UpdateAvailable = false };
            Find<AntdUI.Button>(page, "FileSkinDownloadResources").PerformClick();
            Assert.Equal(3, checks);
            Assert.Null(skins.Badge);
            Assert.Equal("!", app.Badge);

            AppUpdateChecker.SetAvailableRelease(null);
            Assert.Null(app.Badge);
            AppUpdateChecker.SetAvailableRelease(release);
            Assert.Equal("!", app.Badge);
        }
        finally { AppUpdateChecker.SetAvailableRelease(previous); }
    });

    [Fact]
    public void MainNavigationAndMatchShortcutOpenTheCorrectDownloadPage() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var main = new GameMain();
        main.Load -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), main, nameof(GameMain.GameMain_Load));
        main.Opacity = 0;
        main.ShowInTaskbar = false;
        main.ClientSize = new Size(1100, 720);
        main.Show();
        var tabs = Find<AntdUI.Tabs>(main, "tabs1");
        var tab = Assert.Single(tabs.Pages.Cast<AntdUI.TabPage>(), p => p.Name == "tabPageDownloads");
        const string installedTag = "visuals-v0.4.5";
        string latestTag = "visuals-v0.4.6";
        var loader = Service<IPenguLocalLoaderService>((method, _) => method.Name switch
        {
            "Prepare" => new PreparedPenguLoader("1.2.0", "core.dll", "plugins") { ReleaseTag = installedTag },
            "GetLatestReleaseAsync" => Task.FromResult(new PenguGiteeRelease(latestTag, "", "", "")),
            _ => throw new InvalidOperationException(method.Name)
        });
        Pump(main.CheckForPenguUpdateAsync(loader));
        Assert.Equal("!", tab.Badge);
        Assert.Empty(tab.Controls.Find("DownloadCenter", true));
        latestTag = installedTag;
        Pump(main.CheckForPenguUpdateAsync(loader));
        Assert.Null(tab.Badge);
        tabs.SelectedIndex = tabs.Pages.IndexOf(tab);
        PumpUntil(() => tab.Controls.Find("AppDownloadCheck", true).Length == 1);
        Assert.True(Find<AntdUI.Input>(tab, "AppInstallLocationValue").ReadOnly);

        using var actions = new MatchReplayActions(4962);
        main.Controls.Add(actions);
        Pump(actions.RunAsync(false));
        Assert.Same(tab, tabs.Pages[tabs.SelectedIndex]);
        Assert.Equal("4962", Find<AntdUI.Input>(tab, "ReplayDownloadGameId").Text);
        Assert.True(Find<AntdUI.Button>(tab, "ReplayUninstall").Visible);
    });

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, false, true)]
    public void UpdateAddressFollowsSelectedSourceAndPenguActivatesAfterInstall(
        bool switchDirectory, bool alreadyInstalled, bool activationFails, bool pluginOnly) => MatchListScrollingTests.OnUiThread(() =>
    {
        var release = new UpdateRelease(new Version(99, 7, 1), "v99.7.1", "https://example.test/releases", "Test notes")
        {
            ServerManifestUrl = new("https://updates.test/v99.7.1/win-x64/update.json")
        };
        var previous = AppUpdateChecker.AvailableRelease;
        var calls = new List<string>();
        bool? pluginEnabled = null;
        int penguChecks = 0;
        string directory = @"C:\Pengu";
        const string plugins = @"C:\Pengu\bin\plugins";
        var penguRelease = new PenguGiteeRelease("visuals-v0.4.6",
            "https://gitee.com/example-v0.4.6.zip", "https://gitee.com/example/releases", new string('a', 64))
        {
            PluginVersion = pluginOnly ? "0.4.9" : null,
            PluginDownloadUrl = pluginOnly ? "https://gitee.com/example-plugin-v0.4.9.zip" : null
        };
        string installedLoaderTag = pluginOnly ? "visuals-v0.5.0" : penguRelease.Tag;
        Task<PenguGiteeRelease> Check()
        {
            penguChecks++;
            return Task.FromResult(penguRelease);
        }
        PreparedPenguLoader Prepare() => new("1.2.0", Path.Combine(directory, "bin", "core.dll"), plugins)
        {
            ReleaseTag = switchDirectory && directory == @"C:\Pengu" ? "visuals-v0.4.5" : installedLoaderTag
        };
        PreparedPenguLoader InspectLoader() => alreadyInstalled || calls.Contains("Download")
            ? Prepare()
            : throw new InvalidOperationException("Loader not installed");
        Task<PreparedPenguLoader> Install()
        {
            calls.Add("Download");
            if (switchDirectory) directory = @"C:\Pengu-New";
            return Task.FromResult(Prepare());
        }
        object? Activate(object?[] args)
        {
            calls.Add("SetActivated");
            Assert.Equal(true, args[0]);
            Assert.Equal(false, args[1]); // The download page must not replace an unrelated registration.
            if (activationFails) throw new InvalidOperationException("客户端加载入口已被占用");
            return null;
        }
        var loader = Service<IPenguLocalLoaderService>((method, args) => method.Name switch
        {
            "get_SourceDirectory" => directory,
            "Prepare" => InspectLoader(),
            "GetLatestReleaseAsync" => Check(),
            "InstallFromGiteeAsync" => Install(),
            "SetActivated" => Activate(args),
            _ => throw new InvalidOperationException(method.Name)
        });
        var plugin = Service<IPenguPluginService>((method, args) =>
        {
            if (method.Name == "get_PluginsDirectory") return plugins;
            if (method.Name == "Inspect") return new PenguPluginStatus(pluginOnly || calls.Contains("Install"), !pluginOnly, false, "")
            {
                Version = pluginOnly && calls.Contains("Install") ? "0.4.9" : "0.4.5"
            };
            if (method.Name == "SetEnabled") pluginEnabled = (bool)args[0]!;
            calls.Add(method.Name);
            return null;
        });
        try
        {
            AppUpdateChecker.SetAvailableRelease(null);
            var updates = Service<IUpdateReleaseService>((_, _) => Task.FromResult<UpdateRelease?>(release));
            using var page = new DownloadCenterForm(updates, null, loader, plugin,
                Service<IClientFeatureService>((_, _) => throw new InvalidOperationException()), () => { },
                penguStartupCheck: Task.FromResult<PenguGiteeRelease?>(penguRelease),
                penguInstalled: path => { Assert.Equal(plugins, path); calls.Add("Installed"); });
            using var host = new Form { ClientSize = new Size(1000, 650), ShowInTaskbar = false };
            host.Controls.Add(page);
            host.Show();
            Find<AntdUI.Button>(page, "AppDownloadCheck").PerformClick();
            var address = Find<AntdUI.Input>(page, "AppUpdateDownloadLocationValue");
            var source = Find<AntdUI.Select>(page, "UpdateDownloadSource");
            Assert.StartsWith("https://updates.test/", address.Text);
            var installer = Find<AntdUI.Input>(page, "AppReleaseLocationValue");
            Assert.EndsWith($"sc-assistant-setup-99.7.1-{UpdatePlatform.Current}.exe", installer.Text);
            source.SelectedIndex = 1;
            Assert.StartsWith("https://github.com/", address.Text);
            Assert.True(Find<AntdUI.Button>(page, "AppUninstall").Visible);

            var penguCategory = Find<AntdUI.Button>(page, "DownloadCategoryPengu");
            penguCategory.PerformClick();
            Assert.Equal(0, penguChecks);
            if (pluginOnly)
            {
                Assert.Contains("有更新", penguCategory.Text);
                Assert.Contains("发现新版视觉插件 0.4.9", Find<AntdUI.Label>(page, "PenguDownloadStatus").Text);
                Assert.Contains("Gitee 插件版本：0.4.9", Find<AntdUI.Label>(page, "PenguDownloadVersion").Text);
                Assert.Equal(penguRelease.PluginDownloadUrl, Find<AntdUI.Input>(page, "PenguPluginDownloadLocationValue").Text);
            }
            else if (switchDirectory && alreadyInstalled)
            {
                Assert.Contains("有更新", penguCategory.Text);
                Assert.Contains("发现新版 visuals-v0.4.6（当前 visuals-v0.4.5）", Find<AntdUI.Label>(page, "PenguDownloadStatus").Text);
            }
            else Assert.DoesNotContain("有更新", penguCategory.Text);
            Find<AntdUI.Button>(page, "PenguDownloadCheck").PerformClick();
            Assert.Equal(1, penguChecks);
            Assert.Equal(penguRelease.DownloadUrl, Find<AntdUI.Input>(page, "PenguDownloadLocationValue").Text);
            Assert.Contains($"Gitee 可安装：{penguRelease.Tag}", Find<AntdUI.Label>(page, "PenguDownloadVersion").Text);
            Assert.Equal(@"C:\Pengu", Find<AntdUI.Input>(page, "PenguInstallLocationValue").Text);
            Find<AntdUI.Button>(page, "PenguDownloadInstall").PerformClick();
            Assert.DoesNotContain("有更新", penguCategory.Text);
            Assert.Equal(!pluginOnly, pluginEnabled);
            Assert.Equal(pluginOnly
                ? new[] { "Download", "SelectDirectory", "Install", "SetEnabled", "Installed" }
                : new[] { "Download", "SelectDirectory", "Install", "SetEnabled", "Installed", "SetActivated" }, calls);
            Assert.Equal(directory, Find<AntdUI.Input>(page, "PenguInstallLocationValue").Text);
            Assert.StartsWith(plugins, Find<AntdUI.Input>(page, "PenguPluginLocationValue").Text);
            var versions = Find<AntdUI.Label>(page, "PenguDownloadVersion").Text;
            Assert.Contains($"当前安装包：{installedLoaderTag}", versions);
            Assert.Contains("Loader 内核版本：1.2.0", versions);
            Assert.Contains(pluginOnly ? "已安装视觉插件：0.4.9" : "已安装视觉插件：0.4.5", versions);
            var status = Find<AntdUI.Label>(page, "PenguDownloadStatus").Text;
            if (pluginOnly) Assert.DoesNotContain("已激活客户端加载", status);
            else if (activationFails)
            {
                Assert.Contains("视觉组件已安装，但未能自动激活客户端加载", status);
                Assert.Contains("客户端加载入口已被占用", status);
            }
            else
            {
                Assert.Contains("已激活客户端加载", status);
                Assert.Contains("重启", status);
            }
            Assert.True(Find<AntdUI.Button>(page, "PenguUninstall").Enabled);
            Assert.True(Find<AntdUI.Button>(page, "PenguDownloadInstall").Enabled);
        }
        finally { AppUpdateChecker.SetAvailableRelease(previous); }
    });

    [Fact]
    public void LocalRemovalTargetsOnlyRecognizedFilesInTheSelectedDirectory()
    {
        string folder = Directory.CreateTempSubdirectory("download-center-test").FullName;
        try
        {
            string replay = Path.Combine(folder, "HN1-412.rofl");
            File.WriteAllText(replay, "");
            File.WriteAllText(Path.Combine(folder, "HN1-1412.rofl"), "");
            Assert.Equal(replay, LocalReplayFiles.Find(folder, 412));
            File.WriteAllText(Path.Combine(folder, "EUW1-412.rofl"), "");
            Assert.Null(LocalReplayFiles.Find(folder, 412));
            string uninstaller = Path.Combine(folder, "unins003.exe");
            File.WriteAllText(uninstaller, "");
            File.WriteAllText(Path.ChangeExtension(uninstaller, ".dat"), "");
            Assert.Equal(uninstaller, AppUninstall.ValidateCommand($"\"{uninstaller}\"", folder));
            Assert.Null(AppUninstall.ValidateCommand($"\"{uninstaller}\"", Path.GetTempPath()));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.Controls.Find(name, true).OfType<T>());
}
