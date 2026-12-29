using LOL.Companion;
using LOL_GameApi.Companion;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Xunit;

namespace LOL_GameApi.Tests;

public sealed class CompanionMayhemProtocolTests
{
    // 固定 3671b20 的协议，避免新旧两端共享同一 DTO 导致兼容性测试失效。
    private sealed record OldPlayer(bool Ally, bool Self, string Champion, string Position,
        int? Level, int? Kills, int? Deaths, int? Assists, int? Cs);
    private sealed record OldSnapshot(bool ClientOnline, string Phase, string Mode, string Champion,
        int? GameSeconds, int? AllyKills, int? EnemyKills, int? Kills, int? Deaths, int? Assists, int? Cs,
        int? Level, int? Gold = null, OldPlayer[]? Players = null);

    private static readonly OldSnapshot Legacy = new(true, "playing", "海克斯大乱斗", "寒冰射手",
        360, 10, 5, 3, 1, 4, 39, 7, 1300, [new(true, true, "寒冰射手", "下路", 7, 3, 1, 4, 39)]);

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!;
    private static CompanionSnapshot Extended() => Parse<CompanionSnapshot>(Json(Legacy)) with
    {
        Players = [new(true, true, "寒冰射手", "下路", 7, 3, 1, 4, 39, [3006])],
        Mayhem = new(new string('a', 32), 22, [new(3006, "狂战士胫甲")], false, 0,
            new([1001, 0, 1002, 0], 15), [new([1036], [3006, 3031, 3036], [3085])],
            [new(3085, "卢安娜的飓风")], [1001, 1002])
    };

    [Fact]
    public void LegacyRelayDropsOnlyTheExtensionAndOrdinaryFramesRemainByteCompatible()
    {
        string stripped = Json(Parse<OldSnapshot>(Json(Extended())));
        Assert.Equal(Json(Legacy), stripped);
        var received = Parse<CompanionSnapshot>(stripped);
        Assert.Null(received.Mayhem);
        Assert.Null(Assert.Single(received.Players!).ItemIds);
        Assert.Equal(stripped, Json(received));
        var idle = Parse<CompanionSnapshot>("""{"clientOnline":true,"phase":"idle","mode":"","champion":""}""");
        Assert.Null(idle.Players);
        Assert.Null(idle.Gold);
        Assert.Null(idle.Mayhem);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PairedWebSocketsRelayLegacyAndExtendedFrames(bool oldDesktop)
    {
        var folder = Directory.CreateTempSubdirectory("companion-test-");
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration["Companion:DatabasePath"] = Path.Combine(folder.FullName, "binding.db");
            builder.Services.AddSingleton(TimeProvider.System);
            builder.AddCompanion();
            await using var app = builder.Build();
            app.UseRateLimiter();
            app.UseCompanion();
            await app.StartAsync();
            HubConnection Connect() => new HubConnectionBuilder()
                .WithUrl(app.Urls.Single() + CompanionProtocol.HubPath, o =>
                {
                    o.Transports = HttpTransportType.WebSockets;
                    o.SkipNegotiation = true;
                }).Build();
            await using var pc = Connect();
            await using var phone = Connect();
            var pending = new TaskCompletionSource<PairRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.On<PairRequest>("PairPending", request => { pending.TrySetResult(request); });
            phone.On<JsonElement>("Snapshot", snapshot => { received.TrySetResult(snapshot); });
            await pc.StartAsync();
            await phone.StartAsync();
            Assert.True(await pc.InvokeAsync<bool>("HelloDesktop", new string('B', 64), "电脑"));
            Assert.False(await pc.InvokeAsync<bool>("Publish", Legacy));
            var code = await pc.InvokeAsync<PairCode>("CreateCode");
            Assert.True(await phone.InvokeAsync<bool>("RequestPair", code.Code, "手机"));
            var review = await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await pc.InvokeAsync<bool>("Decide", review.RequestId, true));
            Assert.False(await phone.InvokeAsync<bool>("Publish", Legacy));

            var current = Extended();
            if (oldDesktop)
            {
                Assert.True(await pc.InvokeAsync<bool>("Publish", Legacy));
            }
            else
            {
                var data = current.Mayhem!;
                var offer = data.Offer!;
                async Task Reject(CompanionSnapshot frame) =>
                    Assert.False(await pc.InvokeAsync<bool>("Publish", frame), Json(frame));
                await Reject(current with { Mayhem = null });
                await Reject(current with { Phase = "results" });
                await Reject(current with { Phase = "draft", Players = null });
                await Reject(current with { Mayhem = data with { MatchKey = "bad" } });
                await Reject(current with { Mayhem = data with { Shop = [new(3006, "x\ny")] } });
                await Reject(current with { Mayhem = data with { Routes = [new([], [1, 2, 3, 4], [])] } });
                await Reject(current with { Mayhem = data with { AugmentIds = new int[65] } });
                foreach (var bad in new[] { offer with { RemainingSeconds = 0 }, offer with { RemainingSeconds = 16 },
                    offer with { Cards = [1001, 1002] }, offer with { Cards = [1001, 999, 1002] },
                    offer with { Cards = [1001, 1001, 1002] }, offer with { Cards = [0, 0, 1002] } })
                    await Reject(current with { Mayhem = data with { Offer = bad } });
                Assert.True(await pc.InvokeAsync<bool>("Publish", current));
            }
            var raw = (await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).GetRawText();
            Assert.Equal(Json(Legacy), Json(Parse<OldSnapshot>(raw)));
            Assert.Equal(oldDesktop ? Json(Legacy) : Json(current), Json(Parse<CompanionSnapshot>(raw)));
            Assert.True(await phone.InvokeAsync<bool>("Unbind"));
            await phone.StopAsync();
            await pc.StopAsync();
            await app.StopAsync();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
