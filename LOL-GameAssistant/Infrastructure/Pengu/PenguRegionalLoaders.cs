using System.Text.Json;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Infrastructure.Pengu;

public enum PenguRegion
{
    China,
    International
}

/// <summary>某个区域 Loader 的启用会话：用来判断是自己启用的，退出/关闭时只还原自己的入口。</summary>
public sealed record PenguRegionSession(string Region, string ClientDirectory, DateTimeOffset ActivatedAt,
    string? PreviousDebugger = null, string? PluginsDirectory = null);

/// <summary>
/// 国服/外服各自独立的 Pengu Loader 实例。
/// 每个区域有独立的 Loader 目录、core.dll、plugins、config、插件设置和会话文件，互不共用。
/// 客户端的加载入口（IFEO Debugger）同一时刻只能指向一个 Loader，切换区域时先停用另一个。
/// </summary>
public sealed class PenguRegionalLoader
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Func<string> _sourceDirectory;
    private readonly PenguLocalLoaderService _loader;
    private readonly PenguPluginService _plugin;
    private string? _adoptedPlugins;

    public PenguRegionalLoader(PenguRegion region, Func<string> sourceDirectory)
    {
        Region = region;
        _sourceDirectory = sourceDirectory;
        Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "PenguLoader", "regions", Key);
        _loader = new PenguLocalLoaderService(Path.Combine(Home, "local.json"), Home);
        _plugin = CreatePluginService("plugin.json");
    }

    // Gitee 升级会改变发行版目录，安装时才解析来源，避免复用上次启动或区域目录中的旧副本。
    private PenguPluginService CreatePluginService(string settingsFile) =>
        new(() => PenguReleaseInstaller.GetPluginDirectory(_sourceDirectory()), Path.Combine(Home, settingsFile));

    internal void RefreshInstalledPlugins(HashSet<string> handled)
    {
        Refresh(_plugin);
        // 已停止复用时可能还留有 adopted.json，只有当前会话仍指向该目录才更新。
        if ((_adoptedPlugins ?? ReadSession()?.PluginsDirectory) is { Length: > 0 } adopted)
            Refresh(CreatePluginService("adopted.json"), adopted);

        void Refresh(PenguPluginService plugin, string? expected = null)
        {
            try
            {
                var directory = plugin.PluginsDirectory;
                if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)) return;
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
                if (expected != null && !path.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),
                    StringComparison.OrdinalIgnoreCase)) return;
                // 不重装用户已卸载的插件。Install 会保留禁用入口、个人配置及自定义版本。
                if (!handled.Add(path) || !plugin.Inspect().Installed) return;
                plugin.Install();
            }
            catch (Exception error)
            {
                RuntimeDiagnostics.Report("Pengu 视觉组件", $"{Key} 区域插件更新失败", error.Message);
            }
        }
    }

    public PenguRegion Region { get; }
    public string Key => Region == PenguRegion.China ? "cn" : "intl";
    public string Home { get; }
    public string BinDirectory => Path.Combine(Home, "bin");
    public string PluginsDirectory => _plugin.PluginsDirectory;
    private string? EffectivePluginsDirectory =>
        _adoptedPlugins ?? ReadSession()?.PluginsDirectory
        ?? (string.IsNullOrWhiteSpace(PluginsDirectory) ? null : PluginsDirectory);
    private string SessionFile => Path.Combine(Home, "session.json");
    private string ActiveFlagFile => Path.Combine(Home, "pengu_active.flag");

    public PenguLoaderActivation Activation => PenguLoaderActivation.Read(BinDirectory);

    public bool IsPrepared => File.Exists(Path.Combine(BinDirectory, "core.dll"));

    public bool IsUnlockEnabled
    {
        get
        {
            try
            {
                string? plugins = EffectivePluginsDirectory;
                if (string.IsNullOrWhiteSpace(plugins)) return false;
                return new PenguVisualSettingsService(() => plugins).Read().UnlockLockedSkins;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    public PenguRegionSession? ReadSession()
    {
        try
        {
            if (!File.Exists(SessionFile)) return null;
            return JsonSerializer.Deserialize<PenguRegionSession>(File.ReadAllText(SessionFile));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>App 启动/初始化 Pengu 后，按会话把本区域 Loader 重新写回加载入口。</summary>
    public bool TryRestore(out string message)
    {
        var session = ReadSession();
        if (session is null)
        {
            message = "没有启用会话";
            return false;
        }
        if (session.PluginsDirectory is null)
        {
            string? current = PenguLoaderActivation.ReadDebugger();
            string? core = current is null ? null : PenguLoaderActivation.GetRegisteredCorePath(current);
            bool ours = core is not null && File.Exists(core)
                && string.Equals(Path.GetFullPath(core), Path.GetFullPath(Path.Combine(BinDirectory, "core.dll")),
                    StringComparison.OrdinalIgnoreCase);
            if (!ours)
            {
                ClearSession();
                message = "会话已过期（加载入口已变化），已清理。";
                return false;
            }
        }
        _adoptedPlugins = session.PluginsDirectory;
        return TryActivate(session.ClientDirectory, out message);
    }

    /// <summary>第一次使用：把视觉组件复制一份到本区域的独立目录，然后装好插件。</summary>
    public bool EnsurePrepared(out string message)
    {
        try
        {
            if (!IsPrepared)
            {
                string source = _sourceDirectory();
                if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(Path.Combine(source, "bin")))
                {
                    message = "缺少 Pengu Loader 组件，请先在下载中心从 Gitee 安装视觉组件。";
                    return false;
                }
                // 先验证下载的发行包，再准备区域文件。不要把全局 plugins 中的用户数据复制到区域。
                _ = PenguReleaseInstaller.GetPluginDirectory(source);
                CopyDirectory(Path.Combine(source, "bin"), BinDirectory, excludedDirectory: "plugins");
                string extensions = Path.Combine(source, "extensions");
                if (Directory.Exists(extensions)) CopyDirectory(extensions, Path.Combine(Home, "extensions"), PenguPluginService.PluginId);
                string metadata = Path.Combine(source, "loader", "src-tauri", "tauri.conf.json");
                if (File.Exists(metadata))
                {
                    string target = Path.Combine(Home, "loader", "src-tauri");
                    Directory.CreateDirectory(target);
                    File.Copy(metadata, Path.Combine(target, "tauri.conf.json"), overwrite: true);
                }
            }
            EnsurePluginsDirectory(Path.Combine(BinDirectory, "config"), Path.Combine(BinDirectory, "plugins"));
            EnsureGeneralSection(Path.Combine(BinDirectory, "config"), BinDirectory);
            _loader.SelectDirectory(Home);
            var prepared = _loader.Prepare();
            _plugin.SelectDirectory(prepared.PluginsDirectory);
            _plugin.Install();
            _plugin.SetEnabled(true);
            message = "已准备 " + (Region == PenguRegion.China ? "国服" : "外服") + " Loader：" + Home;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or InvalidDataException or JsonException)
        {
            message = "准备 Pengu Loader 失败：" + error.Message;
            return false;
        }
    }

    /// <summary>打开/关闭本区域插件的锁定皮肤解锁。</summary>
    public bool SetUnlock(bool enabled, out string message)
    {
        try
        {
            string? plugins = EffectivePluginsDirectory;
            if (string.IsNullOrWhiteSpace(plugins) || !Directory.Exists(plugins))
            {
                message = "插件目录不存在，请先准备 Loader。";
                return false;
            }
            var service = new PenguVisualSettingsService(() => plugins);
            var settings = service.Read();
            if (settings.UnlockLockedSkins != enabled) service.Save(settings with { UnlockLockedSkins = enabled });
            message = enabled ? "插件解锁已打开。" : "插件解锁已关闭。";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            message = "写入插件设置失败：" + error.Message;
            return false;
        }
    }

    /// <summary>把客户端的加载入口指向本区域 Loader 的 core.dll。</summary>
    public bool TryActivate(string clientDirectory, out string message)
    {
        if (!EnsurePrepared(out message)) return false;
        if (Activation.Activated == true)
        {
            WriteSession(clientDirectory, ReadSession()?.PreviousDebugger);
            message = "本区域 Loader 已启用。";
            return true;
        }
        string? current = PenguLoaderActivation.ReadDebugger();
        // 已有助手的旧 Loader 占着入口（比如 Pengu 页启用的 dev Loader）：接管，记下旧值，停用时恢复。
        if (!string.IsNullOrWhiteSpace(current) && IsOwnLoaderDebugger(current))
        {
            // 有可复用的现有 Loader：不换入口，直接把插件装进它的 plugins 目录
            // （Rose 的 _external_pengu_with_rose_plugins 思路）。
            {
                string? core = PenguLoaderActivation.GetRegisteredCorePath(current);
                if (core is not null)
                {
                    string plugins = ResolvePluginsDirectory(Path.GetDirectoryName(core)!);
                    try
                    {
                        var adopted = CreatePluginService("adopted.json");
                        adopted.SelectDirectory(plugins);
                        adopted.Install();
                        adopted.SetEnabled(true);
                        _adoptedPlugins = plugins;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException
                        or InvalidOperationException or ArgumentException or InvalidDataException or JsonException)
                    {
                        message = "复用现有 Loader 失败：" + error.Message;
                        return false;
                    }
                    WriteSession(clientDirectory, current, plugins);
                    message = "已复用现有助手 Loader，插件已装入 " + plugins;
                    return true;
                }
            }
            if (Region == PenguRegion.China)
            {
                // 国服客户端对 core 版本敏感：没有可复用的 Loader 时不装区域 core，WAD 解锁已生效。
                message = "国服已用 WAD 解锁；未发现可复用 Loader，跳过插件安装。";
                return true;
            }
            string takeover = $"rundll32 \"{Path.Combine(BinDirectory, "core.dll")}\", #6000";
            if (!PenguLoaderActivation.TryWriteDebugger(takeover, out message))
            {
                message = "接管加载入口失败：" + message;
                return false;
            }
            WriteSession(clientDirectory, current);
            message = "已接管现有助手 Loader 入口，客户端重启后生效。";
            return true;
        }
        try
        {
            _loader.SetActivated(true);
        }
        catch (PenguLoaderConflictException conflict)
        {
            message = "加载入口已被其它 Loader 占用，未改动：" + conflict.Message;
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or InvalidOperationException)
        {
            message = "启用 Pengu Loader 需要管理员权限：" + error.Message;
            return false;
        }
        WriteSession(clientDirectory, current);
        message = "已启用" + (Region == PenguRegion.China ? "国服" : "外服") + " Loader，客户端重启后生效。";
        return true;
    }

    /// <summary>停用本区域 Loader；入口指向别的 Loader 时不碰。</summary>
    public bool TryDeactivate(out string message)
    {
        var session = ReadSession();
        if (session?.PluginsDirectory is not null)
        {
            // 复用的是别人的 Loader，只停止复用，不碰加载入口。
            ClearSession();
            _adoptedPlugins = null;
            message = "已停止复用现有 Loader（加载入口保持原样）。";
            return true;
        }
        try
        {
            _loader.SetActivated(false);
        }
        catch (PenguLoaderConflictException)
        {
            message = "加载入口指向其它 Loader，未改动。";
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or InvalidOperationException)
        {
            message = "停用 Pengu Loader 失败：" + error.Message;
            return false;
        }
        if (!string.IsNullOrWhiteSpace(session?.PreviousDebugger))
            PenguLoaderActivation.TryWriteDebugger(session.PreviousDebugger, out _);
        ClearSession();
        message = "已停用" + (Region == PenguRegion.China ? "国服" : "外服") + " Loader。";
        return true;
    }

    private void WriteSession(string clientDirectory, string? previousDebugger, string? pluginsDirectory = null)
    {
        try
        {
            Directory.CreateDirectory(Home);
            File.WriteAllText(SessionFile, JsonSerializer.Serialize(
                new PenguRegionSession(Key, clientDirectory, DateTimeOffset.Now, previousDebugger, pluginsDirectory), Json));
            File.WriteAllText(ActiveFlagFile, DateTimeOffset.Now.ToString("O"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
        }
    }

    private void ClearSession()
    {
        try
        {
            if (File.Exists(SessionFile)) File.Delete(SessionFile);
            if (File.Exists(ActiveFlagFile)) File.Delete(ActiveFlagFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
        }
    }

    private static bool IsOwnLoaderDebugger(string debugger)
    {
        string? core = PenguLoaderActivation.GetRegisteredCorePath(debugger);
        return core is not null && File.Exists(core)
            && core.Contains("PenguLoader", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>读 Loader 的 config 里的 [app] plugins_dir；没有就用 bin\plugins。</summary>
    private static string ResolvePluginsDirectory(string binDirectory)
    {
        string plugins = Path.Combine(binDirectory, "plugins");
        string config = Path.Combine(binDirectory, "config");
        try
        {
            if (!File.Exists(config)) return plugins;
            bool app = false;
            foreach (string line in File.ReadLines(config))
            {
                string text = line.Trim();
                if (text.StartsWith('[')) { app = text.Equals("[app]", StringComparison.OrdinalIgnoreCase); continue; }
                if (!app) continue;
                string[] parts = text.Split('=', 2);
                if (parts.Length != 2 || !parts[0].Trim().Equals("plugins_dir", StringComparison.OrdinalIgnoreCase)) continue;
                string value = parts[1].Trim().Trim('"');
                if (Path.IsPathFullyQualified(value)) plugins = Path.GetFullPath(value);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            RuntimeDiagnostics.WriteException(error);
        }
        return plugins;
    }

    private static void CopyDirectory(string source, string target, string? excludedDirectory = null)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (string directory in Directory.EnumerateDirectories(source))
        {
            string name = Path.GetFileName(directory);
            if (name.Equals(excludedDirectory, StringComparison.OrdinalIgnoreCase)) continue;
            CopyDirectory(directory, Path.Combine(target, name));
        }
    }

    /// <summary>把区域 Loader 的 config 里 plugins_dir 固定到本区域目录，避免沿用源目录的绝对路径。</summary>
    private static void EnsurePluginsDirectory(string configFile, string plugins)
    {
        var lines = File.Exists(configFile) ? File.ReadAllLines(configFile).ToList() : [];
        int app = lines.FindIndex(line => line.Trim().Equals("[app]", StringComparison.OrdinalIgnoreCase));
        if (app < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[app]");
            lines.Add("plugins_dir = " + plugins);
        }
        else
        {
            int end = lines.Count;
            for (int index = app + 1; index < lines.Count; index++)
                if (lines[index].TrimStart().StartsWith('[')) { end = index; break; }
            int key = -1;
            for (int index = app + 1; index < end; index++)
                if (lines[index].Split('=', 2)[0].Trim().Equals("plugins_dir", StringComparison.OrdinalIgnoreCase)) { key = index; break; }
            if (key >= 0) lines[key] = "plugins_dir = " + plugins;
            else lines.Insert(app + 1, "plugins_dir = " + plugins);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(configFile)!);
        File.WriteAllText(configFile, string.Join(Environment.NewLine, lines) + Environment.NewLine);
    }

    /// <summary>对齐 Rose：config.ini 里 [General] disabled=0、loaderpath 指向本区域 core 所在目录。</summary>
    private static void EnsureGeneralSection(string configFile, string loaderPath)
    {
        var lines = File.Exists(configFile) ? File.ReadAllLines(configFile).ToList() : [];
        int section = lines.FindIndex(line => line.Trim().Equals("[General]", StringComparison.OrdinalIgnoreCase));
        if (section < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[General]");
            lines.Add("disabled = 0");
            lines.Add("loaderpath = " + loaderPath);
        }
        else
        {
            int end = lines.Count;
            for (int index = section + 1; index < lines.Count; index++)
                if (lines[index].TrimStart().StartsWith('[')) { end = index; break; }
            Set(lines, "disabled", "0", section, end);
            Set(lines, "loaderpath", loaderPath, section, end);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(configFile)!);
        File.WriteAllText(configFile, string.Join(Environment.NewLine, lines) + Environment.NewLine);

        static void Set(List<string> lines, string key, string value, int section, int end)
        {
            for (int index = section + 1; index < end; index++)
            {
                if (!lines[index].Split('=', 2)[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                lines[index] = key + " = " + value;
                return;
            }
            lines.Insert(section + 1, key + " = " + value);
        }
    }
}

/// <summary>国服 / 外服两个完全独立的 Loader 实例。</summary>
public static class PenguRegionalLoaders
{
    public static PenguRegionalLoader China { get; } = new(PenguRegion.China,
        () => Bootstrap.AppCompositionRoot.PenguLocalLoader.SourceDirectory);

    public static PenguRegionalLoader International { get; } = new(PenguRegion.International,
        () => Bootstrap.AppCompositionRoot.PenguLocalLoader.SourceDirectory);

    /// <summary>更新已安装的区域插件，不触碰区域加载入口、会话及启用状态。</summary>
    internal static void RefreshInstalledPlugins(string globalPluginsDirectory)
    {
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.TrimEndingDirectorySeparator(globalPluginsDirectory)
        };
        China.RefreshInstalledPlugins(handled);
        International.RefreshInstalledPlugins(handled);
    }

    /// <summary>当前生效的插件目录：复用会话优先，否则区域 Loader 的 plugins 目录。</summary>
    public static string? ActivePluginsDirectory()
    {
        foreach (var loader in new[] { China, International })
            if (loader.ReadSession() is { PluginsDirectory: { Length: > 0 } adopted }) return adopted;
        foreach (var loader in new[] { China, International })
            if (loader.ReadSession() is not null) return loader.PluginsDirectory;
        return null;
    }
    /// <summary>把有会话的区域 Loader 重新写回 IFEO；返回是否有区域处于启用状态。</summary>
    public static bool TryRestoreSessions(out string message)
    {
        var lines = new List<string>();
        bool any = false;
        foreach (var loader in new[] { China, International })
        {
            if (loader.ReadSession() is null) continue;
            any = true;
            loader.TryRestore(out string restored);
            lines.Add(loader.Key + "：" + restored);
        }
        message = string.Join("；", lines);
        return any;
    }
}
