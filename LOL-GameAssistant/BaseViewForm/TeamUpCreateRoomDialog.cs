using LOL_GameAssistant.Application.TeamUp;
using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>人才市场创建房间弹窗：房间名、模式、段位区间。</summary>
internal sealed class TeamUpCreateRoomDialog : BorderlessAntdWindow, IThemeAware
{
    private static readonly int[] TierOrder = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 100];

    private readonly AntdUI.PageHeader _header = new()
    {
        Dock = DockStyle.Top,
        Height = 42,
        ShowButton = true,
        MinimizeBox = false,
        MaximizeBox = false,
        UseSystemStyleColor = false,
        UseForeColorDrawIcons = true,
    };
    private readonly AntdUI.Input _name = new()
    {
        Name = "teamUpCreateRoomName",
        Dock = DockStyle.Fill,
        MaxLength = 30,
        PlaceholderText = "输入房间名称，例如：快乐双排来队友",
    };
    private readonly AntdUI.Select _mode = new()
    {
        Name = "teamUpCreateMode",
        Dock = DockStyle.Fill,
        List = true,
        DropDownArrow = true,
    };
    private readonly AntdUI.Select _minRank = new()
    {
        Name = "teamUpCreateMinRank",
        Dock = DockStyle.Fill,
        List = true,
        DropDownArrow = true,
    };
    private readonly AntdUI.Select _maxRank = new()
    {
        Name = "teamUpCreateMaxRank",
        Dock = DockStyle.Fill,
        List = true,
        DropDownArrow = true,
    };
    private readonly AntdUI.Label _error = new()
    {
        Name = "teamUpCreateError",
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
    };
    private readonly AntdUI.Button _confirm = new()
    {
        Name = "teamUpCreateConfirm",
        Text = "创建房间",
        Width = 120,
        Height = 40,
        Type = AntdUI.TTypeMini.Primary,
    };
    private readonly AntdUI.Button _cancel = new()
    {
        Name = "teamUpCreateCancel",
        Text = "取消",
        Width = 90,
        Height = 40,
    };
    private readonly KeyValuePair<int, string>[] _modes = TeamUpMode.All.ToArray();
    private readonly List<(string Text, int Value)> _ranks = BuildRankChoices();

    public TeamUpCreateRoomDialog()
    {
        Text = "创建房间";
        ClientSize = new Size(560, 420);
        MinimumSize = new Size(500, 390);
        StartPosition = FormStartPosition.CenterParent;
        WindowLayout.ConfigureDpi(this);
        AntdWindowChrome.Configure(this);
        Font = new Font(UiMetrics.FontFamily, 10);
        _header.Text = Text;

        foreach (KeyValuePair<int, string> mode in _modes) _mode.Items.Add(mode.Value);
        int defaultMode = Array.FindIndex(_modes, mode => mode.Key == 430);
        _mode.SelectedIndex = defaultMode >= 0 ? defaultMode : 0;

        foreach ((string text, _) in _ranks)
        {
            _minRank.Items.Add(text);
            _maxRank.Items.Add(text);
        }
        _minRank.SelectedIndex = 0;
        int maxIndex = _ranks.FindIndex(rank => rank.Value == TeamUpRank.Encode(100, 0));
        _maxRank.SelectedIndex = maxIndex >= 0 ? maxIndex : _ranks.Count - 1;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 6,
            Padding = new Padding(18, 10, 18, 12),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        AddRow(layout, 0, "房间名称", _name);
        AddRow(layout, 1, "游戏模式", _mode);
        AddRow(layout, 2, "最低段位", _minRank);
        AddRow(layout, 3, "最高段位", _maxRank);
        layout.Controls.Add(_error, 0, 4);
        layout.SetColumnSpan(_error, 2);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
        };
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_confirm);
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        Controls.Add(_header);

        _confirm.Click += (_, _) => Submit();
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _name.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Submit(); } };
        CancelButton = _cancel;
        Shown += (_, _) => _name.Focus();
        UiTheme.Apply(this);
    }

    public TeamUpCreateRoomRequest? SelectedRequest { get; private set; }

    private static void AddRow(TableLayoutPanel layout, int row, string title, Control control)
    {
        var label = new AntdUI.Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(control, 1, row);
    }

    private static List<(string Text, int Value)> BuildRankChoices()
    {
        var list = new List<(string Text, int Value)> { ("不限", 0) };
        foreach (int tier in TierOrder)
        {
            if (tier == 100)
            {
                list.Add(("最强王者", TeamUpRank.Encode(100, 0)));
                continue;
            }
            for (int queue = 0; queue < 4; queue++)
                list.Add((TeamUpRank.Text(tier, queue), TeamUpRank.Encode(tier, queue)));
        }
        return list;
    }

    private void Submit()
    {
        string roomName = _name.Text.Trim();
        if (roomName.Length == 0)
        {
            _error.Text = "请输入房间名称";
            _name.Focus();
            return;
        }
        if (_mode.SelectedIndex < 0 || _mode.SelectedIndex >= _modes.Length ||
            _minRank.SelectedIndex < 0 || _minRank.SelectedIndex >= _ranks.Count ||
            _maxRank.SelectedIndex < 0 || _maxRank.SelectedIndex >= _ranks.Count)
        {
            _error.Text = "请选择游戏模式和段位范围";
            return;
        }
        int min = _ranks[_minRank.SelectedIndex].Value;
        int max = _ranks[_maxRank.SelectedIndex].Value;
        if (min != 0 && max != 0 && RankOrder(min) > RankOrder(max))
        {
            _error.Text = "最低段位不能高于最高段位";
            return;
        }
        SelectedRequest = new TeamUpCreateRoomRequest(
            roomName, _modes[_mode.SelectedIndex].Key, min, max);
        DialogResult = DialogResult.OK;
        Close();
    }

    private static int RankOrder(int value)
    {
        (int tier, int queue) = TeamUpRank.Decode(value);
        return Array.IndexOf(TierOrder, tier) * 4 + Math.Clamp(queue, 0, 3);
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        _header.BackColor = palette.Surface;
        _header.ForeColor = palette.TextPrimary;
        AntdUI.TAMode mode = palette.IsDark ? AntdUI.TAMode.Dark : AntdUI.TAMode.Light;
        _header.ColorScheme = _name.ColorScheme = _mode.ColorScheme =
            _minRank.ColorScheme = _maxRank.ColorScheme =
            _confirm.ColorScheme = _cancel.ColorScheme = mode;
        _mode.BackColor = _minRank.BackColor = _maxRank.BackColor = palette.SurfaceRaised;
        _mode.ForeColor = _minRank.ForeColor = _maxRank.ForeColor = palette.TextPrimary;
        _error.ForeColor = palette.IsDark ? Color.LightCoral : Color.Firebrick;
        AntdContentTheme.Apply(this, palette);
        _header.ColorScheme = _confirm.ColorScheme = _cancel.ColorScheme = mode;
    }
}
