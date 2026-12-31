using System.Security.Cryptography;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

internal sealed class RuntimeIdentityData
{
    public string Namespace { get; set; } = "";
    public string CoreDll { get; set; } = "";
    public string CoreHost { get; set; } = "";
    public string HybridHost { get; set; } = "";
    public string DriverService { get; set; } = "";
    public string DriverDevice { get; set; } = "";
    public string Magic { get; set; } = "";
    public string Message { get; set; } = "";
    public string Mailbox { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ProcessBaseName { get; set; } = "";
    public string InstallRoot { get; set; } = "";
    public string PipeToken { get; set; } = "";
    public string AppUserModelId { get; set; } = "";
}

/// <summary>Per-install random names for native channels, hosts and the relay driver.</summary>
internal static class RuntimeIdentity
{
    private static readonly object Gate = new();
    private static RuntimeIdentityData? _cached;

    internal static string StorageDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant");

    private static string IdentityPath => Path.Combine(StorageDirectory, "runtime-identity.json");

    private static readonly (string Display, string Base)[] NamePool =
    {
        ("天盾终端安全", "TianDunSec"),
        ("玄甲安全卫士", "XuanJiaSec"),
        ("智御安全中心", "ZhiYuSec"),
        ("微盾实时防护", "WeiDunSec"),
        ("清域安全软件", "QingYuSec"),
        ("守望终端防护", "ShouWangSec"),
        ("安域安全管家", "AnYuSec"),
        ("云盾安全中心", "YunDunSec"),
        ("磐石安全防护", "PanShiSec"),
        ("极目终端安全", "JiMuSec"),
        ("火绒安全软件", "HuorongSec"),
        ("360安全卫士", "360Safe"),
        ("腾讯电脑管家", "TencentPCSec"),
        ("Windows Defender 安全中心", "WinDefendHost"),
        ("Kaspersky Security", "kavhost"),
        ("Norton 360", "NortonHost"),
        ("McAfee Total Protection", "mcshieldhost"),
        ("ESET Endpoint Security", "esetguard"),
        ("Bitdefender Antivirus", "bdredline"),
        ("Avast Antivirus", "avasthost"),
        ("Malwarebytes", "mbamhost"),
        ("CrowdStrike Falcon", "csagenthost"),
    };

    private static RuntimeIdentityData Current
    {
        get
        {
            lock (Gate)
            {
                if (_cached is not null) return _cached;
                RuntimeIdentityData? loaded = null;
                try
                {
                    if (File.Exists(IdentityPath))
                        loaded = JsonSerializer.Deserialize<RuntimeIdentityData>(File.ReadAllText(IdentityPath));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    loaded = null;
                }
                if (loaded is null || !ValidCore(loaded))
                {
                    loaded = Create();
                    Persist(loaded);
                }
                else if (FillDisplayFields(loaded))
                {
                    Persist(loaded);
                }
                _cached = loaded;
                return loaded;
            }
        }
    }

    private static bool ValidCore(RuntimeIdentityData value) =>
        !string.IsNullOrWhiteSpace(value.Namespace) && !string.IsNullOrWhiteSpace(value.CoreDll)
        && !string.IsNullOrWhiteSpace(value.CoreHost) && !string.IsNullOrWhiteSpace(value.HybridHost)
        && !string.IsNullOrWhiteSpace(value.DriverService) && !string.IsNullOrWhiteSpace(value.DriverDevice)
        && !string.IsNullOrWhiteSpace(value.Magic) && !string.IsNullOrWhiteSpace(value.Message)
        && !string.IsNullOrWhiteSpace(value.Mailbox);

    /// <summary>Adds display/process fields without resetting the existing random channel names.</summary>
    private static bool FillDisplayFields(RuntimeIdentityData value)
    {
        bool changed = false;
        if (string.IsNullOrWhiteSpace(value.DisplayName) || string.IsNullOrWhiteSpace(value.ProcessBaseName))
        {
            var pair = NamePool[RandomNumberGenerator.GetInt32(NamePool.Length)];
            value.DisplayName = pair.Display;
            value.ProcessBaseName = pair.Base;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(value.PipeToken))
        {
            value.PipeToken = NonZeroHex(4);
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(value.AppUserModelId))
        {
            value.AppUserModelId = "App." + NonZeroHex(6);
            changed = true;
        }
        return changed;
    }

