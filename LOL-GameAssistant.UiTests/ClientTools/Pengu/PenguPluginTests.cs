using LOL_GameAssistant.Infrastructure.Pengu;
using System.Text.Json;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class PenguPluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sc-pengu-tests", Guid.NewGuid().ToString("N"));
    private readonly PenguPluginService _service;
    private readonly string _releaseDirectory;
    private readonly string _target;

    public PenguPluginTests()
    {
        _releaseDirectory = Path.Combine(_root, "gitee", PenguPluginService.PluginId);
        string plugins = Path.Combine(_root, "loader", "plugins");
        Directory.CreateDirectory(_releaseDirectory);
        Directory.CreateDirectory(plugins);
        File.WriteAllText(Path.Combine(_releaseDirectory, "index.js"), "const ROOT_ID = 'lol-game-assistant-visual-root';");
        File.WriteAllText(Path.Combine(_releaseDirectory, "pengu.yml"), $"id: {PenguPluginService.PluginId}\nversion: 0.4.5");
        File.WriteAllText(Path.Combine(_releaseDirectory, "README.md"), "test");
        _service = new(() => _releaseDirectory, Path.Combine(_root, "settings.json"), runtimeProbe: _ => new(false, null));
        _service.SelectDirectory(Path.GetDirectoryName(plugins)!);
        _target = Path.Combine(plugins, PenguPluginService.PluginId);
    }

    [Fact]
    public void InstallationDisableUpdateAndEnablePreserveOtherFiles()
    {
        Assert.False(_service.Inspect().Installed);
        _service.Install();
        Assert.True(_service.Inspect().Enabled);
        Assert.Equal("0.4.5", _service.Inspect().Version);
        Assert.False(_service.Inspect().Loaded);
        File.WriteAllText(Path.Combine(_target, "my-notes.txt"), "keep");
        _service.SetEnabled(false);
        File.WriteAllText(Path.Combine(_releaseDirectory, "pengu.yml"), $"id: {PenguPluginService.PluginId}\nversion: 0.4.6");
        File.AppendAllText(Path.Combine(_releaseDirectory, "index.js"), "// updated plugin");
        _service.Install();
        Assert.True(_service.Inspect().Installed);
        Assert.Equal("0.4.6", _service.Inspect().Version);
        Assert.Contains("updated plugin", File.ReadAllText(Path.Combine(_target, "index.js.disabled")));
        Assert.False(_service.Inspect().Enabled);
        _service.SetEnabled(true);
        Assert.True(_service.Inspect().Enabled);
        _service.Uninstall();
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_target, "my-notes.txt")));
        Assert.False(File.Exists(Path.Combine(_target, "index.js")));
        Assert.False(_service.Inspect().Installed);
        _service.Install();
        Assert.True(_service.Inspect().Enabled);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_target, "my-notes.txt")));
    }

    [Theory]
    [InlineData("0.4.5")]
    [InlineData("0.5.0")]
    [InlineData("custom")]
    public void ReinstallPreservesModifiedSameVersionNewerOrCustomPlugin(string version)
    {
        _service.Install();
        string entry = Path.Combine(_target, "index.js");
        File.AppendAllText(entry, "// user edit");
        File.WriteAllText(Path.Combine(_target, "pengu.yml"), $"id: {PenguPluginService.PluginId}\nversion: {version}");

        _service.Install();

        Assert.Equal(version, _service.Inspect().Version);
        Assert.Contains("user edit", File.ReadAllText(entry));
    }

    [Theory]
    [InlineData("index.js")]
    [InlineData("pengu.yml")]
    [InlineData("README.md")]
    public void IncompleteReleaseDoesNotReplaceInstalledPlugin(string missingFile)
    {
        _service.Install();
        File.WriteAllText(Path.Combine(_releaseDirectory, "pengu.yml"), $"id: {PenguPluginService.PluginId}\nversion: 0.4.6");
        File.Delete(Path.Combine(_releaseDirectory, missingFile));

        Assert.Throws<InvalidDataException>(_service.Install);

        Assert.Equal("0.4.5", _service.Inspect().Version);
        Assert.True(_service.Inspect().Enabled);
    }

    [Fact]
    public void ReinstallPreservesSettingsAndWallpaperWhenTheClientRecreatesAHeartbeat()
    {
        _service.Install();
        string settings = Path.Combine(_target, "settings.json");
        string wallpaper = Path.Combine(_target, "wallpaper.png");
        File.WriteAllText(settings, "{\"wallpaperEnabled\":true}");
        File.WriteAllText(wallpaper, "wallpaper");
        _service.Uninstall();
        string runtime = Path.Combine(_target, "runtime.json");
        File.WriteAllText(runtime, "{}");

        Assert.False(_service.Inspect().Installed);
        _service.Install();

        Assert.True(_service.Inspect().Enabled);
        Assert.Equal("0.4.5", _service.Inspect().Version);
        Assert.Equal("{\"wallpaperEnabled\":true}", File.ReadAllText(settings));
        Assert.Equal("wallpaper", File.ReadAllText(wallpaper));
        Assert.Equal("{}", File.ReadAllText(runtime));
    }

    [Fact]
    public void ForeignDirectoryIsNeverOverwrittenOrRemoved()
    {
        Directory.CreateDirectory(_target);
        string entry = Path.Combine(_target, "index.js");
        File.WriteAllText(entry, "some other plugin");
        Assert.Throws<InvalidOperationException>(_service.Install);
        Assert.Throws<InvalidOperationException>(() => _service.SetEnabled(false));
        Assert.Throws<InvalidOperationException>(() => _service.Uninstall());
        Assert.Throws<InvalidOperationException>(() => _service.Uninstall(deletePluginData: true));
        Assert.Equal("some other plugin", File.ReadAllText(entry));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullUninstallRemovesManagedFilesOnly(bool keepUnknownFiles)
    {
        _service.Install();
        _service.SetEnabled(false);
        var settings = new PenguVisualSettingsService(() => _service.PluginsDirectory);
        settings.Save(new() { Enabled = false });
        File.WriteAllText(Path.Combine(_target, "runtime.json"), "{}");
        string wallpaper = Path.Combine(_target, "wallpaper-" + new string('a', 64) + ".png");
        File.WriteAllText(wallpaper, "managed");
        const string unknown = "wallpaper-my-own.png";
        if (keepUnknownFiles) File.WriteAllText(Path.Combine(_target, unknown), "keep");
        string loaderConfig = Path.Combine(Path.GetDirectoryName(_service.PluginsDirectory)!, "config");
        File.WriteAllText(loaderConfig, "loader config");
        string sibling = Path.Combine(_service.PluginsDirectory, "other-plugin");
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(sibling, "index.js"), "keep");

        _service.Uninstall(deletePluginData: true);
        settings.PublishStatistics(null);

        Assert.False(_service.Inspect().Installed);
        if (keepUnknownFiles)
            Assert.Equal(unknown, Path.GetFileName(Assert.Single(Directory.GetFileSystemEntries(_target))));
        else
            Assert.False(Directory.Exists(_target));
        Assert.Equal("loader config", File.ReadAllText(loaderConfig));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(sibling, "index.js")));
    }

    [Fact]
    public void FullUninstallRequiresClientToBeClosedBeforeDeletingAnything()
    {
        _service.Install();
        var service = new PenguPluginService(() => _releaseDirectory, Path.Combine(_root, "settings.json"),
            runtimeProbe: _ => new(true, null));
        Assert.Contains("退出 LOL 客户端", Assert.Throws<InvalidOperationException>(() => service.Uninstall(deletePluginData: true)).Message);
        Assert.True(service.Inspect().Installed);
    }

    [Fact]
    public void OnlyFreshActiveHeartbeatCountsAsLoaded()
    {
        _service.Install();
        void Heartbeat(DateTimeOffset timestamp, bool active) => File.WriteAllText(Path.Combine(_target, "runtime.json"),
            JsonSerializer.Serialize(new { timestamp, active, panelMounted = true, version = "0.2.0", targets = 5, badges = 4 }));
        Heartbeat(DateTimeOffset.UtcNow.AddMinutes(-2), true);
        Assert.False(_service.Inspect().Loaded);
        Heartbeat(DateTimeOffset.UtcNow, false);
        Assert.False(_service.Inspect().Loaded);
        Heartbeat(DateTimeOffset.UtcNow, true);
        Assert.True(_service.Inspect().Loaded);
        Assert.Contains("头像 5 / 角标 4", _service.Inspect().Message);
        _service.SetEnabled(false);
        Assert.True(_service.Inspect().Loaded);
        Assert.Contains("当前客户端仍在运行", _service.Inspect().Message);
        File.WriteAllText(Path.Combine(_target, "runtime.json"), "{");
        Assert.False(_service.Inspect().Loaded);
    }

    [Fact]
    public void HeadlessHeartbeatRequiresMatchingRevisionToConfirmSettingsApplied()
    {
        _service.Install();
        File.WriteAllText(Path.Combine(_target, "settings.json"), "{\"revision\":\"new\"}");
        void Heartbeat(string revision) => File.WriteAllText(Path.Combine(_target, "runtime.json"),
            JsonSerializer.Serialize(new { timestamp = DateTimeOffset.UtcNow, active = true, managed = true, panelMounted = false, revision }));
        Heartbeat("old");
        Assert.True(_service.Inspect().Loaded);
        Assert.Contains("设置等待客户端应用", _service.Inspect().Message);
        Heartbeat("new");
        Assert.Contains("客户端已连接 sc助手控制", _service.Inspect().Message);
        Assert.Contains("设置已应用", _service.Inspect().Message);
        Assert.DoesNotContain("面板尚未挂载", _service.Inspect().Message);
    }

    [Fact]
    public void DirectorySelectionRequiresAnExistingPluginsFolder()
    {
        Assert.Throws<InvalidOperationException>(() => _service.SelectDirectory(Path.Combine(_root, "missing")));
        Assert.EndsWith("plugins", _service.PluginsDirectory);
    }

    [Fact]
    public void CheckDistinguishesInstalledFilesFromLoaderAndPluginLoading()
    {
        _service.Install();
        File.WriteAllText(Path.Combine(_root, "loader", "version"), "1.1.6+test");
        var service = new PenguPluginService(() => _releaseDirectory, Path.Combine(_root, "settings.json"),
            _ => new(true, null), _ => new(true, "已激活（全局模式）"));
        var status = service.Check();
        Assert.True(status.Installed);
        Assert.False(status.Loaded);
        Assert.Contains("LOL 客户端：正在运行", status.Message);
        Assert.Contains("Loader 模块：未在客户端进程中检测到", status.Message);
        Assert.Contains("所选 Loader 版本：1.1.6+test", status.Message);
        Assert.Contains("请完整重启 LOL 客户端", status.Message);
    }

    [Fact]
    public void CheckReportsLoadedLoaderFromAnotherDirectoryWithoutClaimingPluginLoaded()
    {
        _service.Install();
        var service = new PenguPluginService(() => _releaseDirectory, Path.Combine(_root, "settings.json"),
            _ => new(true, Path.Combine(_root, "another-loader")));
        var status = service.Check();
        Assert.False(status.Loaded);
        Assert.Contains("客户端加载的是另一目录的 Loader", status.Message);
    }

    [Fact]
    public void CheckReportsUnreadableModulesAsUnknown()
    {
        _service.Install();
        var service = new PenguPluginService(() => _releaseDirectory, Path.Combine(_root, "settings.json"),
            _ => new(true, null, "权限不足"), _ => new(true, "已激活（全局模式）"));
        var status = service.Check();
        Assert.Contains("Loader 模块：无法确认", status.Message);
        Assert.Contains("暂时无法判断", status.Message);
    }

    [Fact]
    public void CheckExplainsThatInstalledPluginDoesNotActivateLoader()
    {
        _service.Install();
        var service = new PenguPluginService(() => _releaseDirectory, Path.Combine(_root, "settings.json"),
            _ => new(true, null), _ => new(false, "未激活（Active Status 为 OFF）"));
        Assert.Contains("激活客户端加载", service.Check().Message);
        Assert.Contains("然后重启 LOL 客户端", service.Check().Message);
    }

    [Fact]
    public void ActivationEntryMustPointToSelectedLoader()
    {
        string core = Path.Combine(_root, "loader", "core.dll");
        Assert.True(PenguLoaderActivation.MatchesDebugger($"rundll32 \"{core}\", #6000 ", core));
        Assert.False(PenguLoaderActivation.MatchesDebugger($"rundll32 \"{core}.other\", #6000 ", core));
        Assert.False(PenguLoaderActivation.MatchesDebugger(null, core));
    }

    [Fact]
    public void InstallationResolvesReleaseAtInstallTimeAndUsesCustomPluginDirectory()
    {
        string source = Path.Combine(_root, "missing");
        string custom = Path.Combine(_root, "custom-visuals");
        Directory.CreateDirectory(custom);
        var service = new PenguPluginService(() => source, Path.Combine(_root, "local-settings.json"));
        service.SelectDirectory(custom);
        Assert.Throws<InvalidDataException>(service.Install);
        Assert.Empty(Directory.GetFileSystemEntries(custom));
        source = _releaseDirectory;
        service.Install();
        Assert.Equal(custom, service.PluginsDirectory);
        Assert.Equal(File.ReadAllText(Path.Combine(source, "index.js")),
            File.ReadAllText(Path.Combine(custom, PenguPluginService.PluginId, "index.js")));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
