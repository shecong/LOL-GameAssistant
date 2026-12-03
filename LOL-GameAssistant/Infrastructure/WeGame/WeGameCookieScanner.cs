using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LOL_GameAssistant.Infrastructure.WeGame;

/// <summary>
/// 从 WeGame 的 CEF 进程内存里捞人才市场凭据。
///
/// 背景:人才市场要的 cookie 全是 session cookie,不落盘;CEF 的 Network/Cookies 里
/// 只有 qimei / pt2gguin。真正的票据存在浏览器进程的 CookieMonster 里,只能扫内存。
/// 本机实测:扫 <c>browser.exe</c> 的 rw- 区域能找到 <c>tgp_biz_ticket=</c>。
///
/// 客户端 manifest 已经是 requireAdministrator,所以这里不需要额外提权交互。
/// </summary>
public static class WeGameCookieScanner
{
    private const string TicketKey = "tgp_biz_ticket";
    private const int ChunkSize = 1 << 20;          // 1 MB / 次读取
    private const int HitWindow = 8192;             // 命中后向两侧各读 8 KB
    private const long MaxRegionSize = 512L << 20;  // 超大区域跳过
    private const uint MemCommit = 0x1000;
    private const uint PageNoAccess = 0x01;
    private const uint PageGuard = 0x100;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmRead = 0x0010;

    private static readonly byte[] Pattern = Encoding.ASCII.GetBytes(TicketKey);

    private static readonly Regex TicketRegex = new(
        @"tgp_biz_ticket=([0-9A-Fa-f]{64,1024})", RegexOptions.Compiled);

    private static readonly Regex TgpIdRegex = new(
        @"tgp_id=(\d{3,20})", RegexOptions.Compiled);

    private static readonly Regex UinRegex = new(
        @"uin=o?(\d{4,20})", RegexOptions.Compiled);

    /// <summary>扫描结果。</summary>
    public sealed record ScanReport(
        IReadOnlyList<WeGameCookie> Cookies,
        int Processes,
        long BytesRead,
        string Detail);

