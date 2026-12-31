using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed partial class BattleOverlayController
{
    private const int CompactWidth = 976, CompactHeight = 400;
    private static string Local(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);

    private static string ModeLabel(ActiveGameSnapshot? session)
    {
        if (session == null || (session.QueueId <= 0 && string.IsNullOrWhiteSpace(session.GameMode))) return "";
        return UiLanguage.T(LolGameModeNames.GetModeText(session.QueueId > 0 ? session.QueueId.ToString() : "", session.GameMode));
    }

    private void DrawBoard(Graphics g, bool compact)
    {
        int width = compact ? CompactWidth : DesignWidth;
        int height = compact ? CompactHeight : DesignHeight;
        int margin = compact ? 10 : 12;
        int rail = compact ? 36 : 48;
        int teamWidth = (width - margin * 2 - rail) / 2;
        int banner = compact ? 37 : 46;
        int head = compact ? 24 : 29;
        int top = compact ? 85 : 104;
        int bottom = height - (compact ? 24 : 28);
        var session = _session ?? new ActiveGameSnapshot();
        var brief = _brief ??= BattleBrief.Build(session, _positionHints ?? _scores, _account,
            member => _players.GetValueOrDefault(MemberKey(member)), DateTimeOffset.Now);
        var board = brief.Board;
        int rows = Math.Max(5, Math.Max(board.Blue.Rows.Length, board.Red.Rows.Length));
        bool quick = compact || rows > 6;
        float stride = (bottom - top) / (float)rows;
        float gap = Math.Min(quick ? 3 : 4, stride * .07f);
        float cardHeight = stride - gap;
        var original = g.Save();
        try
        {
            g.ScaleTransform(ClientSize.Width / (float)width, ClientSize.Height / (float)height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var canvas = new BoardCanvas(g);
            canvas.Backdrop(width, height);
            DrawBanner(canvas, session, width, banner, compact);
            if (board.Blue.Rows.Length + board.Red.Rows.Length == 0)
            {
                canvas.Text(Local("正在等待本局阵容", "Waiting for the game roster"), 0, height / 2f - 26,
                    width, 30, 19, canvas.Ink, true, StringAlignment.Center);
                canvas.Text(Local("客户端返回数据后自动显示", "Players appear as soon as data is available"),
                    0, height / 2f + 6, width, 24, 14, canvas.Muted, align: StringAlignment.Center);
            }
            else
            {
                DrawSide(board.Blue, margin, true);
                DrawSide(board.Red, width - margin - teamWidth, false);
                int center = margin + teamWidth;
                canvas.Text(board.Aligned ? Local("对位", "Lane") : Local("阵容", "Row"),
                    center, banner, rail, head, 11.5f, canvas.Muted, true, StringAlignment.Center);
                if (!board.SeparateSquads)
                    canvas.Text(Local("开黑", "Party"), center, banner + head, rail, top - banner - head,
                        11.5f, canvas.Soft, true, StringAlignment.Center);
                for (int i = 0; i < rows; i++)
                {
                    if (i >= board.Blue.Rows.Length && i >= board.Red.Rows.Length) break;
                    float y = top + i * stride;
                    bool self = board.Blue.Rows.ElementAtOrDefault(i)?.Self == true || board.Red.Rows.ElementAtOrDefault(i)?.Self == true;
                    string position = board.Aligned ? board.Blue.Rows[i].Lane : "";
                    var color = self ? canvas.Mine : canvas.Soft;
                    float mid = y + cardHeight / 2;
                    bool icon = !quick && board.Aligned;
                    float markerHeight = Math.Min(icon ? 52 : 25, cardHeight - 2);
                    if (markerHeight > 2)
                        canvas.Pill(center + 3, mid - markerHeight / 2, rail - 6, markerHeight,
                            Color.FromArgb(self ? 42 : 16, color));
                    if (icon) DrawLane(g, position, width / 2, mid - 10, color);
                    string label = board.Aligned ? ProfilePresentation.Lane(position) : (i + 1).ToString("00");
                    canvas.Text(label, center, mid + (icon ? 2 : -10), rail, 20,
                        UiLanguage.IsEnglish ? 10.5f : 12, color, true, StringAlignment.Center);
                }
            }
            DrawFooter(canvas, board, width, bottom, compact);

            void DrawSide(BattleBoardTeam team, int x, bool blue)
            {
                var accent = blue ? canvas.Blue : canvas.Red;
                canvas.TeamHeader(x, banner, teamWidth, head, accent);
                string title = blue ? Local("蓝方", "Blue") : Local("红方", "Red");
                if (board.SeparateSquads) title = blue ? Local("阵容一", "Roster 1") : Local("阵容二", "Roster 2");
                if (team.HasSelf) title += board.SeparateSquads ? Local(" · 本人", " · Me") : Local(" · 我方", " · My team");
                else if (!board.SeparateSquads && (board.Blue.HasSelf || board.Red.HasSelf)) title += Local(" · 敌方", " · Enemy");
                canvas.Text(title, x + 21, banner, 140, head, 14, accent, true);
                if (!board.SeparateSquads && (board.Blue.HasSelf || board.Red.HasSelf) && BattleBrief.Focus(team) is { } focus)
                {
                    var cue = team.HasSelf ? Local("重点配合", "Ally to watch") : Local("重点关注", "Opponent to watch");
                    canvas.Text($"{cue}   {HeroName(focus)}  ·  {Local("综合", "Form")} {BattleBrief.Rating(focus)!.Score}",
                        x + 165, banner + 1, teamWidth - 175, head, 12, canvas.Soft, true, StringAlignment.Far);
                }
                DrawParties(canvas, brief, team, blue, x, banner + head, teamWidth, top - banner - head);
                if (team.Rows.Length == 0)
                    canvas.Text(Local("等待阵容", "Awaiting roster"), x, top + 24, teamWidth, 30,
                        14, canvas.Muted, align: StringAlignment.Center);

                for (int i = 0; i < team.Rows.Length; i++)
                {
                    var row = team.Rows[i];
                    float y = top + i * stride;
                    canvas.PlayerCard(x, y, teamWidth, cardHeight, accent, row.Self);
                    var state = g.Save();
                    g.TranslateTransform(x, y);
                    g.SetClip(new RectangleF(0, 0, teamWidth, cardHeight), CombineMode.Intersect);
                    float rowHeight = quick ? 58 : 110;
                    float scale = Math.Min(1, cardHeight / rowHeight);
                    g.TranslateTransform(0, (cardHeight - scale * rowHeight) / 2);
                    g.ScaleTransform(1, scale);
                    var party = brief.Parties.Find(row.Member.Puuid);
                    var encounter = brief.Encounters.GetValueOrDefault(row.Member.Puuid ?? "");
                    if (quick) DrawQuickRow(canvas, row, party, encounter, accent, teamWidth);
                    else DrawDetailedRow(canvas, row, party, encounter, accent);
                    g.Restore(state);
                }
            }
        }
        finally { g.Restore(original); }
    }

    private void DrawBanner(BoardCanvas c, ActiveGameSnapshot session, int width, int height, bool compact)
    {
        string title = compact ? Local("情报速览", "Quick intel") : Local("玩家情报", "Player intel");
        string mode = ModeLabel(session);
        string scope = Local("近 90 天同模式 · 最多 50 场", "Same mode · up to 50 games in 90 days");
        c.Banner(title, mode.Length == 0 ? scope : $"{mode}    ·    {scope}", _hotkeyText, width, height);
    }

    private void DrawFooter(BoardCanvas c, BattleBoard board, int width, int y, bool compact)
    {
        var people = board.Blue.Rows.Concat(board.Red.Rows).Where(r =>
            !r.Member.IsBot && !string.IsNullOrWhiteSpace(r.Member.Puuid)).ToArray();
        string rank = RankSourceText(_session?.QueueId ?? 0, UiLanguage.IsEnglish);
        int loaded = people.Count(r => r.Player?.HistoryLoaded == true);
        int cached = people.Count(r => r.Player?.HistoryFromCache == true);
        string counts = people.Length == 0 ? "" : Local($"战绩 {loaded}/{people.Length}", $"History {loaded}/{people.Length}");
        if (cached > 0) counts += Local($" · 缓存 {cached}", $" · Cached {cached}");
        int h = compact ? 24 : 28;
        string legend = compact ? Local("缺失项显示 —   ·   * 胜负不全", "Unavailable —   ·   * Partial results")
            : Local("近况从左到右由远及近   ·   六维按玩家统计，缺失项显示 —   ·   * 胜负不全",
                "Oldest to newest   ·   Bars show player history   ·   Missing —   ·   * Partial results");
        c.Text($"{Local("段位", "Rank")} {rank}    ·    {legend}", 16, y, width - 215, h, 11.5f, c.Muted);
        c.Text(counts, width - 196, y, 180, h, 11.5f, cached > 0 ? c.Mine : c.Soft, align: StringAlignment.Far);
    }

    private static void DrawLane(Graphics g, string position, float x, float y, Color color)
    {
        using var pen = new Pen(color, 2) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (position is "TOP" or "BOTTOM" or "MIDDLE")
        {
            using var edge = new Pen(Color.FromArgb(90, color));
            g.DrawRectangle(edge, x - 8, y - 8, 16, 16);
            if (position == "MIDDLE") g.DrawLine(pen, x - 8, y + 8, x + 8, y - 8);
            else
            {
                int offset = position == "TOP" ? -8 : 8;
                g.DrawLine(pen, x + offset, y - 8, x + offset, y + 8);
                g.DrawLine(pen, x - 8, y + offset, x + 8, y + offset);
            }
        }
        else if (position == "JUNGLE")
        {
            g.DrawLine(pen, x, y + 8, x - 3, y - 9);
            g.DrawLine(pen, x, y + 8, x + 7, y - 5);
            g.DrawLine(pen, x, y + 8, x - 8, y - 3);
        }
        else
        {
            g.DrawLine(pen, x - 9, y - 5, x, y);
            g.DrawLine(pen, x + 9, y - 5, x, y);
            g.DrawLine(pen, x, y, x, y + 8);
            g.DrawEllipse(pen, x - 2, y - 8, 4, 4);
        }
    }
}