    private static void Persist(RuntimeIdentityData value)
    {
        try
        {
            Directory.CreateDirectory(StorageDirectory);
            File.WriteAllText(IdentityPath, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The generated identity stays in memory for this session when the file cannot be persisted.
        }
    }

    private static string Hex(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    private static string NonZeroHex(int bytes)
    {
        string value;
        do { value = Hex(bytes); } while (value.All(c => c == '0'));
        return value;
    }

    private static RuntimeIdentityData Create()
    {
        int message = 0x8000 + RandomNumberGenerator.GetInt32(0x4000);
        var pair = NamePool[RandomNumberGenerator.GetInt32(NamePool.Length)];
        var data = new RuntimeIdentityData
        {
            Namespace = NonZeroHex(4),
            CoreDll = Hex(5) + ".dll",
            CoreHost = Hex(5) + ".exe",
            HybridHost = Hex(5) + ".exe",
            DriverService = "svc" + Hex(4),
            DriverDevice = "dev" + Hex(4),
            Magic = NonZeroHex(4),
            Message = message.ToString("x4"),
            Mailbox = NonZeroHex(4),
            DisplayName = pair.Display,
            ProcessBaseName = pair.Base,
            PipeToken = NonZeroHex(4),
            AppUserModelId = "App." + NonZeroHex(6),
        };
        return data;
    }

    public static string Namespace => Current.Namespace;
    public static string CoreDllName => Current.CoreDll;
    public static string HostName(bool kernelRelay) => kernelRelay ? Current.HybridHost : Current.CoreHost;
    public static string DriverService => Current.DriverService;
    public static string DriverDevice => Current.DriverDevice;
    public static string MagicHex => Current.Magic;
    public static string MessageHex => Current.Message;
    public static string MailboxHex => Current.Mailbox;
    public static string DisplayName => Current.DisplayName;
    public static string ProcessBaseName => Current.ProcessBaseName;
    public static string PipeToken => Current.PipeToken;
    public static string AppUserModelId => Current.AppUserModelId;

    public static string InstallRoot
    {
        get
        {
            string root = Current.InstallRoot;
            return !string.IsNullOrWhiteSpace(root) && File.Exists(Path.Combine(root, "sc助手.exe"))
                ? root
                : AppContext.BaseDirectory;
        }
    }

    public static void SetInstallRoot(string installRoot)
    {
        string normalized;
        try { normalized = Path.GetFullPath(installRoot); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return; }
        lock (Gate)
        {
            var data = Current;
            if (string.Equals(data.InstallRoot, normalized, StringComparison.OrdinalIgnoreCase)) return;
            data.InstallRoot = normalized;
            Persist(data);
        }
    }

    public static string RuntimeAppRoot => Path.Combine(StorageDirectory, "runtime", Namespace, "app");
    public static string RuntimeRoot
    {
        get
        {
            string root = Path.Combine(StorageDirectory, "runtime", Namespace);
            Directory.CreateDirectory(root);
            return root;
        }
    }

    public static string ScopeText =>
        $"namespace={Namespace}\ndll={CoreDllName}\nmagic={MagicHex}\nmessage={MessageHex}\nmailbox={MailboxHex}\n";
}

/// <summary>Copies the built native tools to a per-install directory using random host/DLL file names.</summary>
internal static class RuntimeStaging
{
    private static readonly object Gate = new();

    /// <summary>Keep the relay-device sidecar in sync with a driver installed/changed while the app is running.</summary>
    public static void RefreshRelayFile(string sourceDirectory, string runtimeDirectory)
    {
        try
        {
            string source = Path.Combine(Path.GetFullPath(sourceDirectory), "relay-device.txt");
            string target = Path.Combine(runtimeDirectory, "relay-device.txt");
            if (File.Exists(source)) File.Copy(source, target, overwrite: true);
            else if (File.Exists(target)) File.Delete(target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
    }

    public static string? Prepare(string sourceDirectory, bool kernelRelay)
    {
        string source;
        try { source = Path.GetFullPath(sourceDirectory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return null; }
        string hostSource = Path.Combine(source, kernelRelay ? "league-skin-hybrid-host.exe" : "league-skin-core-host.exe");
        string dllSource = Path.Combine(source, "league-skin-core.dll");
        if (!File.Exists(hostSource) || !File.Exists(dllSource)) return null;
        try
        {
            lock (Gate)
            {
                string target = Path.Combine(RuntimeIdentity.RuntimeRoot, kernelRelay ? "hybrid" : "classic");
                Directory.CreateDirectory(target);
                string hostTarget = Path.Combine(target, RuntimeIdentity.HostName(kernelRelay));
                string dllTarget = Path.Combine(target, RuntimeIdentity.CoreDllName);
                string stamp = string.Join('|',
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(hostSource))),
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dllSource))),
                    RuntimeIdentity.Namespace, RuntimeIdentity.CoreDllName, RuntimeIdentity.MagicHex,
                    RuntimeIdentity.MessageHex, RuntimeIdentity.MailboxHex);
                string stampFile = Path.Combine(target, "stage.stamp");
                bool current = File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp
                    && File.Exists(hostTarget) && File.Exists(dllTarget);
                if (!current)
                {
                    foreach (string old in Directory.EnumerateFiles(target)) File.Delete(old);
                    File.Copy(hostSource, hostTarget, overwrite: true);
                    File.Copy(dllSource, dllTarget, overwrite: true);
                    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(file);
                        if (name is "league-skin-core-host.exe" or "league-skin-hybrid-host.exe"
                            or "league-skin-core.dll" or "SHA256SUMS.json" or "relay-device.txt") continue;
                        File.Copy(file, Path.Combine(target, name), overwrite: true);
                    }
                    File.WriteAllText(stampFile, stamp);
                }
                string relay = Path.Combine(source, "relay-device.txt");
                if (File.Exists(relay)) File.Copy(relay, Path.Combine(target, "relay-device.txt"), overwrite: true);
                File.WriteAllText(Path.Combine(target, "scope.txt"), RuntimeIdentity.ScopeText,
                    new System.Text.UTF8Encoding(false));
                return target;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
