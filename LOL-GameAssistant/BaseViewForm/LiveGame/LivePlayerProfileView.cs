using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Helper;
using Button = AntdUI.Button;
using Label = AntdUI.Label;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>与标签、交手档案共用一个窗口。切换维度只筛选已加载的本地快照。</summary>
internal sealed class LivePlayerProfileView : UserControl, IThemeAware
{
    private readonly LivePlayerForm _card;
    private readonly Button[] _filters = [Choice("profileMode"), Choice("profileChampion"), Choice("profileLane")];
    private readonly Label _source = new() { Name = "profileSource", Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly Label _summary = new() { Name = "profileSummary", Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly Label _caption = new() { Name = "profileCaption", Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly AntdUI.Input _evidence = new()
    {
        Name = "profileEvidence", Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, AutoScroll = true, Radius = 6
    };
    private readonly TableLayoutPanel _metrics = new() { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 3, Margin = Padding.Empty };
    private readonly MetricButton[] _buttons = Enumerable.Range(0, 6).Select(i => new MetricButton(i)).ToArray();
    private readonly TableLayoutPanel _layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
    private LivePlayerProfile? _data;
    private int _scope, _selected, _champion;
    private string _lane = "", _language = "";
    private string _coverage = "";
    private bool _unavailable;
    private IReadOnlyList<ProfileAspect> _aspects = [];

    private static Button Choice(string name) => new() { Name = name, Dock = DockStyle.Fill, Margin = Padding.Empty };
    private static string T(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);

    internal LivePlayerProfileView(LivePlayerForm card)
    {
        Name = "livePlayerProfile";
        WindowLayout.ConfigureDpi(this);
        _card = card;
        Dock = DockStyle.Fill;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 41, 35, 158, 29 })
            _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        for (int i = 0; i < _filters.Length; ++i)
        {
            int index = i;
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, i == 0 ? 92 : 106));
            head.Controls.Add(_filters[i], i, 0);
            _filters[i].Click += (_, _) => { _scope = index; RefreshData(true); };
        }
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.Controls.Add(_source, 3, 0);
        for (int i = 0; i < 3; i++) _metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        for (int i = 0; i < 2; i++) _metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        for (int i = 0; i < _buttons.Length; i++)
        {
            int index = i;
            _buttons[i].Click += (_, _) => SelectMetric(index);
            _metrics.Controls.Add(_buttons[i], i % 3, i / 3);
        }
        _layout.Controls.Add(head, 0, 0);
        _layout.Controls.Add(_summary, 0, 1);
        _layout.Controls.Add(_metrics, 0, 2);
        _layout.Controls.Add(_caption, 0, 3);
        _layout.Controls.Add(_evidence, 0, 4);
        Controls.Add(_layout);
    }

    internal void RefreshData(bool force = false)
    {
        var data = _card.ProfileData;
        if (!force && ReferenceEquals(data, _data) && _champion == _card.ProfileChampion &&
            _lane == _card.ProfilePosition && _language == UiLanguage.Mode && _unavailable == _card.ProfileUnavailable) return;
        _data = data;
        _language = UiLanguage.Mode;
        _champion = _card.ProfileChampion;
        _lane = _card.ProfilePosition;
        _unavailable = _card.ProfileUnavailable;
        bool ready = data is { IsReference: false };
        _filters[0].Text = T("同模式", "Mode");
        _filters[1].Text = T("当前英雄", "Champion");
        _filters[2].Text = T("当前分路", "Position");
        _filters[1].Enabled = ready && _champion > 0;
        _filters[2].Enabled = ready && data!.HasLanes && _lane.Length != 0;
        if (!_filters[_scope].Enabled) _scope = 0;
        for (int i = 0; i < _filters.Length; ++i)
            _filters[i].Type = i == _scope ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;

        string filter = _scope switch
        {
            1 => LivePlayerForm.ProfileHero(_champion), 2 => ProfilePresentation.Lane(_lane), _ => _card.ProfileMode
        };
        _source.Text = data == null ? filter :
            $"{filter}  ·  {T("近 90 天", "90 days")}  ·  {_card.ProfileSource}  ·  {_card.ProfileUpdated}";
        var slice = data?.Slice(_scope == 1 ? _champion : 0, _scope == 2 ? _lane : "");
        bool empty = !ready || slice!.Games.Count == 0;
        _metrics.Visible = !empty;
        if (empty)
        {
            _summary.Text = data == null ? _unavailable ? T("战绩暂不可用", "History unavailable") :
                    T("正在等待读取战绩…", "Waiting for match history…")
                : data.IsReference ? T("当前模式未确认或仅有参考战绩", "Unconfirmed mode or reference data only")
                : T("此范围内没有可核实的战绩", "No verified games for this selection");
            _caption.Text = T("数据范围", "Sample rules");
            _evidence.Text = T("只使用已读取的同模式战绩摘要，不混用全模式兜底数据。排除自定义、重开、人机、明确挂机和无法核对身份的记录。\r\n切换英雄或分路时会分别核对样本，不根据英雄猜测位置。",
                "Only loaded same-mode summaries count. Custom, remade, bot, confirmed AFK and unidentified games are excluded.\r\nChampion and position filters are assessed independently. Positions are never guessed.");
            _evidence.AccessibleName = _caption.Text;
            _evidence.ScrollLine(0);
            _layout.RowStyles[2].Height = 0;
            _aspects = [];
            return;
        }

        _layout.RowStyles[2].Height = WindowLayout.Px(this, 158);
        _coverage = T($"胜负与 KDA 齐全 {slice!.Paired}/{slice.Total} 场", $"Complete results {slice!.Paired}/{slice.Total}");
        _summary.Text = ProfilePresentation.Summary(data!, slice, _scope == 1, _scope == 2);
        _aspects = ProfilePresentation.Aspects(data!, slice, _champion, _lane);
        if (_selected >= _aspects.Count) _selected = 0;
        for (int i = 0; i < _buttons.Length; i++)
        {
            _buttons[i].Visible = i < _aspects.Count;
            if (i < _aspects.Count) _buttons[i].Bind(_aspects[i]);
        }
        SelectMetric(_selected);
    }

    private void SelectMetric(int index)
    {
        if ((uint)index >= (uint)_aspects.Count) return;
        _selected = index;
        for (int i = 0; i < _buttons.Length; i++) _buttons[i].SetSelected(i == index);
        var item = _aspects[index];
        _caption.Text = $"{item.Title}  ·  {_coverage}  ·  {T("点击上方指标查看依据", "Select a metric for evidence")}";
        _evidence.Text = item.Evidence;
        _evidence.AccessibleName = item.Title;
        _evidence.ScrollLine(0);
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        _source.ForeColor = _caption.ForeColor = palette.TextSecondary;
        _summary.ForeColor = palette.TextPrimary;
        foreach (var button in _buttons) button.ApplyTheme(palette);
    }

    private sealed class MetricButton : System.Windows.Forms.Button, IThemeAware
    {
        private readonly Font _title = new(UiMetrics.FontFamily, 9);
        private readonly Font _value = new(UiMetrics.FontFamily, 11, FontStyle.Bold);
        private ThemePalette _palette = UiTheme.Palette;
        private ProfileAspect? _item;
        private bool _selected, _hover;

        internal MetricButton(int index)
        {
            Name = $"profileMetric{index}";
            Dock = DockStyle.Fill;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            UseVisualStyleBackColor = false;
        }

        internal void Bind(ProfileAspect item)
        {
            _item = item;
            AccessibleName = $"{item.Title}  {item.Value}  {item.Note}";
            Invalidate();
        }

        internal void SetSelected(bool value) { _selected = value; Invalidate(); }
        public void ApplyTheme(ThemePalette palette) { _palette = palette; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var p = _palette;
            var g = e.Graphics;
            g.Clear(_selected || _hover ? UiAnimation.LerpColor(p.SurfaceRaised, p.Accent, _selected ? .13 : .07) : p.SurfaceRaised);
            if (_item == null || Width < 20 || Height < 20) return;
            int pad = WindowLayout.Px(this, 11);
            using var pen = new Pen(_selected || Focused ? p.Accent : p.Border);
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            if (_selected)
            {
                using var brush = new SolidBrush(p.Accent);
                g.FillRectangle(brush, 0, 0, WindowLayout.Px(this, 3), Height);
            }
            void Line(string text, Font font, Color color, int y, int height) =>
                TextRenderer.DrawText(g, text, font, new Rectangle(pad, y, Math.Max(1, Width - 2 * pad), height), color,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            int third = Height / 3;
            Line(_item.Title, _title, _selected ? p.Accent : p.TextSecondary, 1, third);
            Line(_item.Value, _value, p.TextPrimary, third, third);
            Line(_item.Note, _title, p.TextSecondary, 2 * third - 1, third);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _title.Dispose(); _value.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
