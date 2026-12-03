using System.Globalization;

namespace LOL_GameApi.Lounge;

internal sealed class PublicStats(LoungeRoom room, TimeProvider clock)
{
    private readonly object _gate = new();
    private long _renderedAt;
    private string? _page;

    public static void Map(WebApplication app)
    {
        if (!app.Configuration.GetValue("PublicStats:Enabled", true)) return;
        app.MapGet("/stats", IResult (HttpContext http, PublicStats stats) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!LocalDashboardAccess.IsAllowed(http)) return Results.NotFound();
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
            return Results.Content(stats.GetPage(), "text/html; charset=utf-8");
        }).AllowAnonymous().ExcludeFromDescription();
    }

    private string GetPage()
    {
        lock (_gate)
        {
            var tick = clock.GetTimestamp();
            if (_page is not null && clock.GetElapsedTime(_renderedAt, tick) < TimeSpan.FromSeconds(5)) return _page;

            var (installs, players) = room.ReadPublicOnlineCounts();
            var beijing = clock.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _renderedAt = tick;
            return _page = $$"""
                <!doctype html>
                <html lang="zh-CN">
                <head>
                  <meta charset="utf-8">
                  <meta name="viewport" content="width=device-width, initial-scale=1">
                  <meta http-equiv="refresh" content="10">
                  <title>LOL 助手 · 在线人数</title>
                  <style>
                    :root{color-scheme:dark}body{background:#111a20;color:#edf5f4;font:16px/1.6 system-ui,sans-serif;margin:0}
                    main{max-width:640px;margin:8vh auto;padding:24px}h1{margin:0 0 8px}p{color:#b3c4ca}
                    dl{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:12px}
                    dl div{background:#1b2a31;border:1px solid #34464d;border-radius:12px;padding:16px}
                    dd{margin:0;color:#82e7c7;font-size:2rem;font-weight:700;font-variant-numeric:tabular-nums}
                  </style>
                </head>
                <body><main>
                  <h1>LOL 助手 · 在线人数</h1>
                  <p>本页仅可在服务器本机访问。只统计已连接到本服务器、近期有心跳的助手。</p>
                  <dl>
                    <div><dt>在线助手</dt><dd id="online-installs">{{installs}}</dd></div>
                    <div><dt>已识别 LOL 玩家</dt><dd id="online-players">{{players}}</dd></div>
                  </dl>
                  <p>更新时间：<time>{{beijing}}</time>（北京时间） · 每 10 秒刷新</p>
                  <p>助手按安装去重，玩家按账号和平台去重；两项不相加。</p>
                </main></body>
                </html>
                """;
        }
    }
}
