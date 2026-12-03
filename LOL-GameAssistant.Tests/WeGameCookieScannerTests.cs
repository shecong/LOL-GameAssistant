using LOL_GameAssistant.Infrastructure.WeGame;
using Xunit;

namespace LOL_GameAssistant.Tests;

/// <summary>CEF 内存窗口 → 凭据的提取逻辑（纯函数部分）。</summary>
public sealed class WeGameCookieScannerTests
{
    private static string Ticket(char c = 'A') => new(c, 146);

    [Fact]
    public void ExtractsTicketAndTgpId()
    {
        string window = "…乱码\ntgp_id=54469493\n\nuin=o02395547393\ntgp_biz_ticket=" + Ticket() + "\n尾巴";

        IReadOnlyList<WeGameCookie> cookies = WeGameCookieScanner.ExtractFromText(window);

        WeGameCookie cookie = Assert.Single(cookies);
        Assert.Equal("54469493", cookie.TgpId);
        Assert.Equal(Ticket(), cookie.Ticket);
        Assert.True(cookie.IsUsable);
    }

    [Fact]
    public void DedupesSameTicket()
    {
        string window = "tgp_id=1\ntgp_biz_ticket=" + Ticket('B') + "\n" +
                        "tgp_id=1\ntgp_biz_ticket=" + Ticket('B');

        Assert.Single(WeGameCookieScanner.ExtractFromText(window));
    }

    [Fact]
    public void IgnoresShortTicket()
    {
        string window = "tgp_id=1\ntgp_biz_ticket=ABCDEF1234";
        Assert.Empty(WeGameCookieScanner.ExtractFromText(window));
    }

    [Fact]
    public void IgnoresNonHexTicket()
    {
        string window = "tgp_id=1\ntgp_biz_ticket=" + new string('Z', 146);
        Assert.Empty(WeGameCookieScanner.ExtractFromText(window));
    }

    [Fact]
    public void HandlesEmptyInput()
    {
        Assert.Empty(WeGameCookieScanner.ExtractFromText(null));
        Assert.Empty(WeGameCookieScanner.ExtractFromText(""));
        Assert.Empty(WeGameCookieScanner.ExtractFromText("没有任何票据"));
    }
}
