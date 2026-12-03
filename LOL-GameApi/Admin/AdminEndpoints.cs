using System.Security.Cryptography;
using System.Text;
using LOL_GameApi.Lounge;
using LOL_GameApi.Services;

namespace LOL_GameApi.Admin;

internal sealed class AdminEndpoints(string password, string? targetVersion)
{
    private readonly byte[] _credentialHash = SHA256.HashData(Encoding.UTF8.GetBytes("admin:" + password));

    public static AdminEndpoints? Configure(WebApplicationBuilder builder)
    {
        var secret = builder.Configuration["Operations:Password"];
        if (!(builder.Configuration.GetValue<bool?>("Operations:Enabled") ?? !string.IsNullOrEmpty(secret)))
            return null;
        if (secret is null || secret.Length is < 32 or > 256 || secret.Any(c => c is < '!' or > '~'))
            throw new InvalidOperationException("Operations:Password must contain 32–256 printable ASCII characters without spaces.");
        var target = builder.Configuration["Operations:TargetClientVersion"]?.Trim();
        if (!string.IsNullOrEmpty(target))
        {
            if (target.Length > 32 || !Version.TryParse(target, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0)
                throw new InvalidOperationException("Operations:TargetClientVersion must have three components, such as 1.2.3.");
            target = parsed.ToString(3);
        }
        return new(secret, target);
    }

    public void Map(WebApplication app)
    {
        var group = app.MapGroup("/admin").ExcludeFromDescription();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var headers = http.Response.Headers;
            headers.CacheControl = "no-store";
            headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            if (!LocalDashboardAccess.IsAllowed(http)) return Results.NotFound();
            if (!IsAuthorized(http.Request.Headers.Authorization.ToString()))
            {
                headers.WWWAuthenticate = "Basic realm=\"LOL Operations\", charset=\"UTF-8\"";
                return Results.Unauthorized();
            }
            return await next(context);
        });
        group.MapGet("/", () => Asset("dashboard.html", "text/html; charset=utf-8"));
        group.MapGet("/dashboard.css", () => Asset("dashboard.css", "text/css; charset=utf-8"));
        group.MapGet("/dashboard.js", () => Asset("dashboard.js", "text/javascript; charset=utf-8"));
        group.MapGet("/api/live", (HttpContext http) =>
        {
            var services = http.RequestServices;
            var online = services.GetRequiredService<LoungeRoom>().ReadOnlineSnapshot();
            var (startedAt, points, events) = services.GetRequiredService<AdminMetrics>().ReadRecent(online);
            return Results.Ok(new
            {
                online.At, online.OnlineInstalls, online.IdentifiedPlayers, online.AnonymousInstalls, online.Connections,
                online.Capacity, online.Versions, online.Regions, online.Members, TargetVersion = targetVersion,
                StartedAt = startedAt, Trend = points, Events = events,
                ServerVersion = typeof(Program).Assembly.GetName().Version?.ToString(),
                DataDragon = services.GetRequiredService<DataDragonService>().GetStatus()
            });
        });
        group.MapGet("/api/engagement", async (HttpContext http) =>
        {
            var services = http.RequestServices;
            return Results.Ok(await services.GetRequiredService<AdminMetrics>()
                .ReadEngagementAsync(services.GetRequiredService<LoungeStore>(), http.RequestAborted));
        });
    }

    private bool IsAuthorized(string authorization)
    {
        if (authorization.Length > 512 || !authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            return false;
        Span<byte> decoded = stackalloc byte[384];
        if (!Convert.TryFromBase64Chars(authorization.AsSpan(6), decoded, out var written)) return false;
        return CryptographicOperations.FixedTimeEquals(_credentialHash, SHA256.HashData(decoded[..written]));
    }

    private static IResult Asset(string name, string contentType) => Results.Stream(
        typeof(AdminEndpoints).Assembly.GetManifestResourceStream("LOL_GameApi.Admin." + name)!, contentType);
}
