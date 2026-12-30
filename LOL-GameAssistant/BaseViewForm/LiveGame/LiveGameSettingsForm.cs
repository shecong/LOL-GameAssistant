using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class LiveGameSettingsForm : BorderlessAntdWindow, IThemeAware
{
    internal LiveGameSettingsForm(LiveHistoryFilter initial, Action<LiveHistoryFilter> save,
        int initialRows = ClassicHistoryRows.Default, Action<int>? saveRows = null)
    {
        static string Tr(string text, string english) => UiLanguage.IsEnglish ? english : UiLanguage.T(text);
        Text = Tr("对局设置", "Match settings");
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 400);
        MinimumSize = Size;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(UiMetrics.FontFamily, 10);
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(24, 16, 24, 16),
            ColumnCount = 1,
            RowCount = 7
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 34, 44, 58, 38, 44, 60 }) content.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        void AddHeading(string text) => content.Controls.Add(new AntdUI.Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            Font = new Font(UiMetrics.FontFamily, 11, FontStyle.Bold)
        });
        AntdUI.Select AddChoice(string name, string caption, string[] labels, int index, Action<int> persist)
        {
            AddHeading(caption);
            var choice = new AntdUI.Select
            {
                Name = name, AccessibleName = caption, List = true, DropDownArrow = true,
                Dock = DockStyle.Fill, Radius = 6
            };
            choice.Items.AddRange(labels);
            choice.SelectedIndex = index;
            choice.SelectedIndexChanged += (_, _) =>
            {
                int selected = choice.SelectedIndex;
                if (selected < 0 || selected >= labels.Length || selected == index) return;
                try
                {
                    persist(selected);
                    index = selected;
                }
                catch (Exception error)
                {
                    choice.SelectedIndex = index;
                    RuntimeDiagnostics.WriteException(error);
                    UiMessage.error(this, Tr("设置保存失败", "Could not save settings") + " " + error.Message);
                }
            };
            content.Controls.Add(choice);
            return choice;
        }
        var filter = AddChoice("liveHistoryFilter", Tr("十场战绩筛选", "Match history filter"),
            [Tr("最近十场 · 全部模式", "Last 10 · All modes"), Tr("当前模式 · 最近十场", "Last 10 · Current mode")],
            Enum.IsDefined(initial) ? (int)initial : 0, selected => save((LiveHistoryFilter)selected));
        var note = new AntdUI.Label { Dock = DockStyle.Fill, TextMultiLine = true };
        void UpdateNote() => note.Text = filter.SelectedIndex == 1
            ? Tr("从已获取的战绩中筛选当前模式的最近十场。不足十场时显示实际数量。",
                "Show up to ten recent matches in the current mode from the available history.")
            : Tr("按时间从新到旧显示最近十场，不限制游戏模式。",
                "Show the ten most recent matches across all modes, newest first.");
        filter.SelectedIndexChanged += (_, _) => UpdateNote();
        content.Controls.Add(note);
        var rows = ClassicHistoryRows.Options.ToArray();
        var rowChoice = AddChoice("liveClassicHistoryRows", Tr("经典卡片显示行数", "Visible rows in classic cards"),
            rows.Select(n => Tr($"{n} 条", $"{n} rows")).ToArray(),
            Array.IndexOf(rows, ClassicHistoryRows.Normalize(initialRows)), selected => saveRows?.Invoke(rows[selected]));
        rowChoice.Enabled = saveRows != null;
        content.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Fill, TextMultiLine = true,
            Text = Tr("在卡片内滚动查看更多战绩。行数只改变经典布局的高度，不影响战绩筛选、胜率或评分。",
                "Scroll within a card to see more matches. Row count only changes card height, leaving filters, win rates and ratings unchanged.")
        });
        content.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Fill, Text = Tr("修改后自动保存并立即生效。", "Changes are saved and applied immediately.")
        });
        Controls.Add(content);
        AntdWindowChrome.AddHeader(this);
        UpdateNote();
        UiTheme.Apply(this);
    }

    public void ApplyTheme(ThemePalette palette) => AntdContentTheme.Apply(this, palette);
}