    /// <summary>扫描本机所有 WeGame CEF 进程，返回候选凭据（未验证有效性）。</summary>
    public static ScanReport Scan(TimeSpan budget, CancellationToken cancellationToken = default)
    {
        var found = new List<WeGameCookie>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        DateTime deadline = DateTime.UtcNow + budget;
        int processCount = 0;
        long bytesRead = 0;

        foreach (Process process in EnumerateCefProcesses())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline) break;
            processCount++;
            bytesRead += ScanProcess(process, deadline, cancellationToken, found, seen);
            if (found.Count >= 4) break;
        }

        string detail = processCount == 0
            ? "没找到 WeGame 的 CEF 进程（WeGame 没启动？）"
            : found.Count == 0
                ? $"扫了 {processCount} 个进程、{bytesRead / 1024 / 1024} MB，没找到票据（先在 WeGame 里打开一次人才市场页面）"
                : $"扫了 {processCount} 个进程，命中 {found.Count} 组候选";

        return new ScanReport(found, processCount, bytesRead, detail);
    }

    /// <summary>
    /// 从一段内存窗口的文本里提取凭据（纯函数，便于单测）。
    /// 内存里键值之间常被零字节打断，调用方需要先把非可见字符换成换行。
    /// </summary>
    public static IReadOnlyList<WeGameCookie> ExtractFromText(string? text)
    {
        var result = new List<WeGameCookie>();
        if (string.IsNullOrEmpty(text)) return result;

        string tgpId = TgpIdRegex.Match(text) is { Success: true } id ? id.Groups[1].Value : "";
        string uin = UinRegex.Match(text) is { Success: true } u ? u.Groups[1].Value : "";

        foreach (Match match in TicketRegex.Matches(text))
        {
            string ticket = WeGameCookie.NormalizeTicket(match.Groups[1].Value);
            if (!WeGameCookie.IsTicketShape(ticket)) continue;
            if (result.Any(c => c.Ticket == ticket)) continue;
            result.Add(new WeGameCookie
            {
                TgpId = tgpId,
                Ticket = ticket,
                Uin = uin.Length == 0 ? "" : "o" + uin,
            });
        }
        return result;
    }

    private static IEnumerable<Process> EnumerateCefProcesses()
    {
        string[] names = ["browser", "qbblink"];
        var list = new List<Process>();
        foreach (string name in names)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            foreach (Process p in processes)
            {
                if (IsWeGameCef(p)) list.Add(p);
                else p.Dispose();
            }
        }
        return list;
    }

    private static bool IsWeGameCef(Process process)
    {
        try
        {
            string? path = process.MainModule?.FileName;
            if (string.IsNullOrEmpty(path)) return false;
            string lower = path.ToLowerInvariant();
            return lower.Contains("wegame") || lower.Contains("qbcore") || lower.Contains("qbblink");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static long ScanProcess(
        Process process, DateTime deadline, CancellationToken cancellationToken,
        List<WeGameCookie> found, HashSet<string> seen)
    {
        long bytes = 0;
        IntPtr handle;
        try
        {
            handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, process.Id);
        }
        catch (Win32Exception)
        {
            return 0;
        }
        if (handle == IntPtr.Zero)
        {
            process.Dispose();
            return 0;
        }

        try
        {
            long address = 0x10000;
            var buffer = new byte[ChunkSize];
            while (address >= 0 && address < 0x7FFF_FFFF_FFFF)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > deadline) break;

                int querySize = Marshal.SizeOf<MemoryBasicInformation>();
                if (VirtualQueryEx(handle, (IntPtr)address, out MemoryBasicInformation info, (IntPtr)querySize) == IntPtr.Zero)
                    break;

                long baseAddress = info.BaseAddress.ToInt64();
                long regionSize = info.RegionSize.ToInt64();
                if (regionSize <= 0) break;

                bool readable = info.State == MemCommit &&
                                (info.Protect & PageNoAccess) == 0 &&
                                (info.Protect & PageGuard) == 0 &&
                                regionSize <= MaxRegionSize;

                if (readable)
                {
                    long offset = 0;
                    while (offset < regionSize)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (DateTime.UtcNow > deadline) break;

                        int want = (int)Math.Min(ChunkSize, regionSize - offset);
                        if (!ReadProcessMemory(handle, (IntPtr)(baseAddress + offset), buffer, (IntPtr)want, out IntPtr read) ||
                            read.ToInt64() <= 0)
                            break;

                        int got = (int)read.ToInt64();
                        bytes += got;
                        ScanBuffer(handle, (IntPtr)(baseAddress + offset), buffer.AsSpan(0, got), found, seen);
                        if (found.Count >= 6) return bytes;
                        offset += got;
                    }
                }

                long next = baseAddress + regionSize;
                if (next <= address) break;
                address = next;
            }
        }
        finally
        {
            CloseHandle(handle);
            process.Dispose();
        }
        return bytes;
    }

    private static void ScanBuffer(
        IntPtr handle, IntPtr baseAddress, ReadOnlySpan<byte> buffer,
        List<WeGameCookie> found, HashSet<string> seen)
    {
        int index = buffer.IndexOf(Pattern);
        if (index < 0) return;

        long preRead = Math.Min(HitWindow, index);
        long postRead = Math.Min(HitWindow, buffer.Length - index);
        int total = (int)(preRead + postRead);
        if (total <= 0) return;

        var window = new byte[total];
        if (!ReadProcessMemory(handle, baseAddress + (int)(index - preRead), window, (IntPtr)total, out IntPtr read) ||
            read.ToInt64() <= 0)
            return;

        string text = ToAsciiText(window.AsSpan(0, (int)read.ToInt64()));
        foreach (WeGameCookie cookie in ExtractFromText(text))
        {
            if (seen.Add(cookie.Ticket)) found.Add(cookie);
        }
    }

    /// <summary>把内存窗口转成可读文本：非可见字符与连续零字节换成换行，保留键值两侧。</summary>
    internal static string ToAsciiText(ReadOnlySpan<byte> window)
    {
        var builder = new StringBuilder(window.Length);
        bool lastBreak = false;
        foreach (byte b in window)
        {
            bool printable = b is >= 0x20 and < 0x7F;
            if (printable)
            {
                builder.Append((char)b);
                lastBreak = false;
            }
            else if (!lastBreak)
            {
                builder.Append('\n');
                lastBreak = true;
            }
        }
        return builder.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, IntPtr nSize, out IntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualQueryEx(
        IntPtr hProcess, IntPtr lpAddress, out MemoryBasicInformation lpBuffer, IntPtr dwLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
