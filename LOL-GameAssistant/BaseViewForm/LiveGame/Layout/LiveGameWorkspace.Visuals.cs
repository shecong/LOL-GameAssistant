using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed partial class LiveGameWorkspace
{
    // All views share these column proportions, image ownership and semantic colors.
    // Draw coordinates use logical 96-DPI units; text and graphics scale together.
    private abstract class PaintedPanel : Control, IThemeAware
    {
        // 画布已按设备 DPI 缩放。使用 96 DPI 下的像素字号，避免点字号再次按显示器缩放。
        private static Font CanvasFont(float points, FontStyle style = FontStyle.Regular) =>
            new(UiMetrics.FontFamily, points * 96f / 72f, style, GraphicsUnit.Pixel);
        protected readonly Font Small = CanvasFont(8.5f);
        protected readonly Font Body = CanvasFont(10f);
        protected readonly Font Bold = CanvasFont(10.5f, FontStyle.Bold);
        protected ThemePalette Palette => UiTheme.Palette;
        protected bool HasWallpaper { get; private set; }
        protected float W => Width / ScaleFactor;
        protected float H => Height / ScaleFactor;
        protected float ScaleFactor => DeviceDpi / 96f;
        protected Graphics Canvas = null!;

        protected PaintedPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Canvas = e.Graphics;
            HasWallpaper = WallpaperPainter.DrawBackdrop(this, e);
            var state = Canvas.Save();
            Canvas.ScaleTransform(ScaleFactor, ScaleFactor);
            Canvas.SmoothingMode = SmoothingMode.AntiAlias;
            Canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            if (!HasWallpaper) Canvas.Clear(Palette.Surface);
            Render();
            Canvas.Restore(state);
        }

        protected abstract void Render();

        protected void TextAt(string? text, Font font, Color color, float x, float y, float width, float height,
            bool right = false, bool center = false)
        {
            if (width <= 0 || height <= 0) return;
            using var brush = new SolidBrush(color);
            using var format = new StringFormat
            {
                Alignment = center ? StringAlignment.Center : right ? StringAlignment.Far : StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            Canvas.DrawString(text ?? "", font, brush, new RectangleF(x, y, width, height), format);
        }

        protected void Box(float x, float y, float width, float height, Color fill, Color? stroke = null, float radius = 6)
        {
            if (width <= 0 || height <= 0) return;
            using var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(width, height));
            path.AddArc(x, y, d, d, 180, 90); path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90); path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            if (!HasWallpaper || (fill.ToArgb() != Palette.Surface.ToArgb() &&
                fill.ToArgb() != Palette.SurfaceRaised.ToArgb() && fill.ToArgb() != Palette.SurfaceMuted.ToArgb()))
            {
                using var brush = new SolidBrush(fill);
                Canvas.FillPath(brush, path);
            }
            if (stroke.HasValue) { using var pen = new Pen(stroke.Value); Canvas.DrawPath(pen, path); }
        }

        protected Color TeamColor(bool red) => red ? Color.FromArgb(240, 108, 133) : Color.FromArgb(55, 178, 248);

        protected void Portrait(LivePlayerForm player, float x, float y, float size, bool red, Color? ring = null, Image? source = null)
        {
            using var circle = new GraphicsPath(); circle.AddEllipse(x, y, size, size);
            var state = Canvas.Save(); Canvas.SetClip(circle);
            if ((source ?? player.LayoutPortrait) is { } image) Canvas.DrawImage(image, x, y, size, size);
            else
            {
                using var fill = new SolidBrush(Palette.SurfaceMuted); Canvas.FillEllipse(fill, x, y, size, size);
                TextAt(player.LayoutName.Length > 0 ? player.LayoutName[..1] : "?", Bold, Palette.TextSecondary, x, y, size, size, center: true);
            }
            Canvas.Restore(state);
            using var pen = new Pen(ring ?? TeamColor(red), 1.5f); Canvas.DrawEllipse(pen, x, y, size, size);
        }

        public virtual void ApplyTheme(ThemePalette palette)
        { BackColor = palette.Surface; ForeColor = palette.TextPrimary; Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Small.Dispose(); Body.Dispose(); Bold.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal static string CompactMode(string mode) => mode switch
    {
        "峡谷单双排" => "单双排",
        "峡谷灵活组排" => "灵活组排",
        "峡谷匹配" => "匹配",
        "峡谷匹配（盲选）" => "盲选匹配",
        "峡谷快速游戏" => "快速匹配",
        "深渊大乱斗" or "极地大乱斗" => "大乱斗",
        "海克斯大乱斗" => "海克斯乱斗",
        "斗魂竞技场" => "竞技场",
        "克隆大作战" => "克隆模式",
        "人机对战" => "人机",
        "自定义对局" or "自定义峡谷" => "自定义",
        "云顶之弈" => "云顶",
        _ => mode
    };

    private sealed class PlayerTile : PaintedPanel
    {
        internal LivePlayerForm Player { get; }
        private readonly string _role;
        private readonly bool _red, _self;
        private readonly ToolTip _tip = new() { CustomWidth = 418, AutoPopDelay = 16000 };
        private bool _hover;
        private int _firstMatch, _visibleMatches, _wheelDelta;
        private IReadOnlyList<MatchHistoryGame>? _history;
        private readonly System.Windows.Forms.Timer _scrollIdle = new() { Interval = 700 };
        private string _summary = "";
        private string _portraitTip = "";
        private string _ratingTip = "";
        private readonly List<RectangleF> _ratingBounds = [];
        private readonly List<(RectangleF Bounds, string Tip)> _rows = [];
        internal Action? QueryPlayer;
        internal Action<Point>? ShowMenu;
        private static Color Rgb(int value) => Color.FromArgb(255, Color.FromArgb(value));

        internal PlayerTile(LivePlayerForm player, bool red, bool self, string role)
        {
            Player = player; _red = red; _self = self; _role = role;
            _scrollIdle.Tick += (_, _) => { _scrollIdle.Stop(); Invalidate(); };
            VisibleChanged += (_, _) => { if (Parent != null && Visible) Player.EnsureHistoryArtwork(); };
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            MouseEnter += (_, _) => { _hover = true; Invalidate(); };
            MouseLeave += (_, _) => { _hover = false; Invalidate(); };
            RefreshData();
        }

        internal void RefreshData()
        {
            if (Parent != null && Visible) Player.EnsureHistoryArtwork();
            string role = _role.Length == 0 ? "" : _role + "，";
            AccessibleName = $"{(_self ? "自己" : _red ? "红方" : "蓝方")}，{Player.LayoutName}，{Player.LayoutIdentity}，{role}{Player.LayoutRank}，胜率{Player.LayoutWinRate}，KDA {Player.LayoutKda}";
            string champion = Player.LayoutChampionName;
            string id = Player.LayoutName + Player.LayoutTag;
            _portraitTip = champion.Length == 0 ? id : $"当前英雄：{champion}\n{id}";
            if (champion.Length > 0 && Player.LayoutChampionSummary.Length > 0)
                _portraitTip += "\n" + Player.LayoutChampionSummary;
            if (champion.Length > 0) AccessibleName += $"，当前英雄：{champion}";
            if (Player.LayoutRatingTip.Length != 0)
                AccessibleName += $"，{Player.LayoutAssessment} {Player.LayoutScore} {string.Join(" · ", Player.LayoutTraits)}";
            AccessibleRole = AccessibleRole.PushButton;
            bool sameMode = Player.HistoryFilter == LiveHistoryFilter.CurrentMode;
            string scope = UiLanguage.IsEnglish
                ? $"Card stats: {(sameMode ? "current mode" : "all modes")}, {Player.LayoutSamples} games with KDA and results. Filtering does not change the rating."
                : UiLanguage.T($"卡片胜率与 KDA 按{(sameMode ? "当前模式" : "各模式")}筛选，共 {Player.LayoutSamples} 场两项均有效。筛选不改变评级。");
            _ratingTip = Player.LayoutRatingTip + "\n" + scope;
            _summary = $"{AccessibleName}（{Player.LayoutSamples} 场有效对局）\n" +
                $"单双排：{Player.RankText(Player.SoloRank)}　灵活组排：{Player.RankText(Player.FlexRank)}（胜点）\n" +
                $"{Player.LayoutNote}\n{scope}\n双击查询该玩家战绩，右键指定位置";
            UpdateTip(IsHandleCreated ? PointToClient(MousePosition) : new Point(-1, -1));
            Invalidate();
        }

        private bool IsMenu(Point p) => p.X >= Width - 26 * ScaleFactor && p.Y < 28 * ScaleFactor;

        private void UpdateTip(Point p)
        {
            var hit = _rows.Find(row => row.Bounds.Contains(p.X / ScaleFactor, p.Y / ScaleFactor));
            bool overPortrait = p.X >= 0 && p.Y >= 0 && p.X < 57 * ScaleFactor && p.Y < 51 * ScaleFactor;
            bool rating = _ratingBounds.Exists(bounds => bounds.Contains(p.X / ScaleFactor, p.Y / ScaleFactor));
            _tip.SetToolTip(this, overPortrait ? _portraitTip : IsMenu(p) ? "更多操作" :
                rating ? _ratingTip : hit.Tip ?? _summary);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateTip(e.Location);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            if (Player.IsDisposed || _visibleMatches <= 0) return;
            int last = Player.LayoutHistory.Count - _visibleMatches;
            if (last <= 0) return;
            _wheelDelta += e.Delta;
            int steps = _wheelDelta / SystemInformation.MouseWheelScrollDelta;
            _wheelDelta %= SystemInformation.MouseWheelScrollDelta;
            if (steps == 0) return;
            _firstMatch = Math.Clamp(_firstMatch - steps, 0, last);
            _tip.Hide(this);
            _scrollIdle.Stop();
            _scrollIdle.Start();
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (IsMenu(e.Location)) ShowMenu?.Invoke(PointToScreen(e.Location));
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && !IsMenu(e.Location)) QueryPlayer?.Invoke();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Enter or Keys.Space) { QueryPlayer?.Invoke(); e.Handled = true; }
        }

        protected override void Render()
        {
            if (Player.IsDisposed || W < 60 || H < 40) return;
            _rows.Clear();
            _ratingBounds.Clear();
            var background = _self ? Rgb(0x302919) : _red ? Rgb(0x301B24) : Rgb(0x142338);
            var border = _self ? Rgb(0x967437) : _red ? Rgb(0x60313E) : Rgb(0x29476B);
            var accent = _self ? Rgb(0xFFD166) : TeamColor(_red);
            var name = _self ? Rgb(0xFFE09A) : _red ? Rgb(0xFFB0BA) : Rgb(0xA8D2FF);
            var muted = Rgb(0xC2CBD8);
            bool active = _hover || Focused;
            Box(.5f, .5f, W - 1, H - 1, background, active ? accent : border);
            Box(6, 0, W - 12, 2, accent, radius: 1);
            Portrait(Player, 8, 6, 44, _red, accent);
            if (Player.LayoutPortraitInset is { } profile)
            {
                Box(35, 30, 22, 22, background, radius: 11);
                Portrait(Player, 37, 32, 18, _red, accent, profile);
            }
            if (Player.PlayerLevel is int level)
            {
                Box(5, 36, 30, 15, Rgb(0x101722), radius: 5);
                TextAt(level.ToString(), Small, Color.White, 5, 35, 30, 17, center: true);
            }
            bool tiny = W < 150;
            if (tiny)
            {
                // 头像右侧不足以容纳玩家名和编号时，名称使用单独一行。
                TextAt(Player.LayoutName, Small, name, 5, 51, W - 10, 18, center: true);
                TextAt(_self ? "自己" : _role, Small, muted, 54, 4, W - 76, 21, center: true);
                if (Player.LayoutRatingTip.Length == 0)
                    TextAt(Player.LayoutTag, Small, muted, 56, 27, W - 58, 20, center: true);
            }
            else
            {
                float available = W - 83;
                float nameWidth = Math.Min(Canvas.MeasureString(Player.LayoutName, Bold).Width, available);
                float tagWidth = Player.LayoutTag.Length == 0 ? 0 :
                    Math.Min(Math.Min(62, available - Math.Min(56, nameWidth)), Canvas.MeasureString(Player.LayoutTag, Small).Width);
                nameWidth = Math.Min(nameWidth, available - tagWidth);
                TextAt(Player.LayoutName, Bold, name, 58, 4, nameWidth, 21);
                TextAt(Player.LayoutTag, Small, muted, 58 + nameWidth, 5, tagWidth, 20);
            }
            TextAt("⋮", Bold, muted, W - 25, 3, 21, 23, center: true);

            var grade = Player.LayoutGrade;
            string gradeText = $"{Player.LayoutAssessment} {Player.LayoutScore}".Trim();
            float badgeWidth = Player.LayoutRatingTip.Length == 0 ? 0 :
                Math.Min(Math.Max(0, W - 63), Canvas.MeasureString(gradeText, Small).Width + 7);
            if (badgeWidth > 0 && Player.LayoutScore.Length > 0 && Canvas.MeasureString(gradeText, Small).Width > badgeWidth)
                gradeText = Player.LayoutScore;
            bool badgeAboveRank = W < 244;
            bool narrow = W < 286;
            float rankLeft = narrow ? 6 : 58;
            float rankY = tiny ? 69 : narrow ? 52 : 26;
            float rankWidth = (W - rankLeft - 4 - (badgeAboveRank ? 0 : badgeWidth + 4)) / (tiny ? 1 : 2);
            void RankCell(float x, string label, LOL_GameAssistant.Domain.Ranked.RankedQueue? queue)
            {
                string text = label + Player.RankText(queue);
                float icon = Canvas.MeasureString(text, Small).Width + 17 <= rankWidth ? 17 : 0;
                if (icon > 0 && LivePlayerForm.EmblemFor(queue) is { } emblem)
                    Canvas.DrawImage(emblem, x, rankY + 1, icon, icon);
                TextAt(text, Small, muted, x + icon, rankY, rankWidth - icon, 20);
            }
            RankCell(rankLeft, "单 ", Player.SoloRank);
            if (tiny) rankY += 18;
            RankCell(tiny ? rankLeft : rankLeft + rankWidth, "灵 ", Player.FlexRank);

            if (badgeWidth > 0)
            {
                var color = grade switch
                {
                    RecentPerformanceLabel.Upper => Rgb(0x137153),
                    RecentPerformanceLabel.Lower => Rgb(0xA13B47),
                    RecentPerformanceLabel.Human => Rgb(0x724398),
                    RecentPerformanceLabel.InsufficientData => Rgb(0x3C4654),
                    _ => Rgb(0x465F7F)
                };
                float gradeY = badgeAboveRank ? 28 : rankY + 1;
                float gradeX = W - badgeWidth - 5;
                Box(gradeX, gradeY, badgeWidth, 18, color, radius: 4);
                TextAt(gradeText, Small, Color.White, gradeX, gradeY, badgeWidth, 18, center: true);
                _ratingBounds.Add(new(gradeX, gradeY, badgeWidth, 18));
            }

            float y = rankY + 22;
            float mid = W / 2;
            if (tiny)
            {
                TextAt(Player.LayoutWinRate, Small, Rgb(0x68E7B9), 4, y, 36, 20, center: true);
                TextAt($"KDA {Player.LayoutKda}", Small, Color.White, 40, y, W - 44, 20, center: true);
            }
            else if (W < 184)
            {
                TextAt($"{Player.LayoutWinRate} ({Player.LayoutSamples})", Small, Rgb(0x68E7B9), 4, y, mid - 4, 21, center: true);
                TextAt($"KDA {Player.LayoutKda}", Small, Color.White, mid, y, mid - 4, 21, center: true);
            }
            else
            {
                TextAt(Player.LayoutWinRate, Bold, Rgb(0x68E7B9), 6, y, mid - 36, 21, right: true);
                TextAt($"({Player.LayoutSamples})", Small, muted, mid - 30, y, 34, 21);
                TextAt("KDA", Small, muted, mid + 6, y, 32, 21);
                TextAt(Player.LayoutKda, Bold, Color.White, mid + 38, y, mid - 42, 21);
            }
            y += narrow ? 20 : 23;

            float x = tiny ? W : narrow ? 58 : 7;
            float badgeY = narrow ? 28 : y;
            float badgeRight = W - 5 - (badgeAboveRank ? badgeWidth + 4 : 0);
            bool Badge(string text, int color, bool rating = false)
            {
                float width = Canvas.MeasureString(text, Small).Width + 7;
                if (x + width > badgeRight) return false;
                Box(x, badgeY, width, 18, Rgb(color), radius: 4);
                TextAt(text, Small, Color.White, x, badgeY, width, 18, center: true);
                if (rating) _ratingBounds.Add(new(x, badgeY, width, 18));
                x += width + 4;
                return true;
            }
            if (_self) Badge("自己", 0x805B17);
            if (_role.Length > 0) Badge(_role, _red ? 0x91354A : 0x21548A);
            if (!_self && Player.LayoutEncounter) Badge("遇到过", 0x116996);
            if (Player.LayoutGroup.Length > 0) Badge(Player.LayoutGroup, 0x724398);
            if (Player.LayoutTraits.Count == 0)
            {
                if (Player.LayoutStreak >= 3) Badge($"{Player.LayoutStreak}连胜", 0x137153);
                if (Player.LayoutStreak <= -3) Badge($"{-Player.LayoutStreak}连败", 0xA13B47);
            }
            // 窄卡片的首行优先保留位置和组队信息，有余量才在战绩上方补一行标签。
            foreach (string trait in Player.LayoutTraits)
            {
                if (Badge(trait, 0x30566D, rating: true)) continue;
                if (badgeY >= y || H - y < 156) continue;
                badgeY = y;
                badgeRight = W - 5;
                x = 7;
                Badge(trait, 0x30566D, rating: true);
            }
            if (badgeY == y && x > 7) y += 22;

            var games = Player.LayoutHistory;
            if (!ReferenceEquals(_history, games))
            {
                _history = games;
                _firstMatch = _wheelDelta = 0;
                _scrollIdle.Stop();
            }
            _visibleMatches = 0;
            if (games.Count == 0)
            {
                TextAt(Player.LayoutHistoryStatus, Small, muted, 8, y, W - 16, 30, center: true);
                return;
            }
            if (H - y >= 100)
            {
                float step = Math.Min(26, (W - 14) / games.Count);
                float size = Math.Min(22, step - 2);
                for (int i = 0; i < games.Count; i++)
                    DrawHistoryIcon(i, 7 + i * step, y, size);
                y += size + 5;
            }
            int count = Math.Min(games.Count, (int)((H - y - 4) / 34));
            if (count <= 0) return;
            float height = Math.Min(42, (H - y - 4) / count);
            _visibleMatches = count;
            _firstMatch = Math.Clamp(_firstMatch, 0, games.Count - count);
            for (int i = 0; i < count; i++)
            {
                int index = _firstMatch + i;
                DrawMatch(games[index], index, y + i * height, height - 2);
            }
            if (_scrollIdle.Enabled && games.Count > count)
            {
                float track = count * height - 2;
                float thumb = Math.Max(14, track * count / games.Count);
                float top = y + (track - thumb) * _firstMatch / (games.Count - count);
                Box(W - 5, top, 3, thumb, Color.FromArgb(210, muted), radius: 1.5f);
            }
        }

        private void DrawHistoryIcon(int index, float x, float y, float size)
        {
            if (size <= 3) return;
            if (Player.LayoutIcon(index) is { } image) Canvas.DrawImage(image, x, y, size, size);
            else Box(x, y, size, size, Color.FromArgb(70, Palette.TextSecondary), radius: 3);
        }

        private void DrawMatch(MatchHistoryGame game, int index, float y, float h)
        {
            var p = game.GetParticipant(Player.Puuid);
            bool remake = !game.IsCompletedGame();
            bool? won = !remake && p?.stats?.HasWinResult == true ? p.IsWin() : null;
            string result = remake ? "重开" : won switch { true => "胜", false => "负", _ => "—" };
            Color fill = won switch { true => Rgb(0x203653), false => Rgb(0x502327), _ => Rgb(0x34363C) };
            Color resultColor = won switch { true => Rgb(0x84D5FF), false => Rgb(0xFF9BA7), _ => Color.Silver };
            string mode = game.GetModeText();
            string kda = p?.stats?.HasKdaResult == true ? p.GetKdaText() : "—";
            string date = game.GameCreation is > 0 and <= 253402300799999
                ? DateTimeOffset.FromUnixTimeMilliseconds(game.GameCreation).ToLocalTime().ToString("MM-dd HH:mm") : "—";
            var honors = Player.LayoutRow(index)?.Honors;
            string? honor = honors?.Mvp ?? honors?.Feats.FirstOrDefault();
            _rows.Add((new RectangleF(6, y, W - 12, h), $"{mode}  ·  {date}  ·  {result}  ·  {kda}  {honors?.Text}"));
            Box(6, y, W - 12, h, fill, radius: 4);
            float size = Math.Min(29, h - 5);
            DrawHistoryIcon(index, 10, y + (h - size) / 2, size);
            float left = 14 + size;
            float half = h / 2;
            if (W < 150)
            {
                // 日期和完整模式保留在悬停信息中，优先确保胜负和 KDA 可以直接读到。
                TextAt(CompactMode(mode), Small, Color.White, left, y, W - left - 30, half);
                TextAt(result, Small, resultColor, W - 31, y, 26, half, center: true);
                TextAt(kda, Small, Color.White, left, y + half, W - left - 8, half);
                return;
            }
            bool compact = W < 245;
            float kdaWidth = compact ? Math.Clamp((W - left - 11) * .55f, 0, 70) : 80;
            float end = W - 11 - kdaWidth;
            TextAt(CompactMode(mode), Small, Color.White, left, y, end - left, half);
            TextAt(date, Small, Rgb(0xD2DBE7), left, y + half, compact ? W - left - 43 : end - left - 30, half);
            TextAt(result, Small, resultColor, compact ? W - 41 : end - 31, y + half, 30, half, center: true);
            TextAt(kda, compact ? Small : Body, Color.White, end, y, kdaWidth, compact || honor != null ? half : h, right: true);
            if (honor != null && !compact)
                TextAt(honor, Small, Rgb(0xFFDA83), end, y + half, kdaWidth, half, right: true);
        }

        protected override void Dispose(bool disposing)
        { if (disposing) { _scrollIdle.Dispose(); _tip.Dispose(); } base.Dispose(disposing); }
    }
}
