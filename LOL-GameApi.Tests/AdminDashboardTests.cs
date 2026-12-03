using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using LOL_GameApi.Admin;
using LOL_GameApi.Lounge;
using LOL_GameApi.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LOL_GameApi.Tests;

public sealed class AdminDashboardTests
{
    private const string Password = "integration-test-secret-never-use-in-production";
    private static string Credentials(string password) => Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + password));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RejectsForwardedRequestsForAllDashboardPaths(bool enabled, bool development)
    {
        await using var app = Build(enabled, development, new ManualClock());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Basic", Credentials(Password));
        http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        foreach (var path in new[] { "/admin", "/admin/api/live", "/admin/api/engagement", "/stats" })
        {
            using var response = await http.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Empty(response.Headers.WwwAuthenticate);
        }

        http.DefaultRequestHeaders.Remove("X-Forwarded-Proto");
        http.DefaultRequestHeaders.Host = "example.invalid";
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public void LoopbackHostDoesNotPermitNonLoopbackConnections()
    {
        var http = new DefaultHttpContext();
        http.Request.Host = new HostString("127.0.0.1", 5000);
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        http.Connection.LocalIpAddress = IPAddress.Loopback;
        Assert.False(LocalDashboardAccess.IsAllowed(http));
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Connection.LocalIpAddress = IPAddress.Parse("192.0.2.7");
        Assert.False(LocalDashboardAccess.IsAllowed(http));
    }

    [Fact]
    public async Task PublicStatsOnPlainHttpShowsOnlyAggregateCountsAndExpiresOldSessions()
    {
        var clock = new ManualClock();
        await using var app = Build(false, false, clock);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        var room = app.Services.GetRequiredService<LoungeRoom>();
        room.Connect("a", "install-hash-1", "private-ip", () => { });
        room.Connect("b", "install-hash-2", "private-ip", () => { });
        room.Connect("not-reported", "install-hash-3", "private-ip", () => { });
        var presence = new LOL.Lounge.LoungePresence("secret-puuid", "private-name", "HN1", "secret-region",
            "private-status", AppVersion: "9.8.7");
        room.Update("a", presence);
        room.Update("b", presence);

        using var response = await http.GetAsync("/stats");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("""id="online-installs">2""", html);
        Assert.Contains("""id="online-players">1""", html);
        foreach (var value in new[] { "secret-puuid", "private-name", "install-hash", "private-ip", "secret-region", "private-status", "9.8.7" })
            Assert.DoesNotContain(value, html);

        clock.Advance(46);
        Assert.Contains("""id="online-installs">0""", await http.GetStringAsync("/stats"));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task PublicStatsCanBeDisabled()
    {
        await using var app = Build(false, false, new ManualClock(), publicStats: false);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/stats")).StatusCode);
    }

    [Fact]
    public async Task ProductionAcceptsAdminLoginOverActualTls()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
        await using var app = Build(true, false, new ManualClock(), certificate);
        await app.StartAsync();
        using var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, presented, _, _) => presented?.Thumbprint == certificate.Thumbprint
        };
        using var http = new HttpClient(handler) { BaseAddress = new(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Basic", Credentials(Password));
        Assert.StartsWith("https://", app.Urls.Single());
        Assert.Contains("运营后台", await http.GetStringAsync("/admin"));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.NotFound)]
    public async Task PasswordAloneEnablesAdminOnProductionLoopbackHttp(bool? enabled, HttpStatusCode status)
    {
        await using var app = Build(enabled, false, new ManualClock());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Basic", Credentials(Password));
        Assert.Equal(status, (await http.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task ProtectsAllResourcesAndReportsSanitizedOnlineDataAndConnectionEvents()
    {
        var clock = new ManualClock();
        await using var app = Build(true, true, clock);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        foreach (var path in new[] { "/admin", "/admin/dashboard.css", "/admin/dashboard.js", "/admin/api/live", "/admin/api/engagement" })
        {
            using var response = await http.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Basic", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            Assert.True(response.Headers.CacheControl!.NoStore);
        }
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Credentials("incorrect"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/admin")).StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Credentials(Password));
        Assert.Contains("运营后台", await http.GetStringAsync("/admin"));
        Assert.Contains("async function refresh", await http.GetStringAsync("/admin/dashboard.js"));
        Assert.Contains("color-scheme", await http.GetStringAsync("/admin/dashboard.css"));

        var room = app.Services.GetRequiredService<LoungeRoom>();
        room.Connect("closing", "install-closing", "private-ip", () => { });
        clock.Advance(44);
        room.Connect("a", "install-a", "private-ip", () => { });
        room.Update("a", new("secret-puuid", "private-name", "HN1", "艾欧尼亚", "对局中", false, AppVersion: "1.2.3"));
        room.Connect("duplicate-install", "install-a", "private-ip", () => { });
        room.Connect("b", "install-b", "private-ip", () => { });
        room.Update("b", new("secret-puuid", "private-name", "HN1", "艾欧尼亚", "对局中", false, AppVersion: "1.2.3"));
        room.Connect("other-platform", "install-b", "private-ip", () => { });
        room.Update("other-platform", new("secret-puuid", "private-name", "HN2", "其他大区", "大厅", AppVersion: "1.2.3"));
        room.Connect("anon", "install-anon", "private-ip", () => { });
        room.Update("anon", new("", "未登录玩家", "", "未知大区", "未登录 LOL"));
        room.Connect("disconnected", "install-disconnected", "private-ip", () => { });
        room.Remove("disconnected");
        clock.Advance(2);
        room.StaleConnections();
        room.StaleConnections();
        using var responseOk = await http.GetAsync("/admin/api/live");
        Assert.True(responseOk.Headers.CacheControl!.NoStore);
        Assert.Contains("frame-ancestors 'none'", Assert.Single(responseOk.Headers.GetValues("Content-Security-Policy")));
        var body = await responseOk.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var data = json.RootElement;
        Assert.Equal(3, data.GetProperty("onlineInstalls").GetInt32());
        Assert.Equal(2, data.GetProperty("identifiedPlayers").GetInt32());
        Assert.Equal(1, data.GetProperty("anonymousInstalls").GetInt32());
        Assert.Equal(6, data.GetProperty("connections").GetInt32());
        Assert.Equal(3, data.GetProperty("members").GetArrayLength());
        Assert.Equal("1.2.3", data.GetProperty("targetVersion").GetString());
        Assert.Contains(data.GetProperty("members").EnumerateArray(), m => m.GetProperty("status").GetString() == "活动已隐藏");
        foreach (var secret in new[] { "secret-puuid", "private-name", "private-ip", "install-a", "对局中" })
            Assert.DoesNotContain(secret, body);
        var events = data.GetProperty("events");
        Assert.Equal(1, events.GetProperty("disconnects").GetInt32());
        Assert.Equal(1, events.GetProperty("presenceTimeouts").GetInt32());
        Assert.False(data.GetProperty("dataDragon").GetProperty("hasCache").GetBoolean());
    }

    [Fact]
    public async Task EngagementUsesBeijingDayRetentionAndDistinctSendingInstalls()
    {
        var clock = new ManualClock();
        string path = Path.Combine(Path.GetTempPath(), $"lol-operations-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new LoungeStore(path, 3, clock);
            using var db = new SqliteConnection($"Data Source={path};Pooling=False");
            await db.OpenAsync();
            var now = clock.GetUtcNow(); // 2026-12-03 00:05 in Beijing.
            var rows = new (string Kind, string Sender, DateTimeOffset At)[]
            {
                ("chat", "a", now.AddMinutes(-10)), ("mention", "a", now.AddMinutes(-4)),
                ("sticker", "b", now.AddMinutes(-3)), ("recruit", "b", now.AddMinutes(-2)),
                ("deleted", "d", now.AddMinutes(-2)), ("victory", "e", now.AddMinutes(-2)),
                ("chat", "outside-retention", now.AddDays(-4)), ("chat", "future", now.AddMinutes(1))
            };
            for (int i = 0; i < rows.Length; i++)
            {
                using var stmt = db.CreateCommand();
                stmt.CommandText = "INSERT INTO messages(dedup,clientId,senderId,name,region,kind,text,sentAt) VALUES($id,'',$sender,'','',$kind,'',$at)";
                stmt.Parameters.AddWithValue("$id", i.ToString());
                stmt.Parameters.AddWithValue("$sender", rows[i].Sender);
                stmt.Parameters.AddWithValue("$kind", rows[i].Kind);
                stmt.Parameters.AddWithValue("$at", rows[i].At.ToString("O"));
                await stmt.ExecuteNonQueryAsync();
            }
            var data = await store.ReadEngagementAsync(now, default);
            Assert.Equal(new EngagementCounts(2, 2, 1), data.Today);
            Assert.Equal(new EngagementCounts(3, 2, 1), data.SevenDays);
            Assert.True(data.PartialSevenDays);
            using var count = db.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM messages";
            Assert.Equal(8L, await count.ExecuteScalarAsync()); // Reading the dashboard never prunes data.
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private static WebApplication Build(bool? enabled, bool development, TimeProvider clock,
        X509Certificate2? certificate = null, bool publicStats = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = development ? "Development" : "Production" });
        if (certificate is null) builder.WebHost.UseUrls("http://127.0.0.1:0");
        else builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(certificate)));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Operations:Enabled"] = enabled?.ToString(),
            ["Operations:Password"] = Password,
            ["Operations:TargetClientVersion"] = "1.2.3",
            ["PublicStats:Enabled"] = publicStats ? null : "false"
        });
        builder.AddLounge();
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton<PublicStats>();
        builder.Services.AddSingleton(new DataDragonService(new HttpClient(new MustNotCallUpstream()),
            NullLogger<DataDragonService>.Instance, clock, Options.Create(new DataDragonOptions())));
        var endpoints = AdminEndpoints.Configure(builder);
        if (endpoints is not null)
        {
            builder.Services.AddSingleton<AdminMetrics>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<AdminMetrics>());
        }
        var app = builder.Build();
        PublicStats.Map(app);
        endpoints?.Map(app);
        return app;
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 2, 16, 5, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now.UtcTicks;
        public void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class MustNotCallUpstream : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Dashboard must not request DataDragon.");
    }
}
