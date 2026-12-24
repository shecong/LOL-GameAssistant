using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Helper;

/// <summary>游戏内换肤只在 Windows 11（Build 22000+）生效；Windows 10 及以下应改用游戏外换肤。</summary>
public static class WindowsInGameSkinSupport
{
    /// <summary>Windows 11 的首个正式版本 Build；更低的 Build 即 Windows 10 及以下。</summary>
    public const int MinimumBuild = 22000;

    public const string UnsupportedMessage =
        "当前系统为 Windows 10 或更低版本，游戏内换肤在这些系统上没有效果。请改用「游戏外换肤」功能。";

    /// <summary>当前系统是否支持游戏内换肤。</summary>
    public static bool IsSupported => OperatingSystem.IsWindows() && IsSupportedBuild(CurrentBuild);

    /// <summary>Build 22000 及以上为 Windows 11；更低的 Build 为 Windows 10 或更早版本。</summary>
    public static bool IsSupportedBuild(int build) => build >= MinimumBuild;

    /// <summary>读取真实的系统 Build（RtlGetVersion，不受兼容性清单中的版本号影响）。</summary>
    public static int CurrentBuild
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return 0;
            try
            {
                var info = new OsVersionInfo
                {
                    Size = (uint)Marshal.SizeOf<OsVersionInfo>(),
                    ServicePack = new char[128]
                };
                if (RtlGetVersion(ref info) == 0) return (int)info.BuildNumber;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
            return Environment.OSVersion.Version.Build;
        }
    }

    [DllImport("ntdll.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RtlGetVersion(ref OsVersionInfo versionInfo);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OsVersionInfo
    {
        public uint Size;
        public uint MajorVersion;
        public uint MinorVersion;
        public uint BuildNumber;
        public uint PlatformId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public char[] ServicePack;
    }
}
