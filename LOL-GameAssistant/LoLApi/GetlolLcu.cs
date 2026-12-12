using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;
using static LOL_GameAssistant.BaseViewForm.InfoMsgForm;

namespace LOL_GameAssistant.LoLApi
{
    /// <summary>从本机客户端进程读取 LCU 端口和认证信息。</summary>
    public static class GetlolLcu
    {
        public static IInfoMsgForm? _infoMsgForm;

        private static readonly Infrastructure.LeagueClient.LcuCredentialProbe Probe = new(ScanAuth, timedOut: () =>
            Helper.RuntimeDiagnostics.Report("LCU 探测", "超时", "系统探测超过 3 秒，已停止等待；后续请求共用正在进行的探测，不重复创建线程"));

        public static Task<(string? port, string? token)> GetAuthAsync(CancellationToken cancellationToken = default) =>
            Probe.GetAsync(cancellationToken);

        /// <summary>
        /// 从 LCU lockfile 读取端口和 token（比 WMI 命令行解析更可靠）
        /// 格式: LeagueClient:PID:port:token:protocol
        /// </summary>
        public static (string? port, string? token) GetFromLockfile()
        {
            try
            {
                // Read process paths directly; a broken WMI service must not block the normal lockfile path.
                foreach (string name in new[] { "LeagueClientUx", "LeagueClient" })
                {
                    Process[] processes = Process.GetProcessesByName(name);
                    try
                    {
                        foreach (var process in processes)
                        {
                            try
                            {
                                string? directory = Path.GetDirectoryName(process.MainModule?.FileName);
                                if (string.IsNullOrWhiteSpace(directory)) continue;
                                string file = Path.Combine(directory, "lockfile");
                                if (!File.Exists(file)) continue;
                                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                                using var reader = new StreamReader(stream);
                                if (stream.Length > 4096) continue;
                                if (Infrastructure.LeagueClient.LcuLockfileParser.TryParse(reader.ReadToEnd(), out var port, out var token))
                                    return (port, token);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                            { /* The process may exit or deny access; try the next candidate. */ }
                        }
                    }
                    finally { foreach (var process in processes) process.Dispose(); }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"lockfile 读取失败: {ex.Message}");
            }
            return (null, null);
        }

        /// <summary>
        /// 从 LCU lockfile 读取端口和 token（优先），失败则回退到 WMI 命令行解析
        /// </summary>
        public static (string? port, string? token) GetAuth() => GetAuthAsync().GetAwaiter().GetResult();

        private static (string? port, string? token) ScanAuth()
        {
            var (port, token) = GetFromLockfile();
            if (!string.IsNullOrEmpty(port) && !string.IsNullOrEmpty(token))
                return (port, token);
            var (port2, token2) = GetFromUxLog();
            if (!string.IsNullOrEmpty(port2) && !string.IsNullOrEmpty(token2))
                return (port2, token2);
            return GetlolLcuCmd();
        }

        /// <summary>
        /// lockfile 缺失或为 0 字节时的兜底：从 LeagueClientUx.log 的 CEF 命令行里取
        /// <c>--app-port</c> 与 <c>--remoting-auth-token</c>。
        /// WeGame 版客户端实测 lockfile 长期是 0 字节，WMI 命令行在非提权进程下也读不到，
        /// 这条日志路径是唯一稳定的来源。
        /// </summary>
        internal static (string? port, string? token) GetFromUxLog()
        {
            try
            {
                foreach (string name in new[] { "LeagueClientUx", "LeagueClient" })
                {
                    Process[] processes = Process.GetProcessesByName(name);
                    try
                    {
                        foreach (var process in processes)
                        {
                            string? directory;
                            try { directory = Path.GetDirectoryName(process.MainModule?.FileName); }
                            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                            { directory = null; }

                            DateTime? uxStart = null;
                            string pattern = "*LeagueClientUx.log";
                            if (string.IsNullOrWhiteSpace(directory))
                            {
                                // WeGame 提权运行时可能无法读取 MainModule。只匹配本次 UX 启动的日志，避免复用旧端口。
                                if (name != "LeagueClientUx") continue;
                                directory = Path.GetDirectoryName(Infrastructure.LeagueClient.LocalGameClientLauncher.ResolveExecutable(null));
                                if (string.IsNullOrWhiteSpace(directory)) continue;
                                uxStart = process.StartTime.ToUniversalTime();
                                pattern = $"*_{process.Id}_LeagueClientUx.log";
                            }

                            string[] logs = Directory.GetFiles(directory, pattern);
                            if (logs.Length == 0) continue;
                            Array.Sort(logs, StringComparer.OrdinalIgnoreCase);
                            Array.Reverse(logs);

                            foreach (string log in logs.Take(4))
                            {
                                try
                                {
                                    if (uxStart.HasValue && File.GetCreationTimeUtc(log) < uxStart.Value.AddSeconds(-2)) continue;
                                    using var stream = new FileStream(log, FileMode.Open, FileAccess.Read,
                                        FileShare.ReadWrite | FileShare.Delete);
                                    using var reader = new StreamReader(stream);
                                    string text = reader.ReadToEnd();
                                    Match portMatch = Regex.Match(text, @"--app-port=(\d+)");
                                    Match tokenMatch = Regex.Match(text, @"--remoting-auth-token=([\w\-]+)");
                                    if (portMatch.Success && tokenMatch.Success)
                                        return (portMatch.Groups[1].Value, tokenMatch.Groups[1].Value);
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                { /* 日志被占用或旧文件损坏，换下一个 */ }
                            }
                        }
                    }
                    finally { foreach (var process in processes) process.Dispose(); }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ux 日志解析失败: {ex.Message}");
            }
            return (null, null);
        }

        /// <summary>通过客户端启动命令行提取 LCU 连接信息。</summary>
        public static (string? port, string? token) GetlolLcuCmd()
        {
            try
            {
                Process[] processes = Process.GetProcessesByName("LeagueClientUx");
                if (processes.Length == 0)
                {
                    processes = Process.GetProcessesByName("LeagueClient");
                    if (processes.Length == 0)
                    {
                        Console.WriteLine("未找到LeagueClientUx进程");
                        _infoMsgForm?.AddMsg("未找到LeagueClientUx进程");
                        return (null, null);
                    }
                }

                try
                {
                    foreach (var process in processes)
                    {
                        try
                        {
                            string commandLine = GetCommandLineUsingWmi(process.Id) ?? "";
                            var portMatch = Regex.Match(commandLine, @"--app-port=(\d+)");
                            var tokenMatch = Regex.Match(commandLine, @"--remoting-auth-token=([^\s""]+)");
                            if (portMatch.Success && tokenMatch.Success)
                                return (portMatch.Groups[1].Value, tokenMatch.Groups[1].Value);
                        }
                        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                        { /* A stale process or unavailable provider must not skip other candidates. */ }
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
                return (null, null);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"获取认证信息时出错: {ex.Message}");
                _infoMsgForm?.AddMsg($"获取认证信息时出错: {ex.Message}");
                return (null, null);
            }
        }

        /// <summary>使用 WMI 读取目标进程的启动命令行。</summary>
        public static string? GetCommandLineUsingWmi(int processId)
        {
            string query = $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {processId}";
            using (var searcher = new ManagementObjectSearcher(query))
            {
                searcher.Options.Timeout = TimeSpan.FromSeconds(2);
                searcher.Options.ReturnImmediately = false;
                using var results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    return obj["CommandLine"]?.ToString();
                }
            }
            return null;
        }
    }
}