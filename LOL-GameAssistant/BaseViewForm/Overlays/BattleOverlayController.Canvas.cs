using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed partial class BattleOverlayController
{
    // 同一帧复用字体和画刷，画面无变化时由控制器直接复用整张位图。
    private sealed class BoardCanvas(Graphics graphics) : IDisposable
    {
        private readonly ThemePalette _theme = UiTheme.Palette;
        private readonly bool _opaque = SystemInformation.HighContrast;
        internal bool Dark => _theme.IsDark;
        internal Color Ink => _theme.TextPrimary;
        internal Color Soft => Dark ? Color.FromArgb(209, 223, 244) : Color.FromArgb(45, 61, 86);
        internal Color Muted => Dark ? Color.FromArgb(176, 197, 222) : Color.FromArgb(70, 86, 110);
        internal Color Blue => Dark ? Color.FromArgb(134, 203, 255) : Color.FromArgb(19, 85, 171);
        internal Color Red => Dark ? Color.FromArgb(255, 159, 178) : Color.FromArgb(170, 43, 74);
        internal Color Mine => Dark ? Color.FromArgb(255, 216, 139) : Color.FromArgb(130, 78, 3);
        internal Color Teal => MatchColors.Win(_theme);
        internal Color Peach => Dark ? Color.FromArgb(255, 188, 144) : Color.FromArgb(156, 70, 26);
        internal Color Violet => Dark ? Color.FromArgb(208, 188, 255) : Color.FromArgb(104, 64, 174);
        internal Color Pink => Dark ? Color.FromArgb(248, 176, 220) : Color.FromArgb(154, 49, 119);
        internal Color Rule => Color.FromArgb(Dark ? 47 : 34, Ink);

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
        private static GraphicsPath Rounded(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
            path.AddRoundedRectangle(rect, new SizeF(r, r));
            return path;
        }

        internal void Pill(float x, float y, float w, float h, Color color)
        {
            if (w <= 0 || h <= 0) return;
            using var path = Rounded(new(x, y, w, h), Math.Min(w, h) / 2);
            graphics.FillPath(Brush(color), path);
        }

        // 仅在已有的 ARGB 面板上合成色彩和高光，避开对游戏画面的采样。
        internal void Backdrop(int width, int height)
        {
            var rect = new RectangleF(3, 2, width - 6, height - 6);
            float radius = height <= CompactHeight ? 18 : 24;
            using var shadow = Rounded(new(1, 3, width - 2, height - 3.5f), radius + 2);
            graphics.FillPath(Brush(Color.FromArgb(42, 4, 12, 28)), shadow);
            int alpha = _opaque ? 255 : Dark ? 218 : 226;
            using var path = Rounded(rect, radius);
            using var wash = new LinearGradientBrush(rect, Color.Black, Color.White, LinearGradientMode.Horizontal)
            {
                InterpolationColors = new ColorBlend
                {
                    Positions = [0, .5f, 1],
                    Colors = Dark
                        ? [Color.FromArgb(alpha, 16, 39, 67), Color.FromArgb(alpha, 15, 25, 45), Color.FromArgb(alpha, 45, 30, 55)]
                        : [Color.FromArgb(alpha, 206, 229, 255), Color.FromArgb(alpha, 234, 241, 254), Color.FromArgb(alpha, 250, 224, 236)]
                }
            };
            graphics.FillPath(wash, path);
            using var sheen = new LinearGradientBrush(rect, Color.FromArgb(Dark ? 22 : 60, Color.White),
                Color.FromArgb(0, Color.White), LinearGradientMode.Vertical);
            graphics.FillPath(sheen, path);
            DrawRim(path, rect, 1.2f);
        }

        private void DrawRim(GraphicsPath path, RectangleF rect, float thickness)
        {
            using var edge = new LinearGradientBrush(rect, GlassStyle.Rim(_theme),
                Dark ? Color.FromArgb(22, Color.White) : Color.FromArgb(32, 44, 72, 119), LinearGradientMode.Vertical);
            using var pen = new Pen(edge, thickness);
            graphics.DrawPath(pen, path);
        }

        internal void Banner(string title, string subtitle, string hotkey, int width, int height)
        {
            bool compact = height <= 40;
            float fontSize = compact ? 16 : 19;
            float titleWidth = Measure(title, fontSize, true) + 5;
            float mid = height / 2f + 1;
            float left = compact ? 17 : 21;
            // 三根高度递增的统计柱与行内近况图相呼应。
            for (int i = 0; i < 3; i++)
            {
                float barHeight = (compact ? 6 : 8) + 4 * i;
                Pill(left + 6 * i, mid + (compact ? 7 : 8) - barHeight, 4, barHeight, Blue);
            }
            left += 25;
            Text(title, left, 1, titleWidth, height, fontSize, Ink, true);
            left += titleWidth + 10;
            string hint = Local("松开隐藏", "Release to hide");
            string hold = Local("按住", "Hold");
            float hintWidth = Measure(hint, 12) + 3;
            float holdWidth = Measure(hold, 12) + 3;
            float keyWidth = Math.Clamp(Measure(hotkey, 12, true) + 18, 29, 130);
            float keyX = width - 28 - hintWidth - keyWidth;
            float keyY = mid - 11;
            var key = new RectangleF(keyX, keyY, keyWidth, 22);
            using var keyPath = Rounded(key, 7);
            graphics.FillPath(Brush(Color.FromArgb(Dark ? 30 : 184, Color.White)), keyPath);
            DrawRim(keyPath, key, 1);
            Text(hotkey, keyX + 4, keyY, keyWidth - 8, 22, 12, Ink, true, StringAlignment.Center);
            Text(hold, keyX - holdWidth - 6, 1, holdWidth, height, 12, Soft);
            Text(hint, keyX + keyWidth + 8, 1, hintWidth, height, 12, Soft);
            if (subtitle.Length > 0)
            {
                Fill(left, mid - 7, 1, 14, Rule);
                Text(subtitle, left + 13, 1, keyX - holdWidth - left - 37, height, 12.5f, Soft);
            }
        }

        internal void TeamHeader(float x, float y, float w, float h, Color accent)
        {
            var rect = new RectangleF(x, y, w, h);
            using var path = Rounded(rect, 10);
            using var fill = new LinearGradientBrush(rect, Color.FromArgb(Dark ? 52 : 29, accent),
                Color.FromArgb(Dark ? 12 : 5, accent), LinearGradientMode.Horizontal);
            graphics.FillPath(fill, path);
            Pill(x + 9, y + 6, 4, h - 12, accent);
        }

        internal void PlayerCard(float x, float y, float w, float h, Color accent, bool self)
        {
            if (w <= 1 || h <= 1) return;
            var rect = new RectangleF(x, y, w, h);
            using var path = Rounded(rect, h > 70 ? 14 : 10);
            using var fill = new LinearGradientBrush(rect, GlassStyle.PanelTop(_theme),
                GlassStyle.PanelBottom(_theme), LinearGradientMode.Vertical);
            graphics.FillPath(fill, path);
            if (self)
            {
                var gold = Dark ? Mine : Color.FromArgb(229, 159, 39);
                graphics.FillPath(Brush(Color.FromArgb(Dark ? 26 : 32, gold)), path);
                using var ring = new Pen(Color.FromArgb(180, gold), 1.4f);
                graphics.DrawPath(ring, path);
            }
            else DrawRim(path, rect, 1f);
            float stripe = Math.Min(25, h * .42f);
            Pill(x + 1, y + (h - stripe) / 2, 3, stripe, self ? Mine : Color.FromArgb(165, accent));
        }

        internal void Portrait(Image? image, float x, float y, float size, Color accent)
        {
            var rect = new RectangleF(x, y, size, size);
            using var mask = Rounded(rect, size * .3f);
            if (image != null)
            {
                var state = graphics.Save();
                graphics.SetClip(mask, CombineMode.Intersect);
                graphics.DrawImage(image, rect);
                graphics.Restore(state);
            }
            else
            {
                graphics.FillPath(Brush(Color.FromArgb(22, accent)), mask);
                var ink = Brush(Color.FromArgb(130, accent));
                graphics.FillEllipse(ink, x + .36f * size, y + .2f * size, .28f * size, .28f * size);
                graphics.FillEllipse(ink, x + .23f * size, y + .55f * size, .54f * size, .26f * size);
            }
            using var rim = new Pen(Color.FromArgb(146, accent), 1.2f);
            graphics.DrawPath(rim, mask);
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
            if (string.IsNullOrEmpty(value) || width <= 0 || height <= 0) return;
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
