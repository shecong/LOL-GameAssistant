using System.Net;
using LOL_GameApi.Companion;

// 独立宿主不加载现有 API 配置、环境中的 Kestrel 端点或命令行监听地址。
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
    EnvironmentName = Environments.Production
});
builder.Configuration.Sources.Clear();
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Companion:DatabasePath"] = Path.Combine(AppContext.BaseDirectory, "state", "companion.db")
});
builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Listen(IPAddress.Loopback, 5088);
});

builder.Services.AddWindowsService(options => options.ServiceName = "SCCompanionRelay");
builder.Logging.ClearProviders();
builder.Services.AddRouting();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = false;
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
});
builder.AddCompanion();

var app = builder.Build();
app.UseRouting();
app.UseCompanion();
app.UseRateLimiter();
app.Run();
