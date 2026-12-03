using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.WeGame;

/// <summary>凭据来源，用于 UI 提示与排障。</summary>
public enum WeGameCookieSource
{
    None = 0,
    Cache = 1,
    Manual = 2,
    MemoryScan = 3,
}

/// <summary>
/// WeGame 凭据的存取与刷新：
///   ① 先读本地缓存（DPAPI 加密）
///   ② 缓存失效或快到期再扫 WeGame CEF 内存
///   ③ 都拿不到就由 UI 让用户手动粘贴
/// 实测寿命约 90 分钟，本地按抓取时间倒计时，实际有效性仍以 GetRoomList 探活为准。
/// </summary>
public sealed class WeGameCookieProvider
{
    /// <summary>
    /// 实测（2026-12-03）：票据在抓取后约 85~95 分钟内有效，
    /// 18:59 抓到的票 19:49 仍返回 0，19:59 返回 8025004。按 90 分钟估算。
    /// </summary>
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(90);

    /// <summary>剩余寿命低于该阈值时，下一次连接会主动换一张新票。</summary>
    private static readonly TimeSpan RefreshThreshold = TimeSpan.FromMinutes(10);

    private static readonly string StoreDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOL-GameAssistant");

    private readonly string _storePath;
    private readonly Func<WeGameCookie?, CancellationToken, Task<bool>> _validator;

    public WeGameCookieProvider(
        Func<WeGameCookie?, CancellationToken, Task<bool>> validator,
        string? storePath = null)
    {
        _validator = validator;
        _storePath = storePath ?? Path.Combine(StoreDirectory, "wegame-cookie.bin");
    }

    public WeGameCookie? Cookie { get; private set; }

    public WeGameCookieSource Source { get; private set; } = WeGameCookieSource.None;

    /// <summary>票据的获取时间（缓存文件写入时间）。</summary>
    public DateTimeOffset? ObtainedAt { get; private set; }

    /// <summary>最近一次探活成功的时间。</summary>
    public DateTimeOffset? VerifiedAt { get; private set; }

    public string SourceText => Source switch
    {
        WeGameCookieSource.Cache => "本地缓存",
        WeGameCookieSource.Manual => "手动粘贴",
        WeGameCookieSource.MemoryScan => "内存扫描",
        _ => "未连接",
    };

    /// <summary>按 90 分钟寿命估算的剩余可用时间；不知道获取时间时返回 null。</summary>
    public TimeSpan? Remaining
    {
        get
        {
            if (ObtainedAt is null) return null;
            TimeSpan left = TicketLifetime - (DateTimeOffset.Now - ObtainedAt.Value);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>给 UI 用的一句话有效期提示。</summary>
    public string FreshnessText => Remaining is { } left
        ? left == TimeSpan.Zero ? "已过期，需要重新获取" : $"剩约 {Math.Max(0, (int)left.TotalMinutes)} 分钟"
        : "有效期未知";

    public WeGameCookie? LoadCached()
    {
        try
        {
            if (!File.Exists(_storePath)) return null;
            byte[] cipher = File.ReadAllBytes(_storePath);
            byte[]? plain = DataProtection.Unprotect(cipher);
            if (plain is null) return null;
            string raw = Encoding.UTF8.GetString(plain);
            WeGameCookie? cookie = WeGameCookie.Parse(raw);
            if (cookie is null || !cookie.IsUsable) return null;
            Cookie = cookie;
            Source = WeGameCookieSource.Cache;
            ObtainedAt = File.GetLastWriteTime(_storePath);
            return cookie;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(WeGameCookie cookie, WeGameCookieSource source)
    {
        Cookie = cookie;
        Source = source;
        ObtainedAt = DateTimeOffset.Now;
        VerifiedAt = DateTimeOffset.Now;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            byte[] plain = Encoding.UTF8.GetBytes(cookie.ToHeader());
            File.WriteAllBytes(_storePath, DataProtection.Protect(plain));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 落盘失败不影响本次会话使用
        }
    }

    public void Clear()
    {
        Cookie = null;
        Source = WeGameCookieSource.None;
        ObtainedAt = null;
        VerifiedAt = null;
        try
        {
            if (File.Exists(_storePath)) File.Delete(_storePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>手动粘贴：解析并落盘，返回是否可用（不含联网验证）。</summary>
    public bool AcceptManual(string? raw)
    {
        WeGameCookie? cookie = WeGameCookie.Parse(raw);
        if (cookie is null || !cookie.IsUsable) return false;
        Save(cookie, WeGameCookieSource.Manual);
        return true;
    }

    /// <summary>
    /// 按「缓存 → 内存扫描」的顺序拿一份可用凭据。
    /// 缓存仍有效但剩余寿命不足 10 分钟时，会顺手换一张新票（换不到就继续用旧的）。
    /// 返回 null 表示没拿到有效票据。
    /// </summary>
    public async Task<WeGameCookie?> AcquireAsync(
        bool allowScan, CancellationToken cancellationToken = default)
    {
        WeGameCookie? cached = Cookie ?? LoadCached();
        if (cached is not null && await _validator(cached, cancellationToken).ConfigureAwait(false))
        {
            VerifiedAt = DateTimeOffset.Now;
            if (Source == WeGameCookieSource.None) Source = WeGameCookieSource.Cache;

            bool expiring = Remaining is not { } left || left <= RefreshThreshold;
            if (!allowScan || !expiring) return cached;

            WeGameCookie? refreshed = await ScanAndValidateAsync(cancellationToken).ConfigureAwait(false);
            return refreshed ?? cached;
        }

        if (!allowScan) return null;
        return await ScanAndValidateAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<WeGameCookie?> ScanAndValidateAsync(CancellationToken cancellationToken)
    {
        WeGameCookieScanner.ScanReport report =
            WeGameCookieScanner.Scan(TimeSpan.FromSeconds(25), cancellationToken);
        foreach (WeGameCookie candidate in report.Cookies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await _validator(candidate, cancellationToken).ConfigureAwait(false)) continue;
            Save(candidate, WeGameCookieSource.MemoryScan);
            return candidate;
        }
        return null;
    }

    /// <summary>探活当前凭据。</summary>
    public async Task<bool> RevalidateAsync(CancellationToken cancellationToken = default)
    {
        if (Cookie is null) return false;
        bool ok = await _validator(Cookie, cancellationToken).ConfigureAwait(false);
        if (ok) VerifiedAt = DateTimeOffset.Now;
        return ok;
    }
}
