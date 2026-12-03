using LOL_GameApi.Admin;
using LOL_GameApi.Services;
using Xunit;

namespace LOL_GameApi.Tests;

public sealed class LocalOperationsReportTests
{
    [Fact]
    public async Task SnapshotUsesEscapedLabelsAndOnlyReplacesThePreviousFile()
    {
        var now = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        var online = new LoungeOnlineSnapshot(now, 3, 2, 1, 5, 1000, 0, 0,
            [new("<script>alert(1)</script>", 3)], [new("艾欧尼亚", 2)],
            [new(true, "region", "version", "row-not-for-disk", now)]);
        var html = LocalOperationsReport.Render(online, [new(now, 3, 2)], new(now, 1, 0),
            new(now, 7, false, new(1, 1, 0), new(3, 2, 1)), new(false, true, null, null, null, 0));
        Assert.Contains("2026-12-03 08:00:00", html);
        Assert.Contains("助手峰值 3", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("row-not-for-disk", html);
        var dir = Path.Combine(Path.GetTempPath(), $"lol-local-report-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "operations.html");
        try
        {
            await LocalOperationsReport.WriteSnapshotAsync(path, "previous", default);
            await LocalOperationsReport.WriteSnapshotAsync(path, html, default);
            Assert.Equal(html, await File.ReadAllTextAsync(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
        }
        finally
        {
            File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: false);
        }
    }
}
