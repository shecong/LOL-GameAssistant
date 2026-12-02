using Microsoft.Win32;

namespace LOL_GameAssistant.Infrastructure.Pengu;

public sealed record PenguLoaderActivation(bool? Activated, string Message)
{
    internal static PenguLoaderActivation Read(string loaderDirectory)
    {
        if (string.IsNullOrEmpty(loaderDirectory)) return new(null, "尚未选择 Loader 目录");
        try
        {
            string core = Path.Combine(loaderDirectory, "core.dll");
            if (!File.Exists(core)) return new(false, "未激活（缺少 core.dll）");
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var entry = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\LeagueClientUx.exe"))
                if (MatchesDebugger(entry?.GetValue("Debugger") as string, core)) return new(true, "已激活（sc助手直接控制）");
            string config = Path.Combine(loaderDirectory, "config");
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(config) && new FileInfo(config).Length <= 65536)
                foreach (string line in File.ReadLines(config))
                {
                    string[] parts = line.Split('=', 2);
                    if (parts.Length == 2) values[parts[0].Trim()] = parts[1].Trim();
                }
            if ((values.TryGetValue("UseSymlink", out var mode) && (mode.Equals("true", StringComparison.OrdinalIgnoreCase) || mode == "1")) ||
                (values.TryGetValue("activation_mode", out var activationMode) && activationMode == "1"))
            {
                if (!values.TryGetValue("league_dir", out var path)) values.TryGetValue("LeaguePath", out path);
                if (string.IsNullOrWhiteSpace(path)) return new(false, "未激活（本地模式没有配置游戏目录）");
                var link = new FileInfo(Path.Combine(path, "version.dll"));
                var target = link.Exists ? link.ResolveLinkTarget(returnFinalTarget: true) : null;
                return target != null && Path.GetFullPath(target.FullName).Equals(Path.GetFullPath(core), StringComparison.OrdinalIgnoreCase)
                    ? new(true, "已激活（本地模式）") : new(false, "未激活（本地模式的 version.dll 未指向当前 Loader）");
            }
            if (values.TryGetValue("activation_mode", out var demandMode) && demandMode == "2")
                return new(null, "按需加载模式，请在本地 Loader 中启动客户端后检查模块");
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\LeagueClientUx.exe");
                string? debugger = key?.GetValue("Debugger") as string;
                if (MatchesDebugger(debugger, core)) return new(true, "已激活（全局模式）");
                if (!string.IsNullOrWhiteSpace(debugger)) return new(null, "全局加载入口指向其他程序或另一个 Loader，请在 Loader 中检查");
            }
            return new(false, "未激活（Active Status 为 OFF）");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        { return new(null, "无法读取 Loader 激活配置，请在 Loader 窗口查看 Active Status"); }
    }

    internal static bool MatchesDebugger(string? value, string core) =>
        string.Equals(value?.Trim(), $"rundll32 \"{core}\", #6000", StringComparison.OrdinalIgnoreCase);

    internal static string? GetRegisteredCorePath(string? debugger)
    {
        string command = debugger?.Trim() ?? "";
        const string prefix = "rundll32 \"";
        const string suffix = "\", #6000";
        if (command.Length <= prefix.Length + suffix.Length ||
            !command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !command.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;

        string path = command[prefix.Length..^suffix.Length];
        return Path.IsPathFullyQualified(path) && !path.Contains('"') ? path : null;
    }

    internal static bool IsLocalPenguRegistration(string debugger)
    {
        string? core = GetRegisteredCorePath(debugger);
        if (core is null || !Path.GetFileName(core).Equals("core.dll", StringComparison.OrdinalIgnoreCase) || !File.Exists(core))
            return false;

        string directory = Path.GetDirectoryName(core)!;
        if (File.Exists(Path.Combine(directory, "pengu-loader.exe"))) return true;

        return Path.GetFileName(directory).Equals("bin", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(directory, "..", "loader", "src-tauri", "tauri.conf.json"));
    }
}
