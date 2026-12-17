using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using System.Text.RegularExpressions;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>选择历史版本只改变说明，下载目标始终是最新版本。</summary>
internal sealed class UpdateHistoryView : TableLayoutPanel, IThemeAware
{
    private readonly ListBox _versions = new()
    {
        Name = "UpdateHistoryVersions", Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, Margin = new Padding(10, 0, 10, 10)
    };
    private readonly Label _caption = Heading();
    private readonly Label _title = Heading();
    private readonly NotesView _notes = new();

    private static Label Heading() => new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(20, 0, 0, 0), Margin = Padding.Empty, UseMnemonic = false
    };

    internal UpdateHistoryView(UpdateRelease release)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bool en = UiLanguage.IsEnglish;
        _caption.Text = en ? "Version history" : "版本历史";
        _versions.AccessibleName = _caption.Text;
        Controls.Add(_caption, 0, 0);
        Controls.Add(_versions, 0, 1);
        Controls.Add(_title, 1, 0);
        Controls.Add(_notes, 1, 1);

        var history = release.History.ToList();
        string latest = release.Version.ToString();
        if (history.Count == 0 || history[0].Version != latest)
            history.Insert(0, new(latest, history.Count == 0 ? release.ReleaseNotes : ""));
        _versions.ItemHeight = 40;
        _versions.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var colors = UiTheme.Palette;
            bool selected = e.State.HasFlag(DrawItemState.Selected);
            using var background = new SolidBrush(selected ? colors.BlueHeader : colors.Surface);
            e.Graphics.FillRectangle(background, e.Bounds);
            var rect = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(10), 0);
            TextRenderer.DrawText(e.Graphics, _versions.Items[e.Index]?.ToString(), Font, rect,
                selected ? Color.White : colors.TextSecondary, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        };
        foreach (var entry in history) _versions.Items.Add("v" + entry.Version);
        _versions.SelectedIndexChanged += (_, _) =>
        {
            if (_versions.SelectedIndex < 0) return;
            var entry = history[_versions.SelectedIndex];
            int count = _notes.ShowNotes(entry.Notes);
            _title.Text = $"v{entry.Version}     " + (en ? $"{count} changes" : $"{count} 项更新");
        };
        _versions.SelectedIndex = 0;
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = _caption.BackColor = _versions.BackColor = palette.Surface;
        _title.BackColor = _notes.BackColor = palette.SurfaceRaised;
        _title.ForeColor = palette.Accent;
        _notes.ForeColor = palette.TextPrimary;
        Invalidate(true);
    }

    private sealed class NotesView : ScrollableControl
    {
        private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix |
            TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
        private string[] _lines = [];
        private readonly List<Rectangle> _bounds = [];

        public NotesView()
        {
            Name = "UpdateReleaseNotes";
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            DoubleBuffered = AutoScroll = ResizeRedraw = true;
            TabStop = true;
        }

        public int ShowNotes(string notes)
        {
            Text = notes.ReplaceLineEndings(Environment.NewLine);
            AccessibleName = Text;
            _lines = notes.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => Regex.Replace(line, @"^(?:\d+[.、]|•)\s*", ""))
                .Where(line => line.Length > 0).ToArray();
            int count = _lines.Length;
            if (count == 0) _lines = [UiLanguage.IsEnglish ? "No release notes provided." : "此版本未提供更新说明。"];
            AutoScrollPosition = Point.Empty;
            MeasureRows();
            return count;
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); MeasureRows(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); MeasureRows(); }
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }

        private void MeasureRows()
        {
            if (Width <= 0 || _lines.Length == 0) return;
            int left = LogicalToDeviceUnits(85), gap = LogicalToDeviceUnits(10);
            int width = Math.Max(1, Width - left - SystemInformation.VerticalScrollBarWidth - gap);
            int y = gap;
            _bounds.Clear();
            foreach (var line in _lines)
            {
                int height = TextRenderer.MeasureText(line, Font, new Size(width, int.MaxValue), Flags).Height;
                height = Math.Max(height, LogicalToDeviceUnits(23));
                _bounds.Add(new Rectangle(left, y, width, height));
                y += height + gap * 2;
            }
            AutoScrollMinSize = new Size(0, y);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var p = UiTheme.Palette;
            bool en = UiLanguage.IsEnglish;
            using var border = new Pen(p.Border);
            for (int i = 0; i < _bounds.Count; i++)
            {
                var r = _bounds[i];
                r.Offset(AutoScrollPosition);
                if (r.Bottom < 0 || r.Top >= ClientSize.Height) continue;
                string line = _lines[i];
                var (tag, color) = line switch
                {
                    _ when line.StartsWith("修复") => (en ? "Fix" : "修复", p.IsDark ? Color.Turquoise : Color.Teal),
                    _ when line.StartsWith("新增") => (en ? "New" : "新增", p.IsDark ? Color.Plum : Color.DarkViolet),
                    _ when line.StartsWith("优化") || line.Contains("改为") => (en ? "Better" : "优化", p.Accent),
                    _ => (en ? "Note" : "更新", p.TextSecondary)
                };
                var badge = new Rectangle(LogicalToDeviceUnits(20), r.Y, LogicalToDeviceUnits(52), LogicalToDeviceUnits(23));
                using var tint = new SolidBrush(Color.FromArgb(30, color));
                e.Graphics.FillRectangle(tint, badge);
                TextRenderer.DrawText(e.Graphics, tag, Font, badge, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(e.Graphics, line, Font, r, ForeColor, Flags);
                int y = r.Bottom + LogicalToDeviceUnits(9);
                e.Graphics.DrawLine(border, badge.Left, y, r.Right, y);
            }
        }
    }
}
