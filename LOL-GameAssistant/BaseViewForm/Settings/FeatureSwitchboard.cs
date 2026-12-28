using LOL_GameAssistant.Helper;
using Label = AntdUI.Label;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class FeatureSwitchboard : UserControl, IThemeAware
{
    internal sealed record Entry(string Id, string Title, string Description, Func<bool>? Read, Action<bool>? Write,
        Func<bool>? Available = null, Action? Open = null, Func<bool, Task>? WriteAsync = null,
        Func<bool>? Prerequisite = null, string? DependencyHint = null)
    {
        internal bool CanWrite => Write != null || WriteAsync != null;
        internal bool IsActive => Prerequisite?.Invoke() != false && Read?.Invoke() == true;
        internal bool CanSet(bool value) =>
            Available?.Invoke() != false && (!value || Prerequisite?.Invoke() != false);
        internal Task SetAsync(bool value)
        {
            if (WriteAsync is { } update) return update(value);
            Write?.Invoke(value);
            return Task.CompletedTask;
        }
    }
    internal sealed record Group(string Title, Entry[] Entries);
    private sealed record Row(Entry Entry, TableLayoutPanel Surface, Label Title, Label Detail, Control Action);
    private sealed record Card(Group Group, AntdUI.Panel Surface, Label Heading, Panel Accent, Row[] Rows);

    private sealed class CardViewport : Panel
    {
        internal bool DeferFocusScroll;

        protected override Point ScrollToControl(Control activeControl) =>
            DeferFocusScroll ? DisplayRectangle.Location : base.ScrollToControl(activeControl);
    }

    private readonly Label _title = new() { Dock = DockStyle.Top, Font = new Font(UiMetrics.FontFamily, 18, FontStyle.Bold) };
    private readonly Label _subtitle = new() { Dock = DockStyle.Top };
    private readonly AntdUI.Input _query = new() { Name = "featureSearch", Dock = DockStyle.Fill, AllowClear = true };
    private readonly AntdUI.Select _filter = new() { Name = "featureStatusFilter", Dock = DockStyle.Fill, List = true, DropDownArrow = true };
    private readonly FlowLayoutPanel _bulkBar = new() { Dock = DockStyle.Top, WrapContents = false };
    private readonly AntdUI.Button _enableAll = new() { Name = "featureEnableAll", Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _disableAll = new() { Name = "featureDisableAll", BorderWidth = 1 };
    private readonly Label _result = new() { Dock = DockStyle.Top, AutoEllipsis = true, Visible = false };
    private readonly TableLayoutPanel _toolbar = new() { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1 };
    private readonly CardViewport _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, Name = "featureCards" };
    private readonly Label _empty = new() { AutoSize = false, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Card[] _cards;
    private readonly Func<bool> _canApplyAll;
    private bool _refreshing;
    private bool _arranging;
    private bool _busy;
    private AntdUI.Switch? _pendingToggle;
    private bool _pendingValue;
    internal bool IsApplyingAll { get; private set; }

    internal sealed record BulkResult(int Changed, int Skipped, string[] Failed);

    public FeatureSwitchboard(Group[] groups, Func<bool>? canApplyAll = null)
    {
        _canApplyAll = canApplyAll ?? (() => true);
        Name = "generalSettingsDashboard";
        Font = new Font(UiMetrics.FontFamily, 10);
        Padding = new Padding(16, 10, 16, 12);
        _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146));
        _toolbar.MaximumSize = new Size(600, 0);
        _query.Margin = new Padding(0, 0, 8, 0);
        _filter.Margin = Padding.Empty;
        _toolbar.Controls.Add(_query, 0, 0);
        _toolbar.Controls.Add(_filter, 1, 0);
        Controls.Add(_scroll);
        Controls.Add(_result);
        _bulkBar.Controls.AddRange([_enableAll, _disableAll]);
        Controls.Add(_bulkBar);
        Controls.Add(_toolbar);
        Controls.Add(_subtitle);
        Controls.Add(_title);
        _scroll.Controls.Add(_empty);
        _cards = groups.Select(CreateCard).ToArray();
        _enableAll.Click += async (_, _) => await ConfirmAllAsync(true);
        _disableAll.Click += async (_, _) => await ConfirmAllAsync(false);
        _query.TextChanged += (_, _) => Arrange(resetScroll: true);
        _filter.SelectedIndexChanged += (_, _) => Arrange(resetScroll: true);
        _scroll.SizeChanged += (_, _) => Arrange();
        VisibleChanged += (_, _) => { if (Visible) RefreshState(); };
        DpiChangedAfterParent += (_, _) => { SizeHeader(); Arrange(); };
        SizeHeader();
        ApplyLanguage();
    }

    private int Px(int value) => (value * DeviceDpi + 48) / 96;

    private void SizeHeader()
    {
        _title.Height = Px(38);
        _subtitle.Height = Px(32);
        _toolbar.Height = Px(40);
        _bulkBar.Height = Px(42);
        _result.Height = Px(26);
        _enableAll.Size = _disableAll.Size = new Size(Px(112), Px(38));
        _enableAll.Margin = _disableAll.Margin = new Padding(0, 0, Px(6), 0);
        _toolbar.ColumnStyles[1].Width = Px(146);
        _toolbar.MaximumSize = new Size(Px(600), 0);
        _empty.Height = Px(68);
    }

    private Card CreateCard(Group group)
    {
        var card = new AntdUI.Panel { Radius = 12, BorderWidth = 1, TabStop = false };
        var heading = new Label { Font = new Font(UiMetrics.FontFamily, 12, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
        var accent = new Panel();
        var rows = group.Entries.Select(CreateRow).ToArray();
        card.Controls.AddRange([heading, accent, .. rows.Select(row => row.Surface)]);
        _scroll.Controls.Add(card);
        return new(group, card, heading, accent, rows);
    }

    private Row CreateRow(Entry entry)
    {
        var title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft, Margin = Padding.Empty };
        var detail = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft, TextMultiLine = true, ForeColor = Color.DimGray, Margin = Padding.Empty };
        var surface = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        surface.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        surface.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        surface.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        surface.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        surface.Controls.Add(title, 0, 0);
        surface.Controls.Add(detail, 0, 1);

        Control action;
        if (entry.Read != null)
        {
            var toggle = new AntdUI.Switch
            {
                Name = "feature_" + entry.Id,
                Enabled = entry.CanWrite,
                TabStop = entry.CanWrite,
                Anchor = AnchorStyles.None
            };
            if (entry.CanWrite) toggle.CheckedChanged += async (_, _) =>
            {
                if (_refreshing || !toggle.Enabled) return;
                if (_busy)
                {
                    _refreshing = true;
                    try { toggle.Checked = _pendingToggle == toggle ? _pendingValue : entry.IsActive; }
                    finally { _refreshing = false; }
                    return;
                }
                _pendingToggle = toggle;
                _pendingValue = toggle.Checked;
                _busy = true;
                RefreshAvailability();
                try { await entry.SetAsync(_pendingValue); }
                catch (Exception error)
                {
                    RuntimeDiagnostics.WriteException(error);
                    if (FindForm() is { } owner) UiMessage.error(owner, UiLanguage.T("保存开关失败") + " · " + error.Message);
                }
                finally { _pendingToggle = null; _busy = false; RefreshState(); }
            };
            action = toggle;
        }
        else
        {
            var button = new AntdUI.Button { Name = "feature_" + entry.Id, Anchor = AnchorStyles.None, BorderWidth = 1 };
            button.Click += (_, _) => entry.Open?.Invoke();
            action = button;
        }

        surface.Controls.Add(action, 1, 0);
        surface.SetRowSpan(action, 2);
        return new(entry, surface, title, detail, action);
    }

    internal void ApplyLanguage()
    {
        _title.Text = UiLanguage.T("通用管理");
        _enableAll.Text = UiLanguage.T("全部开启");
        _disableAll.Text = UiLanguage.T("全部关闭");
        _subtitle.Text = UiLanguage.T("集中查看和管理功能开关。需要额外配置的项目可前往原页面。");
        _query.PlaceholderText = UiLanguage.T("搜索功能、说明或分类");
        _query.AccessibleName = _query.PlaceholderText;
        _filter.AccessibleName = UiLanguage.T("按开关状态筛选");
        _empty.Text = UiLanguage.T("没有符合条件的功能，请更换关键词或筛选条件。");
        int previous = Math.Max(0, _filter.SelectedIndex);
        _filter.Items.Clear();
        _filter.Items.AddRange(new object[] { UiLanguage.T("全部"), UiLanguage.T("已开启"), UiLanguage.T("已关闭") });
        _filter.SelectedIndex = previous;
        foreach (var card in _cards)
        {
            card.Heading.Text = UiLanguage.T(card.Group.Title);
            foreach (var row in card.Rows)
            {
                row.Title.Text = UiLanguage.T(row.Entry.Title);
                row.Detail.Text = UiLanguage.T(row.Entry.Description);
                if (row.Entry.DependencyHint is { } hint)
                    row.Detail.Text += " · " + UiLanguage.T(hint);
                if (row.Action is AntdUI.Switch && !row.Entry.CanWrite)
                    row.Detail.Text += " · " + UiLanguage.T("基础功能，始终开启");
                row.Action.AccessibleName = row.Title.Text;
                row.Action.AccessibleDescription = row.Detail.Text;
                if (row.Action is AntdUI.Button button) button.Text = UiLanguage.T("前往设置");
                if (row.Action is AntdUI.Switch toggle)
                {
                    toggle.CheckedText = UiLanguage.T("开");
                    toggle.UnCheckedText = UiLanguage.T("关");
                }
            }
        }
        Arrange();
    }

    internal void RefreshState()
    {
        if (_refreshing || IsDisposed) return;
        _refreshing = true;
        _scroll.DeferFocusScroll = true;
        try
        {
            RefreshAvailability();
            foreach (var row in _cards.SelectMany(card => card.Rows))
                if (row.Action is AntdUI.Switch toggle) toggle.Checked = row.Entry.IsActive;
            // Changing a checked value only affects layout when filtering by status.
            if (_filter.SelectedIndex is 1 or 2) Arrange();
        }
        finally { _scroll.DeferFocusScroll = false; _refreshing = false; }
    }

    private void RefreshAvailability()
    {
        if (IsDisposed) return;
        // Disabling the focused control makes WinForms focus (and scroll to) the next tab stop.
        bool canApply = _canApplyAll();
        _enableAll.Enabled = canApply && (!_busy || _enableAll.Focused);
        _disableAll.Enabled = canApply && (!_busy || _disableAll.Focused);
        foreach (var row in _cards.SelectMany(card => card.Rows))
            row.Action.Enabled = (row.Entry.CanWrite || row.Entry.Open != null)
                && (!_busy || row.Action == _pendingToggle)
                && row.Entry.CanSet(true);
    }

    private async Task ConfirmAllAsync(bool enabled)
    {
        if (_busy || !_canApplyAll() || FindForm() is not { } owner) return;
        string title = enabled ? "全部开启" : "全部关闭";
        string prompt = enabled
            ? "开启所有可用开关，不受筛选影响。将使用高性能模式和综合评分，还可能启用对局自动化、喊话、换肤或恢复联网权限。是否继续？"
            : "关闭所有可用开关，不受筛选影响。将切换到节能模式和传统 KDA 评分，并关闭可选模块的联网权限。基础功能会保留。是否继续？";
        if (MessageBox.Show(owner, UiLanguage.T(prompt), UiLanguage.T(title),
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        var result = await ApplyAllAsync(enabled);
        if (IsDisposed || owner.IsDisposed) return;
        string summary = string.Format(UiLanguage.T("已修改 {0} 项，跳过 {1} 项，失败 {2} 项。"),
            result.Changed, result.Skipped, result.Failed.Length);
        _result.Text = summary;
        _result.Visible = true;
        if (result.Failed.Length > 0)
            MessageBox.Show(owner, summary + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, result.Failed),
                UiLanguage.T(title), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    internal async Task<BulkResult> ApplyAllAsync(bool enabled)
    {
        if (_busy || IsDisposed || !_canApplyAll()) return new(0, 0, []);
        _busy = IsApplyingAll = true;
        int changed = 0, skipped = 0;
        var failed = new List<string>();
        try
        {
            RefreshAvailability();
            foreach (var entry in _cards.SelectMany(card => card.Group.Entries))
            {
                if (IsDisposed) break;
                if (!entry.CanWrite) continue;
                try
                {
                    // Disabling also clears saved options whose parent has already been turned off.
                    if (!entry.CanSet(enabled)) { skipped++; continue; }
                    if (entry.Read?.Invoke() == enabled) continue;
                    await entry.SetAsync(enabled);
                    if (entry.Read?.Invoke() == enabled) changed++;
                    else failed.Add(UiLanguage.T(entry.Title));
                }
                catch (Exception error)
                {
                    RuntimeDiagnostics.WriteException(error);
                    failed.Add(UiLanguage.T(entry.Title) + " · " + error.Message);
                }
            }
        }
        finally
        {
            _busy = IsApplyingAll = false;
            RefreshState();
        }
        return new(changed, skipped, failed.ToArray());
    }

    private void Arrange(bool resetScroll = false)
    {
        if (_arranging || _cards is null || _scroll.ClientSize.Width <= 0) return;
        _arranging = true;
        int oldY = resetScroll ? 0 : -_scroll.AutoScrollPosition.Y;
        bool deferred = _scroll.DeferFocusScroll;
        _scroll.DeferFocusScroll = true;
        _scroll.SuspendLayout();
        try
        {
            int width = Math.Max(Px(180), _scroll.Width - SystemInformation.VerticalScrollBarWidth - Px(4));
            int columns = width >= Px(780) ? 2 : 1;
            int gap = Px(14), padding = Px(12);
            int cardWidth = (width - (columns - 1) * gap) / columns;
            int[] bottoms = Enumerable.Repeat(Px(12), columns).ToArray();
            string query = _query.Text?.Trim() ?? "";
            bool found = false;
            foreach (var card in _cards)
            {
                var rows = card.Rows.Where(row =>
                    (query.Length == 0 || Contains(row.Title.Text) || Contains(row.Detail.Text)
                        || Contains(card.Group.Title) || Contains(card.Heading.Text)) &&
                    (_filter.SelectedIndex is not (1 or 2) ||
                        row.Action is AntdUI.Switch toggle && toggle.Checked == (_filter.SelectedIndex == 1))).ToHashSet();
                card.Surface.Visible = rows.Count > 0;
                if (rows.Count == 0) continue;
                found = true;
                int column = Array.IndexOf(bottoms, bottoms.Min());
                int rowWidth = cardWidth - padding * 2;
                card.Surface.SuspendLayout();
                try
                {
                    card.Heading.SetBounds(Px(23), Px(7), cardWidth - Px(35), Px(32));
                    card.Accent.SetBounds(padding, Px(13), Px(4), Px(20));
                    int y = Px(40);
                    foreach (var row in card.Rows)
                    {
                        row.Surface.Visible = rows.Contains(row);
                        if (!rows.Contains(row)) continue;
                        row.Action.Size = new Size(Px(row.Action is AntdUI.Switch ? 58 : 90), Px(32));
                        row.Action.Margin = new Padding(Px(10), 0, 0, 0);
                        int textWidth = Math.Max(Px(70), rowWidth - row.Action.Width - Px(10));
                        int titleHeight = TextRenderer.MeasureText(row.Title.Text, Font, new Size(textWidth, int.MaxValue),
                            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Px(4);
                        int detailHeight = TextRenderer.MeasureText(row.Detail.Text, Font, new Size(textWidth, int.MaxValue),
                            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Px(6);
                        row.Surface.RowStyles[0].Height = titleHeight;
                        int height = Math.Max(Px(44), titleHeight + detailHeight);
                        row.Surface.SetBounds(padding, y, rowWidth, height);
                        y += height;
                    }
                    card.Surface.SetBounds(column * (cardWidth + gap),
                        bottoms[column] + _scroll.AutoScrollPosition.Y, cardWidth, y + Px(5));
                }
                finally { card.Surface.ResumeLayout(true); }
                bottoms[column] += card.Surface.Height + gap;
            }
            _empty.Visible = !found;
            _scroll.AutoScrollMinSize = new Size(0, found ? bottoms.Max() : 0);
            bool Contains(string? value) => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        }
        finally
        {
            _scroll.ResumeLayout(true);
            _scroll.AutoScrollPosition = new Point(0, oldY);
            _scroll.DeferFocusScroll = deferred;
            _arranging = false;
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = _scroll.BackColor = _toolbar.BackColor =
            _bulkBar.BackColor = _result.BackColor =
            _title.BackColor = _subtitle.BackColor = _empty.BackColor = palette.Surface;
        _title.ForeColor = palette.TextPrimary;
        _subtitle.ForeColor = _empty.ForeColor = _result.ForeColor = palette.TextSecondary;
        foreach (var card in _cards)
        {
            card.Surface.BorderColor = palette.Border;
            card.Surface.Back = palette.SurfaceRaised;
            card.Surface.BackColor = card.Heading.BackColor = palette.SurfaceRaised;
            card.Heading.ForeColor = palette.TextPrimary;
            card.Accent.BackColor = palette.Accent;
            foreach (var row in card.Rows)
            {
                row.Surface.BackColor = row.Title.BackColor = row.Detail.BackColor = row.Action.BackColor = palette.SurfaceRaised;
                row.Title.ForeColor = palette.TextPrimary;
                row.Detail.ForeColor = palette.TextSecondary;
            }
        }
    }
}
