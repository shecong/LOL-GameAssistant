namespace LOL_GameApi
{
    /// <summary>程序入口：配置应用启动环境与生命周期。</summary>
    public class Program
    {
        /// <summary>初始化应用运行环境并启动程序入口。</summary>
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            LOL_GameApi.Lounge.LoungeEndpoints.AddLounge(builder);
            Companion.CompanionEndpoints.AddCompanion(builder);

            // Add services to the container.

            builder.Services.AddControllers();
            // 注册业务服务（DataDragon 版本查询与缓存）
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<Lounge.PublicStats>();
            var operations = Admin.AdminEndpoints.Configure(builder);
            var reportEnabled = builder.Configuration.GetValue("LocalReport:Enabled", true);
            if (operations is not null || reportEnabled)
            {
                builder.Services.AddSingleton<Admin.AdminMetrics>();
                builder.Services.AddHostedService(sp => sp.GetRequiredService<Admin.AdminMetrics>());
            }
            if (reportEnabled) builder.Services.AddHostedService<Admin.LocalOperationsReport>();
            builder.Services.AddOptions<Services.DataDragonOptions>()
                .Bind(builder.Configuration.GetSection("DataDragon"))
                .Validate(o => o.CacheDuration > TimeSpan.Zero && o.RequestTimeout > TimeSpan.Zero &&
                    o.RequestTimeout <= TimeSpan.FromMinutes(1) && o.FailureCooldown > TimeSpan.Zero &&
                    o.MaxFailureCooldown >= o.FailureCooldown && o.MaxFailureCooldown <= TimeSpan.FromHours(1) &&
                    o.MaxResponseBytes is >= 1024 and <= 1024 * 1024, "Invalid DataDragon limits")
                .ValidateOnStart();
            builder.Services.AddHttpClient("DataDragon", client => client.Timeout = Timeout.InfiniteTimeSpan);
            builder.Services.AddSingleton(sp => new Services.DataDragonService(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient("DataDragon"),
                sp.GetRequiredService<ILogger<Services.DataDragonService>>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Services.DataDragonOptions>>()));
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.AddPolicy("lounge-connect", context => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                    { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
                options.AddPolicy("version", _ => System.Threading.RateLimiting.RateLimitPartition.GetConcurrencyLimiter(
                    "version", _ => new System.Threading.RateLimiting.ConcurrencyLimiterOptions
                    { PermitLimit = 32, QueueLimit = 0 }));
            });
            // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen();

            var app = builder.Build();

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }

            // 全局异常处理中间件（统一错误响应）
            app.UseMiddleware<LOL_GameApi.Middleware.ExceptionHandlingMiddleware>();

            Companion.CompanionEndpoints.UseCompanion(app);
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseAuthorization();

            app.MapControllers();
            LOL_GameApi.Lounge.LoungeEndpoints.MapLounge(app);
            Lounge.PublicStats.Map(app);
            operations?.Map(app);

            app.Run();
        }
    }
}
