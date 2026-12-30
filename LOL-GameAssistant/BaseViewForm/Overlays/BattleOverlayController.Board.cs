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
    private static readonly Color Ink = Color.FromArgb(240, 246, 255);
    private static readonly Color Soft = Color.FromArgb(194, 209, 231);
    private static readonly Color Muted = Color.FromArgb(158, 180, 207);
    private static readonly Color Blue = Color.FromArgb(126, 195, 255);
    private static readonly Color Red = Color.FromArgb(255, 149, 163);
    private static readonly Color Mine = Color.FromArgb(255, 214, 130);
    private static readonly Color Teal = Color.FromArgb(111, 225, 192);
    private static readonly Color Panel = Color.FromArgb(12, 22, 37);
    private static readonly Color Top = Color.FromArgb(19, 31, 49);
    private static readonly Color Rule = Color.FromArgb(49, 68, 91);
    private static string Local(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);

    private void DrawBoard(Graphics g, bool compact)
    {
        int width = compact ? CompactWidth : DesignWidth;
        int height = compact ? CompactHeight : DesignHeight;
        int margin = compact ? 6 : 10;
        int rail = compact ? 44 : 52;
        int teamWidth = (width - margin * 2 - rail) / 2;
        int banner = compact ? 33 : 42;
        int head = compact ? 25 : 30;
        int top = compact ? 84 : 102;
        int bottom = height - (compact ? 24 : 28);
        var session = _session ?? new ActiveGameSnapshot();
        var now = DateTimeOffset.Now;
        var brief = _brief ??= BattleBrief.Build(session, _positionHints ?? _scores, _account,
            member => _players.GetValueOrDefault(MemberKey(member)), now);
        var board = brief.Board;
        int rows = Math.Max(5, Math.Max(board.Blue.Rows.Length, board.Red.Rows.Length));
        bool quick = compact || rows > 6;
        float stride = (bottom - top) / (float)rows;
        var original = g.Save();
        try
        {
            g.ScaleTransform(ClientSize.Width / (float)width, ClientSize.Height / (float)height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var canvas = new BoardCanvas(g);
            canvas.Fill(0, 0, width, height, Panel);
            DrawBanner(canvas, session, width, banner, compact);
            if (board.Blue.Rows.Length + board.Red.Rows.Length == 0)
            {
                canvas.Text(Local("正在等待本局阵容", "Waiting for the game roster"), 0, height / 2f - 26,
                    width, 30, 19, Ink, true, StringAlignment.Center);
                canvas.Text(Local("客户端返回数据后自动显示", "Players appear as soon as data is available"),
                    0, height / 2f + 6, width, 24, 14, Muted, align: StringAlignment.Center);
            }
            else
            {
                DrawSide(board.Blue, margin, true);
                DrawSide(board.Red, width - margin - teamWidth, false);
                int center = margin + teamWidth;
                canvas.Text(board.Aligned ? Local("对位", "Lane") : Local("阵容", "Row"),
                    center, banner, rail, head, 11.5f, Muted, true, StringAlignment.Center);
                if (!board.SeparateSquads)
                    canvas.Text(Local("开黑", "Party"), center, banner + head, rail, top - banner - head,
                        11.5f, Soft, true, StringAlignment.Center);
                for (int i = 0; i < rows; i++)
                {
                    if (i >= board.Blue.Rows.Length && i >= board.Red.Rows.Length) break;
                    float y = top + i * stride;
                    bool self = board.Blue.Rows.ElementAtOrDefault(i)?.Self == true || board.Red.Rows.ElementAtOrDefault(i)?.Self == true;
                    if (self) canvas.Fill(center, y, rail, stride - 1, Color.FromArgb(40, 38, 38));
                    string position = board.Aligned ? board.Blue.Rows[i].Lane : "";
                    var color = self ? Mine : Muted;
                    if (!quick && board.Aligned) DrawLane(g, position, width / 2, y + stride / 2 - 12, color);
                    string label = board.Aligned ? ProfilePresentation.Lane(position) : (i + 1).ToString("00");
                    canvas.Text(label, center, y + (!quick && board.Aligned ? 12 : 0), rail, stride,
                        UiLanguage.IsEnglish ? 10.5f : 12, color, true, StringAlignment.Center);
                }
            }
            DrawFooter(canvas, board, width, bottom, compact);
            canvas.Border(0, 0, width - 1, height - 1, Rule);

            void DrawSide(BattleBoardTeam team, int x, bool blue)
            {
                var accent = blue ? Blue : Red;
                canvas.Fill(x, banner, teamWidth, head, blue ? Color.FromArgb(24, 53, 83) : Color.FromArgb(66, 36, 54));
                canvas.Fill(x, banner, teamWidth, 2, accent);
                string title = blue ? Local("蓝方", "Blue") : Local("红方", "Red");
                if (board.SeparateSquads) title = blue ? Local("阵容一", "Roster 1") : Local("阵容二", "Roster 2");
                if (team.HasSelf) title += board.SeparateSquads ? Local(" · 本人", " · Me") : Local(" · 我方", " · My team");
                else if (!board.SeparateSquads && (board.Blue.HasSelf || board.Red.HasSelf)) title += Local(" · 敌方", " · Enemy");
                canvas.Text(title, x + 10, banner + 1, 153, head, 14, accent, true);
                if (!board.SeparateSquads && (board.Blue.HasSelf || board.Red.HasSelf) && BattleBrief.Focus(team) is { } focus)
                {
                    var cue = team.HasSelf ? Local("重点配合", "Ally to watch") : Local("重点关注", "Opponent to watch");
                    canvas.Text($"{cue}   {HeroName(focus)}  ·  {Local("综合", "Form")} {BattleBrief.Rating(focus)!.Score}",
                        x + 165, banner + 1, teamWidth - 175, head, 12, Soft, true, StringAlignment.Far);
                }
                DrawParties(canvas, brief, team, blue, x, banner + head, teamWidth, top - banner - head);
                if (team.Rows.Length == 0)
                    canvas.Text(Local("等待阵容", "Awaiting roster"), x, top + 24, teamWidth, 30,
                        14, Muted, align: StringAlignment.Center);

                for (int i = 0; i < team.Rows.Length; i++)
                {
                    var row = team.Rows[i];
                    float y = top + i * stride;
                    Color background = row.Self ? Color.FromArgb(52, 46, 35)
                        : i % 2 == 0 ? Color.FromArgb(21, 35, 54) : Color.FromArgb(17, 30, 48);
                    canvas.Fill(x, y, teamWidth, stride - 1, background);
                    if (row.Self) canvas.Fill(x, y, 3, stride - 1, Mine);
                    var state = g.Save();
                    g.TranslateTransform(x, y);
                    g.SetClip(new RectangleF(0, 0, teamWidth, stride - 1));
                    float rowHeight = quick ? 58 : 110;
                    float scale = Math.Min(1, stride / rowHeight);
                    g.TranslateTransform(0, (stride - scale * rowHeight) / 2);
                    g.ScaleTransform(1, scale);
                    var party = brief.Parties.Find(row.Member.Puuid);
                    var encounter = brief.Encounters.GetValueOrDefault(row.Member.Puuid ?? "");
                    if (quick) DrawQuickRow(canvas, row, party, encounter, accent, teamWidth);
                    else DrawDetailedRow(canvas, row, party, encounter, accent, now);
                    g.Restore(state);
                }
            }
        }
        finally { g.Restore(original); }
    }

    private void DrawBanner(BoardCanvas c, ActiveGameSnapshot session, int width, int height, bool compact)
    {
        c.Fill(0, 0, width, height, Top);
        c.Text(compact ? Local("情报速览", "Quick intel") : Local("玩家情报", "Player intel"),
            16, 0, 138, height, compact ? 17 : 19, Ink, true);
        string mode = session.QueueId > 0 || !string.IsNullOrWhiteSpace(session.GameMode)
            ? UiLanguage.T(LolGameModeNames.GetModeText(session.QueueId > 0 ? session.QueueId.ToString() : "", session.GameMode)) : "";
        string scope = Local("近 90 天同模式 · 最多 50 场", "Same mode · up to 50 games in 90 days");
        c.Text(mode.Length == 0 ? scope : $"{mode}    ·    {scope}", UiLanguage.IsEnglish ? 148 : 115, 1,
            width - 498, height, 12.5f, Soft);
        c.Text(Local($"按住  {_hotkeyText}  查看    松开隐藏", $"Hold  {_hotkeyText}  to view    Release to hide"),
            width - 340, 0, 324, height, 12.5f, Soft, align: StringAlignment.Far);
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
        c.Text($"{Local("段位", "Rank")} {rank}    ·    {legend}", 16, y, width - 215, h, 11.5f, Muted);
        c.Text(counts, width - 196, y, 180, h, 11.5f, cached > 0 ? Mine : Soft, align: StringAlignment.Far);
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

    // 同一帧复用字体和画刷，画面无变化时由控制器直接复用整张位图。
    private sealed class BoardCanvas(Graphics graphics) : IDisposable
    {
        private readonly Dictionary<(float, bool), Font> _fonts = [];
        private readonly Dictionary<Color, SolidBrush> _brushes = [];
        private readonly StringFormat _format = new(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };
        internal Graphics Graphics => graphics;
        private SolidBrush Brush(Color color)
        {
            if (!_brushes.TryGetValue(color, out var brush)) _brushes.Add(color, brush = new(color));
            return brush;
        }
        internal void Fill(float x, float y, float w, float h, Color color) =>
            graphics.FillRectangle(Brush(color), x, y, w, h);
        internal void Border(float x, float y, float w, float h, Color color)
        {
            using var pen = new Pen(color);
            graphics.DrawRectangle(pen, x, y, w, h);
        }
        private Font GetFont(float size, bool bold)
        {
            var key = (size, bold);
            if (!_fonts.TryGetValue(key, out var font))
                _fonts.Add(key, font = new("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel));
            return font;
        }
        internal float Measure(string value, float size, bool bold = false)
        {
            _format.Alignment = StringAlignment.Near;
            return (float)Math.Ceiling(graphics.MeasureString(value, GetFont(size, bold), 2000, _format).Width);
        }

        internal void Text(string value, float x, float y, float width, float height, float size, Color color,
            bool bold = false, StringAlignment align = StringAlignment.Near)
        {
            if (string.IsNullOrEmpty(value) || width <= 0) return;
            var font = GetFont(size, bold);
            _format.Alignment = align;
            graphics.DrawString(value, font, Brush(color), new RectangleF(x, y, width, height), _format);
        }
        public void Dispose()
        {
            foreach (var font in _fonts.Values) font.Dispose();
            foreach (var brush in _brushes.Values) brush.Dispose();
            _format.Dispose();
        }
    }
}
