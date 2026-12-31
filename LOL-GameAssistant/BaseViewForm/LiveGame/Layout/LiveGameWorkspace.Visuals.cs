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
        protected ThemePalette Palette { get; private set; } = UiTheme.Palette;
        protected bool HasWallpaper { get; private set; }
        protected bool Glass { get; private set; }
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
            Glass = HasWallpaper && WallpaperPainter.UsesGlass(this);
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
            bool surface = fill.ToArgb() == Palette.Surface.ToArgb() || fill.ToArgb() == Palette.SurfaceRaised.ToArgb() ||
                fill.ToArgb() == Palette.SurfaceMuted.ToArgb();
            if (Glass && surface)
            {
                using var glass = new LinearGradientBrush(new RectangleF(x, y, width, height),
                    GlassStyle.PanelTop(Palette), GlassStyle.PanelBottom(Palette), LinearGradientMode.Vertical);
                Canvas.FillPath(glass, path);
                // 本人、悬停和同组高亮沿用各自的描边。
                if (stroke == null || stroke == Palette.Border) stroke = GlassStyle.Rim(Palette);
            }
            else if (!HasWallpaper || !surface)
            {
                using var brush = new SolidBrush(fill);
                Canvas.FillPath(brush, path);
            }
            if (stroke.HasValue) { using var pen = new Pen(stroke.Value); Canvas.DrawPath(pen, path); }
        }

        protected static Color Rgb(int value) => Color.FromArgb(255, Color.FromArgb(value));
        protected Color TeamColor(bool red) => Palette.IsDark
            ? Rgb(red ? 0xFF91A2 : 0x86C5FF) : Rgb(red ? 0xB53151 : 0x1766BB);

        protected void Portrait(LivePlayerForm player, float x, float y, float size, Color ring, string initials, Image? source = null)
        {
            using var circle = new GraphicsPath(); circle.AddEllipse(x, y, size, size);
            var state = Canvas.Save(); Canvas.SetClip(circle);
            if ((source ?? player.LayoutPortrait) is { } image) Canvas.DrawImage(image, x, y, size, size);
            else
            {
                using var fill = new SolidBrush(Palette.SurfaceMuted); Canvas.FillEllipse(fill, x, y, size, size);
                TextAt(initials.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(initials) : "?",
                    Bold, Palette.TextSecondary, x, y, size, size, center: true);
            }
            Canvas.Restore(state);
            using var pen = new Pen(ring, 1.5f); Canvas.DrawEllipse(pen, x, y, size, size);
        }

        public virtual void ApplyTheme(ThemePalette palette)
        { Palette = palette; BackColor = palette.Surface; ForeColor = palette.TextPrimary; Invalidate(); }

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
        internal string Role { get; }
        internal bool RedTeam { get; }
        private readonly bool _self, _manual, _sidesKnown;
        private readonly ToolTip _tip = new() { CustomWidth = 418, InitialDelay = 300, ReshowDelay = 300, AutoPopDelay = 16000 };
        private bool _hover, _related, _sameGroup;
        private int _firstMatch, _visibleMatches, _wheelDelta;
        private IReadOnlyList<MatchHistoryGame>? _history;
        private string[] _historyNames = [];
        private LiveHistoryFilter _historyFilter;
        private readonly System.Windows.Forms.Timer _scrollIdle = new() { Interval = 700 };
        private string _summary = "";
        private string _champion = "";
        private string _portraitHeader = "";
        private string? _portraitPreview;
        private string _portraitTip = "";
        private string _ratingTip = "";
        private readonly List<(RectangleF Bounds, string Key)> _tagHits = [];
        private readonly List<(string Key, string Caption, Color Color)> _badges = [];
        private string? _hoverTag;
        private string? _tagTip;
        private bool _refreshTip;
        private readonly List<(RectangleF Bounds, string Tip)> _rows = [];
        internal Action? QueryPlayer;
        internal Action<Point>? ShowMenu;
        internal Action<PlayerTile?, bool>? HighlightRelated;
        private Color Gold => Rgb(Palette.IsDark ? 0xFFD166 : 0x946000);
        private Color Relationship => Rgb(Palette.IsDark ? 0xCBB0FF : 0x7040A5);
        private Color Victory => Rgb(Palette.IsDark ? 0x6BDDB8 : 0x08775E);
        private Color Defeat => Rgb(Palette.IsDark ? 0xFFA4AF : 0xB13F50);

        internal PlayerTile(LivePlayerForm player, bool red, bool self, string role, bool manual, bool sidesKnown)
        {
            Player = player; RedTeam = red; _self = self; Role = role; _manual = manual;
            _sidesKnown = sidesKnown;
            _scrollIdle.Tick += (_, _) => { _scrollIdle.Stop(); Invalidate(); };
            VisibleChanged += (_, _) =>
            {
                if (Disposing || IsDisposed) return;
                if (Visible)
                {
                    if (Parent != null && !Player.IsDisposed) Player.EnsureHistoryArtwork();
                    return;
                }
                // 切到经典布局不会总是收到 MouseLeave，关闭已打开或正在等待的画像提示。
                _tip.Hide(this);
                if (_hover) EndHover();
            };
            SizeChanged += (_, _) =>
            {
                _tagHits.Clear();
                _rows.Clear();
                _refreshTip = _hover;
            };
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            MouseEnter += (_, _) =>
            {
                _hover = true;
                HighlightRelated?.Invoke(this, false);
                UpdateTip(PointToClient(MousePosition));
                Invalidate();
            };
            MouseLeave += (_, _) => EndHover();
            RefreshData();
        }

        private void EndHover()
        {
            _hover = false;
            _hoverTag = _tagTip = null;
            HighlightRelated?.Invoke(null, false);
            Invalidate();
        }

        internal void SetHighlight(bool highlight, bool sameGroup)
        {
            if (_related == highlight && (!highlight || _sameGroup == sameGroup)) return;
            _related = highlight;
            _sameGroup = sameGroup;
            Invalidate();
        }

        internal void RefreshData()
        {
            if (Player.IsDisposed || Player.Disposing) return;
            if (Parent != null && Visible) Player.EnsureHistoryArtwork();
            string role = Role.Length == 0 ? "" : Role + "，";
            string side = _sidesKnown ? (RedTeam ? "红方" : "蓝方") : (RedTeam ? "敌方" : "我方") + "，阵营待确认";
            AccessibleName = $"{side}，{Player.LayoutName}，{(_self ? "自己，" : "")}{Player.LayoutIdentity}，{role}{Player.LayoutRank}，胜率{Player.LayoutWinRate}，KDA {Player.LayoutKda}";
            _champion = Player.LayoutChampionName;
            string id = Player.LayoutName + Player.LayoutTag;
            _portraitHeader = _champion.Length == 0 ? id :
                (UiLanguage.IsEnglish ? $"Champion: {_champion}" : UiLanguage.T($"当前英雄：{_champion}")) + "\n" + id;
            if (_champion.Length > 0 && Player.LayoutChampionSummary.Length > 0)
                _portraitHeader += "\n" + Player.LayoutChampionSummary;
            _portraitPreview = null;
            if (_champion.Length > 0) AccessibleName += $"，当前英雄：{_champion}";
            if (Player.LayoutGroup.Length > 0) AccessibleName += $"，{Player.LayoutGroup}";
            if (!_self && Player.LayoutEncounter) AccessibleName += "，遇到过";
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
            _tagTip = null;
            _tagHits.Clear();
            _rows.Clear();
            _refreshTip = _hover;
            if (!_refreshTip) _tip.SetToolTip(this, _summary);
            Invalidate();
        }

        private string PortraitTip()
        {
            if (Player.QueryIdentity == null) return _portraitHeader;
            // 换账号或对局结束时，原卡片可能先于全景网格失效。只复用当前会话的摘要。
            string preview = Player.ProfilePreview;
            if (_portraitPreview == preview) return _portraitTip;
            _portraitPreview = preview;
            bool en = UiLanguage.IsEnglish;
            string state = preview.Length > 0 ? preview : Player.ProfileUnavailable
                ? en ? "History unavailable" : UiLanguage.T("战绩暂不可用")
                : en ? "Waiting for match history…" : UiLanguage.T("正在等待读取战绩…");
            string hint = en ? "Right-click to open the player profile." : UiLanguage.T("右键选择「玩家画像」查看详情");
            return _portraitTip = $"{_portraitHeader}\n\n{state}\n{hint}";
        }

        private bool IsMenu(Point p) => p.X >= Width - 26 * ScaleFactor && p.Y < 28 * ScaleFactor;

        private (RectangleF Bounds, string? Key) TagAt(Point p)
        {
            foreach (var hit in _tagHits)
                if (hit.Bounds.Contains(p.X / ScaleFactor, p.Y / ScaleFactor)) return hit;
            return default;
        }

        private string Explain(string key)
        {
            if (key == "综合评分") return _ratingTip;
            if (key == "自己") return UiLanguage.IsEnglish
                ? "Your player identity matches the signed-in account."
                : UiLanguage.T("当前对局中与登录账号身份匹配的玩家。");
            if (key != Role) return Player.TagExplanation(key);
            return UiLanguage.IsEnglish
                ? (_manual ? "Manually assigned in this view." : "Position supplied by the client.") + " Click to change."
                : UiLanguage.T(_manual ? "本局助手内手动指定的分路，点击可修改或恢复识别。" : "客户端提供的分路，点击可手动指定。");
        }

        private void UpdateTip(Point p)
        {
            if (Player.IsDisposed) return;
            string? key = TagAt(p).Key;
            if (_hoverTag != key)
            {
                _hoverTag = key;
                _tagTip = null;
                if (_hover) HighlightRelated?.Invoke(this, key == Player.LayoutGroup);
                Invalidate();
            }
            if (key != null)
            {
                _tip.SetToolTip(this, _tagTip ??= Explain(key));
                return;
            }
            bool overPortrait = p.X >= 0 && p.Y >= 0 && p.X < 57 * ScaleFactor && p.Y < 51 * ScaleFactor;
            var hit = _rows.Find(row => row.Bounds.Contains(p.X / ScaleFactor, p.Y / ScaleFactor));
            _tip.SetToolTip(this, IsMenu(p) ? UiLanguage.T("更多操作") : overPortrait ? PortraitTip() : hit.Tip ?? _summary);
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
            if (e.Button != MouseButtons.Left || Player.IsDisposed) return;
            var (bounds, key) = TagAt(e.Location);
            if (IsMenu(e.Location) || key == Role)
                ShowMenu?.Invoke(PointToScreen(e.Location));
            else if (key != null && key != "自己")
            {
                _tip.Hide(this);
                var anchor = Rectangle.Ceiling(new RectangleF(bounds.X * ScaleFactor, bounds.Y * ScaleFactor,
                    bounds.Width * ScaleFactor, bounds.Height * ScaleFactor));
                Player.OpenTagDetails(this, anchor, key);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && !IsMenu(e.Location) && TagAt(e.Location).Key == null)
                QueryPlayer?.Invoke();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Enter or Keys.Space) { QueryPlayer?.Invoke(); e.Handled = true; }
        }

        protected override void Render()
        {
            _rows.Clear();
            _tagHits.Clear();
            _visibleMatches = 0;
            if (Player.IsDisposed || W < 60 || H < 40) return;
            var team = _sidesKnown ? TeamColor(RedTeam) : Palette.TextSecondary;
            var accent = _self ? Gold : team;
            var name = _self ? Gold : Palette.TextPrimary;
            var muted = Palette.TextSecondary;
            var highlight = _related && _sameGroup ? Relationship : team;
            bool active = _hover || Focused || _related;
            float radius = Glass ? 10 : 6;
            var background = HasWallpaper && !Glass ? Color.FromArgb(210, Palette.SurfaceRaised) : Palette.SurfaceRaised;
            Box(.5f, .5f, W - 1, H - 1, background, _self ? Gold : active ? highlight : Palette.Border, radius);
            if (active) Box(1, 1, W - 2, H - 2, Color.FromArgb(18, highlight), radius: radius - .5f);
            if (_self) Box(1.5f, 1.5f, W - 3, H - 3, Color.Transparent, Gold, radius - 1);
            Box(7, 0, W - 14, 3, team, radius: 1);
            Portrait(Player, 8, 6, 44, accent, _champion.Length > 0 ? _champion : Player.LayoutName);
            if (Player.LayoutPortraitInset is { } profile)
            {
                Box(35, 30, 22, 22, background, radius: 11);
                Portrait(Player, 37, 32, 18, accent, Player.LayoutName, profile);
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
                TextAt(_champion, Small, muted, 54, 4, W - 79, 21, center: true);
                if (Player.LayoutRatingTip.Length == 0)
                    TextAt(Player.LayoutTag, Small, muted, 56, 27, W - 58, 20, center: true);
            }
            else
            {
                float available = W - 83;
                float nameWidth = Math.Min(Canvas.MeasureString(Player.LayoutName, Bold).Width, available);
                string secondary = W >= 286 && _champion.Length > 0 ? _champion : Player.LayoutTag;
                float tagWidth = secondary.Length == 0 ? 0 :
                    Math.Min(Math.Min(96, available - Math.Min(56, nameWidth)), Canvas.MeasureString(secondary, Small).Width);
                nameWidth = Math.Min(nameWidth, available - tagWidth);
                TextAt(Player.LayoutName, Bold, name, 58, 4, nameWidth, 21);
                TextAt(secondary, Small, muted, 58 + nameWidth, 5, tagWidth, 20);
            }
            TextAt("⋮", Bold, muted, W - 25, 3, 21, 23, center: true);

            var grade = Player.LayoutGrade;
            string gradeText = $"{Player.LayoutAssessment} {Player.LayoutScore}".Trim();
            float badgeWidth = Player.LayoutRatingTip.Length == 0 ? 0 :
                Math.Min(Math.Max(0, W - 63), Canvas.MeasureString(gradeText, Small).Width + 7);
            bool narrow = W < 286;
            // 缩放后若连一行历史都放不下，段位保留在卡片悬停说明中，优先让战绩可见、可滚动。
            bool compactHeight = narrow && H < (tiny ? 189 : 154);
            bool badgeAboveRank = W < 244 || compactHeight;
            if (badgeWidth > 0 && Player.LayoutScore.Length > 0 &&
                (Canvas.MeasureString(gradeText, Small).Width > badgeWidth ||
                 !tiny && badgeAboveRank && _champion.Length != 0 && W - 67 - badgeWidth < 42))
            {
                gradeText = Player.LayoutScore;
                badgeWidth = Math.Min(badgeWidth, Canvas.MeasureString(gradeText, Small).Width + 7);
            }
            if (narrow && !tiny)
                TextAt(_champion, Small, muted, 58, 27, W - 67 - (badgeAboveRank ? badgeWidth : 0), 20);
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
            if (!compactHeight)
            {
                RankCell(rankLeft, UiLanguage.IsEnglish ? "Solo " : UiLanguage.T("单 "), Player.SoloRank);
                if (tiny) rankY += 18;
                RankCell(tiny ? rankLeft : rankLeft + rankWidth, UiLanguage.IsEnglish ? "Flex " : UiLanguage.T("灵 "), Player.FlexRank);
            }

            if (badgeWidth > 0)
            {
                var color = grade switch
                {
                    RecentPerformanceLabel.Upper => Victory,
                    RecentPerformanceLabel.Lower or RecentPerformanceLabel.Human => Defeat,
                    _ => muted
                };
                float gradeY = badgeAboveRank ? 28 : rankY + 1;
                float gradeX = W - badgeWidth - 5;
                DrawBadge("综合评分", gradeText, color, gradeX, gradeY, badgeWidth);
            }

            float y = compactHeight ? rankY : rankY + 22;
            float mid = W / 2;
            float statsHeight = narrow ? 20 : 23;
            // 极矮窗口优先保留标签和至少一条可滚动战绩，胜率、KDA 仍在卡片提示内。
            if (H - y < statsHeight + 22 + 38) statsHeight = 0;
            else if (tiny)
            {
                TextAt(Player.LayoutWinRate, Small, Victory, 4, y, 36, 20, center: true);
                TextAt($"KDA {Player.LayoutKda}", Small, Palette.TextPrimary, 40, y, W - 44, 20, center: true);
            }
            else if (W < 184)
            {
                TextAt($"{Player.LayoutWinRate} ({Player.LayoutSamples})", Small, Victory, 4, y, mid - 4, 21, center: true);
                TextAt($"KDA {Player.LayoutKda}", Small, Palette.TextPrimary, mid, y, mid - 4, 21, center: true);
            }
            else
            {
                TextAt(Player.LayoutWinRate, Bold, Victory, 6, y, mid - 36, 21, right: true);
                TextAt($"({Player.LayoutSamples})", Small, muted, mid - 30, y, 34, 21);
                TextAt("KDA", Small, muted, mid + 6, y, 32, 21);
                TextAt(Player.LayoutKda, Bold, Palette.TextPrimary, mid + 38, y, mid - 42, 21);
            }
            y += statsHeight;

            y = DrawBadges(y);
            DrawHistory(y);
            if (_refreshTip)
            {
                _refreshTip = false;
                if (_hover && IsHandleCreated) UpdateTip(PointToClient(MousePosition));
            }
        }

        private void DrawBadge(string key, string caption, Color color, float x, float y, float width)
        {
            bool hovered = _hoverTag == key;
            Box(x, y, width, 18, Color.FromArgb(hovered ? 40 : 23, color), hovered ? color : null, radius: 4);
            TextAt(caption, Small, color, x, y, width, 18, center: true);
            _tagHits.Add((new RectangleF(x, y, width, 18), key));
        }

        private float DrawBadges(float y)
        {
            _badges.Clear();
            bool en = UiLanguage.IsEnglish;
            if (Role.Length > 0)
            {
                string label = en ? Role switch
                {
                    "上路" => "Top", "打野" => "JGL", "中路" => "Mid", "下路" => "Bot", "辅助" => "Sup", _ => "Fill"
                } : UiLanguage.T(Role);
                _badges.Add((Role, label, _sidesKnown ? TeamColor(RedTeam) : Palette.TextSecondary));
            }
            if (!_self && Player.LayoutEncounter)
                _badges.Add(("遇到过", en ? "Met" : UiLanguage.T("遇到过"), Relationship));
            if (Player.LayoutGroup.Length > 0)
            {
                string group = Player.LayoutGroup;
                string caption = en
                    ? group.Replace("疑似开黑", "Party? ").Replace("开黑", "Party ")
                    : UiLanguage.T(group);
                _badges.Add((group, caption, Relationship));
            }
            if (Player.LayoutTraits.Count == 0 && Math.Abs(Player.LayoutStreak) >= 3)
            {
                bool streak = Player.LayoutStreak > 0;
                int n = Math.Abs(Player.LayoutStreak);
                string key = streak ? $"{n}连胜" : $"{n}连败";
                _badges.Add((key, en ? (streak ? $"{n}W" : $"{n}L") : UiLanguage.T(key), streak ? Victory : Defeat));
            }
            foreach (string trait in Player.LayoutTraits)
                _badges.Add((trait, trait, Palette.TextSecondary));

            // 提前为溢出入口预留宽度，窄卡片仍可打开全部说明及交手档案。
            float x = 7;
            float overflow = Canvas.MeasureString("+9", Small).Width + 8;
            // “自己”和分路不在资料页中。窄卡片保留本人金边、可点击分路和真实的剩余标签数。
            if (_self)
            {
                string me = en ? "Me" : UiLanguage.T("自己");
                float needed = Canvas.MeasureString(me, Small).Width + 8 + 14;
                if (Role.Length > 0) needed += Canvas.MeasureString(_badges[0].Caption, Small).Width + 12;
                if (_badges.Count > (Role.Length > 0 ? 1 : 0)) needed += overflow + 4;
                if (needed <= W) _badges.Insert(0, ("自己", me, Gold));
            }
            if (_badges.Count == 0) return y;
            for (int i = 0; i < _badges.Count; i++)
            {
                var (key, caption, color) = _badges[i];
                float width = Canvas.MeasureString(caption, Small).Width + 8;
                float remaining = W - x - 7;
                float reserve = i + 1 < _badges.Count ? overflow + 4 : 0;
                if (width + reserve > remaining && key == Role)
                {
                    caption = System.Globalization.StringInfo.GetNextTextElement(caption);
                    width = remaining - reserve;
                }
                else if (width + reserve > remaining)
                {
                    DrawBadge("更多标签", $"+{_badges.Count - i}", Palette.TextPrimary, x, y, Math.Min(overflow, remaining));
                    break;
                }
                DrawBadge(key, caption, color, x, y, width);
                x += width + 4;
            }
            return y + 22;
        }

        private void DrawHistory(float y)
        {
            var muted = Palette.TextSecondary;
            var games = Player.LayoutHistory;
            if (!ReferenceEquals(_history, games))
            {
                // 部分摘要补齐或刷新时，保留当前正在阅读的对局。主动切换筛选仍从头开始。
                var previous = _history;
                int first = _firstMatch;
                _history = games;
                _historyNames = Enumerable.Range(0, games.Count).Select(Player.LayoutHeroName).ToArray();
                _firstMatch = _wheelDelta = 0;
                if (previous != null && first > 0 && first < previous.Count && _historyFilter == Player.HistoryFilter)
                    for (int i = 0; i < games.Count; i++)
                        if (games[i].GameId == previous[first].GameId) { _firstMatch = i; break; }
                _historyFilter = Player.HistoryFilter;
                _scrollIdle.Stop();
            }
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
                {
                    float x = 7 + i * step;
                    DrawHistoryIcon(i, x, y, size);
                    if (_historyNames[i].Length > 0) _rows.Add((new RectangleF(x, y, size, size), _historyNames[i]));
                }
                y += size + 5;
            }
            if (H - y < 26) return;
            int count = Math.Clamp((int)((H - y - 4) / 34), 1, games.Count);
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
            else
            {
                Box(x, y, size, size, Color.FromArgb(25, Palette.TextSecondary), radius: 3);
                if (size < 16) return;
                string name = _historyNames[index];
                string initial = name.Length == 0 || name.StartsWith("英雄", StringComparison.Ordinal)
                    ? "?" : System.Globalization.StringInfo.GetNextTextElement(name);
                TextAt(initial, Small, Palette.TextPrimary, x, y, size, size, center: true);
            }
        }

        private void DrawMatch(MatchHistoryGame game, int index, float y, float h)
        {
            var p = game.GetParticipant(Player.Puuid);
            bool remake = !game.IsCompletedGame();
            bool? won = !remake && p?.stats?.HasWinResult == true ? p.IsWin() : null;
            string result = remake ? "重开" : won switch { true => "胜", false => "负", _ => "—" };
            Color resultColor = won switch { true => Victory, false => Defeat, _ => Palette.TextSecondary };
            string mode = game.GetModeText();
            string kda = p?.stats?.HasKdaResult == true ? p.GetKdaText() : "—";
            string date = game.GameCreation is > 0 and <= 253402300799999
                ? DateTimeOffset.FromUnixTimeMilliseconds(game.GameCreation).ToLocalTime().ToString("MM-dd HH:mm") : "—";
            var honors = Player.LayoutRow(index)?.Honors;
            string? honor = honors?.Mvp ?? honors?.Feats.FirstOrDefault();
            string hero = _historyNames[index].Length == 0 ? "" : _historyNames[index] + "  ·  ";
            _rows.Add((new RectangleF(6, y, W - 12, h), $"{hero}{mode}  ·  {date}  ·  {result}  ·  {kda}  {honors?.Text}"));
            Box(6, y, W - 12, h, Color.FromArgb(Palette.IsDark ? 23 : 16, resultColor), radius: 4);
            Box(6, y + 3, 2, h - 6, resultColor, radius: 1);
            float size = Math.Min(29, h - 5);
            DrawHistoryIcon(index, 10, y + (h - size) / 2, size);
            float left = 14 + size;
            if (h < 32)
            {
                TextAt(result, Small, resultColor, left, y, 26, h);
                TextAt(kda, Small, Palette.TextPrimary, left + 26, y, W - left - 36, h, right: true);
                return;
            }
            float half = h / 2;
            if (W < 150)
            {
                // 日期和完整模式保留在悬停信息中，优先确保胜负和 KDA 可以直接读到。
                TextAt(CompactMode(mode), Small, Palette.TextPrimary, left, y, W - left - 30, half);
                TextAt(result, Small, resultColor, W - 31, y, 26, half, center: true);
                TextAt(kda, Small, Palette.TextPrimary, left, y + half, W - left - 8, half);
                return;
            }
            bool compact = W < 245;
            float kdaWidth = compact ? Math.Clamp((W - left - 11) * .55f, 0, 70) : 80;
            float end = W - 11 - kdaWidth;
            TextAt(CompactMode(mode), Small, Palette.TextPrimary, left, y, end - left, half);
            TextAt(date, Small, Palette.TextSecondary, left, y + half, compact ? W - left - 43 : end - left - 30, half);
            TextAt(result, Small, resultColor, compact ? W - 41 : end - 31, y + half, 30, half, center: true);
            TextAt(kda, compact ? Small : Body, Palette.TextPrimary, end, y, kdaWidth, compact || honor != null ? half : h, right: true);
            if (honor != null && !compact)
                TextAt(honor, Small, Gold, end, y + half, kdaWidth, half, right: true);
        }

        protected override void Dispose(bool disposing)
        { if (disposing) { _scrollIdle.Dispose(); _tip.Dispose(); } base.Dispose(disposing); }
    }
}
