namespace LOL_GameAssistant.Infrastructure.WeGame;

/// <summary>
/// 人才市场需要的 WeGame 会话凭据。
///
/// 字节分析结论（2026-12-03）：
///   1. 真正被服务端校验的只有 <c>tgp_id</c> + <c>tgp_biz_ticket</c>；
///      uin / tgp_user_type / User-Agent 都不参与。
///   2. 票据固定 146 个 hex 字符 = 9 字节头 + 64 字节载荷；头部字节内容不校验，
///      但**长度和位置严格**（删一个字符就 8025004），所以只做大小写归一，不裁剪。
///   3. 票据与 tgp_id 绑定，改任意一位即失效。
/// </summary>
public sealed class WeGameCookie
{
    public const int TicketMinLength = 128;

    public string TgpId { get; init; } = "";

    public string Ticket { get; init; } = "";

    public string Uin { get; init; } = "";

    public string UserType { get; init; } = "";

    /// <summary>字段齐全（票据长度与 hex 形态都合规）。</summary>
    public bool IsUsable => TgpId.Length > 0 && IsTicketShape(Ticket);

    public string TicketPreview => Ticket.Length <= 16 ? Ticket : Ticket[..16] + "…";

    /// <summary>解析 "a=1; b=2" 形式的 cookie 串。</summary>
    public static WeGameCookie? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string tgpId = "", ticket = "", uin = "", userType = "";
        foreach (string part in raw.Split(';'))
        {
            int idx = part.IndexOf('=');
            if (idx <= 0) continue;
            string key = part[..idx].Trim();
            string value = part[(idx + 1)..].Trim();
            switch (key)
            {
                case "tgp_id": tgpId = value; break;
                case "tgp_biz_ticket": ticket = NormalizeTicket(value); break;
                case "uin": uin = value; break;
                case "tgp_user_type": userType = value; break;
            }
        }
        if (tgpId.Length == 0 && ticket.Length == 0) return null;
        return new WeGameCookie { TgpId = tgpId, Ticket = ticket, Uin = uin, UserType = userType };
    }

    /// <summary>拼回请求头。只带服务端真正校验的两个字段。</summary>
    public string ToHeader()
    {
        var parts = new List<string>(2);
        if (TgpId.Length > 0) parts.Add($"tgp_id={TgpId}");
        if (Ticket.Length > 0) parts.Add($"tgp_biz_ticket={Ticket}");
        return string.Join("; ", parts);
    }

    /// <summary>票据归一化：去空白 + 转大写。长度/前缀都不动。</summary>
    public static string NormalizeTicket(string? ticket)
        => string.IsNullOrWhiteSpace(ticket) ? "" : ticket.Trim().ToUpperInvariant();

    /// <summary>是否像一张票据：纯 hex、长度 &gt;= 128、偶数长度。</summary>
    public static bool IsTicketShape(string? ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket)) return false;
        string t = ticket.Trim();
        if (t.Length < TicketMinLength || t.Length % 2 != 0) return false;
        foreach (char c in t)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }
}
