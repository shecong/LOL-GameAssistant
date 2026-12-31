using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.Bootstrap;

/// <summary>
/// Runs the assistant from a per-version copy under LocalAppData with a display-style exe name.
/// The shipped sc助手.exe stays the canonical entry used by installers, shortcuts and the updater.
/// </summary>
internal static class RuntimeCopyBootstrap
{
    private const string CanonicalEntry = "sc助手.exe";

    public static bool RelaunchIfNeeded()
    {
        try
        {
            string? current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current)) return false;
            string currentFull = Path.GetFullPath(current);
            string runtimeRoot = RuntimeIdentity.RuntimeAppRoot;

            if (IsUnder(currentFull, runtimeRoot))
            {
                // Already running from a staged copy: only move forward when the canonical install is newer.
                string install = RuntimeIdentity.InstallRoot;
                string canonical = Path.Combine(install, CanonicalEntry);
                if (!File.Exists(canonical)) return false;
                string? newest = Stage(install);
                if (newest is null || string.Equals(Path.GetFullPath(newest), currentFull, StringComparison.OrdinalIgnoreCase))
                    return false;
                Launch(newest);
                return true;
            }

            string directory = Path.GetDirectoryName(currentFull) ?? "";
            if (!File.Exists(Path.Combine(directory, CanonicalEntry))) return false;
            RuntimeIdentity.SetInstallRoot(directory);
            string? staged = Stage(directory);
            if (staged is null) return false;
            Launch(staged);
            WaitForUpdateConfirmation();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or ArgumentException or NotSupportedException or PathTooLongException)
        {
            RuntimeDiagnostics.Report("启动副本", "复制失败，使用原目录运行", error.Message);
            return false;
        }
    }

    private static bool IsUnder(string path, string root)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string Stamp(string installRoot)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string name in new[]
                 {
                     File.Exists(Path.Combine(installRoot, "sc助手.dll")) ? "sc助手.dll" : CanonicalEntry,
                     Path.Combine("Tools", "SkinCore", "league-skin-core.dll"),
                     Path.Combine("Tools", "SkinCoreHybrid", "league-skin-core.dll"),
                 })
        {
            string path = Path.Combine(installRoot, name);
            if (File.Exists(path)) hash.AppendData(File.ReadAllBytes(path));
            hash.AppendData(new byte[] { 0 });
        }
        return Convert.ToHexString(hash.GetHashAndReset())[..12].ToLowerInvariant();
    }

    private static string? Stage(string installRoot)
    {
        string canonical = Path.Combine(installRoot, CanonicalEntry);
        if (!File.Exists(canonical)) return null;
        string stamp = Stamp(installRoot);
        string parent = RuntimeIdentity.RuntimeAppRoot;
        Directory.CreateDirectory(parent);
        string stage = Path.Combine(parent, stamp);
        string entryName = RuntimeIdentity.ProcessBaseName + ".exe";
        string entry = Path.Combine(stage, entryName);
        if (!File.Exists(entry))
        {
            string temporary = stage + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                CopyDirectory(installRoot, temporary, entryName, string.Empty);
                Directory.Move(temporary, stage);
            }
            catch (IOException) when (File.Exists(entry))
            {
                try { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); } catch { }
            }
            catch
            {
                try { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); } catch { }
                throw;
            }
        }
        if (!File.Exists(entry)) return null;
        CleanupOldVersions(parent, stamp);
        return entry;
    }

    private static void CopyDirectory(string source, string target, string entryName, string relative)
    {
        string sourceDirectory = Path.Combine(source, relative);
        string targetDirectory = Path.Combine(target, relative);
        Directory.CreateDirectory(targetDirectory);
        string baseName = Path.GetFileNameWithoutExtension(entryName);
        foreach (string file in Directory.EnumerateFiles(sourceDirectory))
        {
            string name = Path.GetFileName(file);
            if (relative.Length == 0)
            {
                if (string.Equals(name, "Updater.exe", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, CanonicalEntry, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(file, Path.Combine(targetDirectory, entryName), overwrite: true);
                    continue;
                }
                if (string.Equals(name, "sc助手.runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(targetDirectory, baseName + ".runtimeconfig.json"), overwrite: true);
                if (string.Equals(name, "sc助手.deps.json", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(targetDirectory, baseName + ".deps.json"), overwrite: true);
            }
            File.Copy(file, Path.Combine(targetDirectory, name), overwrite: true);
        }
        foreach (string directory in Directory.EnumerateDirectories(sourceDirectory))
        {
            string name = Path.GetFileName(directory);
            if (relative.Length == 0
                && (string.Equals(name, ".update", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase))) continue;
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectory(source, target, entryName, relative.Length == 0 ? name : Path.Combine(relative, name));
        }
    }

    private static void CleanupOldVersions(string parent, string current)
    {
        foreach (string directory in Directory.EnumerateDirectories(parent))
        {
            string name = Path.GetFileName(directory);
            if (string.Equals(name, current, StringComparison.OrdinalIgnoreCase)
                || name.Contains(".tmp-", StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(directory, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Launch(string executable)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (string argument in Environment.GetCommandLineArgs().Skip(1)) info.ArgumentList.Add(argument);
        Process.Start(info);
    }

    /// <summary>
    /// The updater that launched sc助手.exe may be an older build that expects this bootstrap
    /// process to stay alive for 1.5 seconds after the new instance confirms startup. Keep it
    /// alive until the confirmation event is set, then leave a safety margin before exiting.
    /// </summary>
    private static void WaitForUpdateConfirmation()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--update-confirm");
        if (index < 0 || index + 1 >= args.Length || !Guid.TryParseExact(args[index + 1], "N", out _)) return;
        try
        {
            if (EventWaitHandle.TryOpenExisting("Local\\LOLGameAssistant.Update.Confirm." + args[index + 1], out EventWaitHandle? confirmation))
            {
                using (confirmation)
                {
                    if (confirmation.WaitOne(TimeSpan.FromSeconds(60))) Thread.Sleep(3000);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }
}
