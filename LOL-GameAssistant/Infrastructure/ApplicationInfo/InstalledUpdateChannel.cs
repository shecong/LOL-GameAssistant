using Microsoft.Win32;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

/// <summary>仅在当前目录属于安装版且系统能承载新版时，使用依赖框架的更新包。</summary>
internal static class InstalledUpdateChannel
{
    internal static bool CanUseFramework(string installDirectory, Version minimum)
    {
        if (!OperatingSystem.IsWindows() || minimum is not { Build: >= 0, Revision: -1 } ||
            string.IsNullOrEmpty(installDirectory) || !Path.IsPathFullyQualified(installDirectory)) return false;
        try
        {
            var arch = RuntimeInformation.ProcessArchitecture;
            if (arch is not (Architecture.X86 or Architecture.X64) || !IsInstalled(installDirectory))
                return false;

            // 旧安装版可能已更新为自包含程序。当前进程的 CLR 不能证明系统已安装共享框架。
            string root = GetRuntimeRoot(arch);
            if (!Path.IsPathFullyQualified(root)) return false;
            string? policy = Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD");
            if (!string.IsNullOrEmpty(policy) && !policy.Equals("Minor", StringComparison.OrdinalIgnoreCase) &&
                !policy.Equals("LatestPatch", StringComparison.OrdinalIgnoreCase)) return false;

            var desktop = LatestVersion(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App"), minimum);
            if (desktop == null || !File.Exists(Path.Combine(desktop.FullName, "System.Windows.Forms.dll")) ||
                !File.Exists(Path.Combine(desktop.FullName, "PresentationFramework.dll"))) return false;

            // Desktop 运行时本身还会要求对应补丁版本或更高版本的 Core。
            var core = LatestVersion(Path.Combine(root, "shared", "Microsoft.NETCore.App"), Version.Parse(desktop.Name));
            if (core == null || !File.Exists(Path.Combine(core.FullName, "hostpolicy.dll"))) return false;
            var host = LatestVersion(Path.Combine(root, "host", "fxr"), minimum, sameMinor: false);
            Machine machine = arch == Architecture.X64 ? Machine.Amd64 : Machine.I386;
            return host != null && MatchesMachine(Path.Combine(core.FullName, "coreclr.dll"), machine) &&
                MatchesMachine(Path.Combine(host.FullName, "hostfxr.dll"), machine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException or BadImageFormatException)
        {
            return false;
        }
    }

    private static bool IsInstalled(string directory)
    {
        string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var entry = machine.OpenSubKey(AppUninstall.RegistryPath);
            if (entry?.GetValue("InstallLocation") is string path && Path.IsPathFullyQualified(path) &&
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), current, StringComparison.OrdinalIgnoreCase) &&
                AppUninstall.ValidateCommand(entry.GetValue("UninstallString") as string, current) != null)
                return true;
        }
        return false;
    }

    private static string GetRuntimeRoot(Architecture arch)
    {
        // 与安装器及 apphost 的顺序一致。指定了根目录时不再从其他位置拼凑框架。
        string? root = Environment.GetEnvironmentVariable($"DOTNET_ROOT_{arch}");
        if (string.IsNullOrEmpty(root) && arch == Architecture.X86 && Environment.Is64BitOperatingSystem)
            root = Environment.GetEnvironmentVariable("DOTNET_ROOT(x86)");
        if (string.IsNullOrEmpty(root)) root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(root)) return root;

        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var key = machine.OpenSubKey($@"SOFTWARE\dotnet\Setup\InstalledVersions\{arch}");
        if (key?.GetValue("InstallLocation") is string registered) return registered;
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        return arch == Architecture.X64 && RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? Path.Combine(fallback, "x64") : fallback;
    }

    private static DirectoryInfo? LatestVersion(string directory, Version minimum, bool sameMinor = true) =>
        new DirectoryInfo(directory).EnumerateDirectories(sameMinor ? $"{minimum.Major}.{minimum.Minor}.*" : "*")
            .Where(dir => Version.TryParse(dir.Name, out var version) && version.Build >= 0 && version.Revision == -1 &&
                version >= minimum && version.ToString() == dir.Name)
            .MaxBy(dir => Version.Parse(dir.Name));

    private static bool MatchesMachine(string path, Machine expected)
    {
        using var stream = File.OpenRead(path);
        using var reader = new PEReader(stream);
        return reader.PEHeaders.CoffHeader.Machine == expected;
    }
}
