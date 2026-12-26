using LOL.Companion;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;
using System.Threading.RateLimiting;

namespace LOL_GameApi.Companion;

public sealed class CompanionOptions
{
    public bool Enabled { get; set; } = true;
    public string DatabasePath { get; set; } = "data/companion.db";
    public int MaxConnections { get; set; } = 1000;
    public int MaxConnectionsPerIp { get; set; } = 40;
    public string[] AllowedOrigins { get; set; } = [];
}

public static class CompanionEndpoints
{
    public static void AddCompanion(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection("Companion").Get<CompanionOptions>() ?? new();
        builder.Services.AddSingleton(options);
        if (!options.Enabled) return;
        if (options.MaxConnections is < 1 or > 10000 || options.MaxConnectionsPerIp is < 1 or > 10000 ||
            string.IsNullOrWhiteSpace(options.DatabasePath))
            throw new InvalidOperationException("Invalid companion limits or database path.");

        // SignalR 的公共参数由 Lounge 注册。这里仅配置私有 Hub，不改聊天室的限制。
        builder.Services.AddSignalR().AddHubOptions<CompanionHub>(o =>
        {
            // 48 个选项、各关卡提示和回执，预留中文 JSON 转义空间。独立于休息室限额。
            o.MaximumReceiveMessageSize = 40 * 1024;
            o.MaximumParallelInvocationsPerClient = 1;
            o.EnableDetailedErrors = false;
            o.DisableImplicitFromServicesParameters = true;
        });
        builder.Services.AddRateLimiter(o => o.AddPolicy("companion-connect", context =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) })));
        builder.Services.AddSingleton<BindingStore>();
        builder.Services.AddSingleton<CompanionRelay>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<CompanionRelay>());
    }

    // 仅对手机伴侣的两个路径信任同机反向代理，保留本机管理页原有的来源判断。
    public static void UseCompanion(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<CompanionOptions>();
        if (!options.Enabled) return;
        app.UseWhen(c => c.Request.Path.StartsWithSegments(CompanionProtocol.HubPath) ||
                         c.Request.Path.StartsWithSegments("/companion"), branch =>
        {
            branch.UseForwardedHeaders(new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1
            });
            branch.Use(async (context, next) =>
            {
                var request = context.Request;
                if (!request.IsHttps && !LocalDashboardAccess.IsAllowed(context))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                if (request.Path.StartsWithSegments(CompanionProtocol.HubPath))
                {
                    // 原生 WebSocket 可能不带 Origin。实际授权始终以独立设备凭据为准。
                    string origin = request.Headers.Origin.ToString();
                    if (!request.Path.Equals(new PathString(CompanionProtocol.HubPath)) ||
                        request.QueryString.HasValue || !HttpMethods.IsGet(request.Method) ||
                        (origin.Length > 0 &&
                         !origin.Equals($"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase) &&
                         !options.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                }
                else
                {
                    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                    context.Response.Headers["Referrer-Policy"] = "no-referrer";
                    context.Response.Headers["Content-Security-Policy"] =
                        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
                        "img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self' wss: " +
                        (request.IsHttps ? "" : "ws://localhost:* ws://127.0.0.1:* ws://[::1]:* ") +
                        "; frame-ancestors 'none'; base-uri 'none'; object-src 'none'";
                    if (request.Path == "/companion")
                    {
                        context.Response.Redirect("/companion/");
                        return;
                    }
                    if (request.Path == "/companion/") request.Path = "/companion/index.html";
                    if (request.Path == "/companion/index.html") context.Response.Headers.CacheControl = "no-cache";
                }
                await next();
            });
        });

        string folder = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "companion");
        if (Directory.Exists(folder))
        {
            var files = new PhysicalFileProvider(folder);
            app.Lifetime.ApplicationStopped.Register(files.Dispose);
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files, RequestPath = "/companion" });
        }
        app.MapHub<CompanionHub>(CompanionProtocol.HubPath, o =>
        {
            o.Transports = HttpTransportType.WebSockets;
            o.TransportSendTimeout = TimeSpan.FromSeconds(10);
            o.WebSockets.CloseTimeout = TimeSpan.FromSeconds(3);
        }).RequireRateLimiting("companion-connect");
    }
}
