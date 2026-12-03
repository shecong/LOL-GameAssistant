using System.Globalization;
using System.Net;
using System.Text;
using LOL_GameApi.Lounge;
using LOL_GameApi.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace LOL_GameApi.Admin;

internal sealed class LocalOperationsReport(LoungeRoom room, AdminMetrics metrics, DataDragonService dataDragon,
    IServiceProvider services, TimeProvider clock, IWebHostEnvironment environment,
    IOptions<LoungeOptions> settings, ILogger<LocalOperationsReport> logger) : BackgroundService
{
    private const string FileName = "operations.html";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        string database;
        try { database = Path.GetFullPath(settings.Value.DatabasePath, environment.ContentRootPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            logger.LogWarning(ex, "Cannot locate the directory for the local operations report");
            return;
        }
        var path = Path.Combine(Path.GetDirectoryName(database)!, FileName);
        // A snapshot is deliberately never served by HTTP. Avoid overwriting a database or exporting into wwwroot.
        if (Path.GetFileName(database).Equals(FileName, StringComparison.OrdinalIgnoreCase) ||
            environment.WebRootPath is { Length: > 0 } webRoot && !IsOutside(webRoot, path))
        {
            logger.LogWarning("Local operations report path is unsafe; report generation is disabled");
            return;
        }
        logger.LogInformation("Local operations report: {Path}", path);
        bool writeFailed = false;
        do
        {
            try
            {
                var online = room.ReadOnlineSnapshot();
                var (_, points, events) = metrics.ReadRecent(online);
                LoungeEngagement? engagement = null;
                try
                {
                    engagement = await metrics.ReadEngagementAsync(services.GetRequiredService<LoungeStore>(), stoppingToken);
                }
                catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
                {
                    logger.LogDebug(ex, "Engagement is temporarily unavailable for local report");
                }
                await WriteSnapshotAsync(path, Render(online, points, events, engagement, dataDragon.GetStatus()), stoppingToken);
                if (writeFailed) logger.LogInformation("Local operations report writing recovered");
                writeFailed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!writeFailed) logger.LogWarning(ex, "Cannot write local operations report to {Path}", path);
                writeFailed = true;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static bool IsOutside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static async Task WriteSnapshotAsync(string path, string html, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".operations-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, html, Encoding.UTF8, token);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static string Render(LoungeOnlineSnapshot online, OnlinePoint[] trend, ConnectionEvents events,
        LoungeEngagement? engagement, DataDragonStatus upstream)
    {
        static string Time(DateTimeOffset? value) => value?.ToOffset(TimeSpan.FromHours(8))
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "—";
        static string Breakdown(IEnumerable<OnlineBreakdown> entries)
        {
            var rows = string.Concat(entries.Take(30).Select(x => $"<tr><td>{WebUtility.HtmlEncode(x.Label)}</td><td>{x.Count}</td></tr>"));
            return rows.Length == 0 ? "<tr><td colspan='2'>暂无数据</td></tr>" : rows;
        }
        static string EngagementRow(string label, EngagementCounts x) =>
            $"<tr><td>{label}</td><td>{x.Messages}</td><td>{x.SenderInstalls}</td><td>{x.Recruitments}</td></tr>";

        var peak = trend.Length == 0 ? "暂无分钟采样" :
            $"助手峰值 {trend.Max(x => x.Installs)} · 玩家峰值 {trend.Max(x => x.Players)} · {trend.Length} 个采样点";
        var interaction = engagement is null
            ? "<p>互动统计暂不可用。</p>"
            : $"""
              <p>按北京时间；去重发言安装数不是助手日活。{(engagement.PartialSevenDays ? "数据保留策略未覆盖完整区间。" : "")}</p>
              <table><thead><tr><th>区间</th><th>发言</th><th>去重发言安装</th><th>招募发布</th></tr></thead><tbody>
                {EngagementRow("今日", engagement.Today)}
                {EngagementRow("近 7 个自然日（含今日）", engagement.SevenDays)}
              </tbody></table>
              """;
        return $$"""
            <!doctype html>
            <html lang="zh-CN"><head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta http-equiv="refresh" content="15">
              <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
              <title>LOL API · 本地运营报表</title>
              <style>
                :root{color-scheme:dark}body{margin:0;background:#111a20;color:#edf5f4;font:16px/1.6 system-ui,sans-serif}
                main{max-width:960px;margin:28px auto;padding:0 16px}h1,h2,p{margin:0 0 8px}p{color:#b3c4ca}
                section{background:#1a292f;border:1px solid #34464d;border-radius:10px;padding:16px;margin:12px 0;overflow:auto}
                .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:12px}
                .grid section{margin:0}strong{color:#82e7c7}table{width:100%;border-collapse:collapse;text-align:left}
                td,th{padding:6px;border-bottom:1px solid #34464d;overflow-wrap:anywhere}
              </style>
            </head><body><main>
              <h1>LOL API · 本地运营报表</h1>
              <p>快照时间：<time>{{Time(online.At)}}</time>（北京时间） · 每 15 秒更新。时间不变表示当前文件未收到新快照。</p>
              <section><h2>实时在线</h2>
                <p>在线助手 <strong id="report-installs">{{online.OnlineInstalls}}</strong> · 已识别玩家 <strong id="report-players">{{online.IdentifiedPlayers}}</strong> · 未识别安装 {{online.AnonymousInstalls}}</p>
                <p>只统计连接本服务并上报心跳的助手，安装数与玩家数不相加。</p>
                <p>近一小时分钟采样：{{peak}}（重启后重新采样）。</p>
              </section>
              <div class="grid">
                <section><h2>当前版本（按安装）</h2><table><tbody>{{Breakdown(online.Versions)}}</tbody></table></section>
                <section><h2>当前大区（按玩家）</h2><table><tbody>{{Breakdown(online.Regions)}}</tbody></table></section>
              </div>
              <section><h2>休息室互动</h2>{{interaction}}</section>
              <section><h2>服务监控</h2>
                <p>连接容量：{{online.Connections}} / {{online.Capacity}} · 近期断开 {{events.Disconnects}} · 心跳超时 {{events.PresenceTimeouts}}（自 {{Time(events.Since)}}）</p>
                <p>Data Dragon：{{(!upstream.HasCache ? "尚无缓存" : upstream.IsStale ? "缓存已过期" : "缓存可用")}} · 最近成功刷新 {{Time(upstream.LastSuccess)}} · 连续失败 {{upstream.ConsecutiveFailures}}</p>
              </section>
            </main></body></html>
            """;
    }
}
