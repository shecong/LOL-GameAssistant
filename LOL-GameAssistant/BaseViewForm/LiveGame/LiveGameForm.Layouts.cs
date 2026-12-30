using LOL_GameAssistant.Domain.Settings;
using Panel = AntdUI.Panel;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LiveGameForm
{
    private readonly AntdUI.Button _backToTop = new() { Text = "回到顶部", Dock = DockStyle.Right, Width = 80 };
    private readonly AntdUI.Label _teamRates = new()
    {
        Name = "panoramaTeamRates", Dock = DockStyle.Right, Width = 392, Visible = false,
        TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true
    };

    private static string PanoramaTeam(string team, LivePlayerForm[] players)
    {
        double? rate = players.Average(p => p.LayoutRate);
        double? kda = players.Average(p => p.LayoutKdaValue);
        return rate == null ? $"{team} —" : $"{team} {rate:0}%  KDA {kda:F2}";
    }

    private LiveGameWorkspace? _layoutWorkspace;
    private TableLayoutPanel? _classicLayout;
    private string _blueRate = "", _redRate = "";
    public LiveGameLayout DisplayLayout { get; private set; } = LiveGameLayout.Classic;

    public void SetDisplayLayout(LiveGameLayout layout)
    {
        if (!Enum.IsDefined(layout)) layout = LiveGameLayout.PanoramicCards;
        if (DisplayLayout == layout && (layout == LiveGameLayout.Classic || _layoutWorkspace != null)) return;
        DisplayLayout = layout;
        _teamRates.Visible = false;
        _backToTop.Visible = layout == LiveGameLayout.Classic;
        if (layout != LiveGameLayout.Classic && _layoutWorkspace == null)
        {
            // A single cell host prevents TableLayoutPanel from moving controls out of occupied cells.
            var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Name = "liveLayoutHost" };
            var classic = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            _classicLayout = classic;
            classic.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            classic.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            classic.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rootGrid.Controls.Remove(column1);
            rootGrid.Controls.Remove(column2);
            classic.Controls.Add(column1, 0, 0);
            classic.Controls.Add(column2, 1, 0);
            host.Controls.Add(classic);
            rootGrid.Controls.Add(host, 0, 1);
            rootGrid.SetColumnSpan(host, 2);
            _layoutWorkspace = new LiveGameWorkspace(ownerBatchesUpdates: true) { Dock = DockStyle.Fill, Margin = new Padding(3), Name = "liveGameWorkspace" };
            host.Controls.Add(_layoutWorkspace);
        }
        column1.Visible = column2.Visible = layout == LiveGameLayout.Classic;
        if (_classicLayout != null) _classicLayout.Visible = layout == LiveGameLayout.Classic;
        if (_layoutWorkspace != null)
        {
            _layoutWorkspace.Visible = layout != LiveGameLayout.Classic;
            if (layout != LiveGameLayout.Classic)
            {
                _layoutWorkspace.SetLayout(layout);
                SyncDisplayLayout();
                _layoutWorkspace.BringToFront();
            }
        }
        LayoutPlayerCards();
    }

    private void SyncDisplayLayout(HashSet<LivePlayerForm>? dirty = null)
    {
        if (_layoutWorkspace == null || DisplayLayout == LiveGameLayout.Classic) return;
        var blue = panelTeam1.Controls.OfType<LivePlayerForm>().ToArray();
        var red = panelTeam2.Controls.OfType<LivePlayerForm>().ToArray();
        string? self = _encounterSelfPuuid ?? _myPuuid;
        _layoutWorkspace.SetPlayers(blue, red, self, dirty, _sidesKnown);
        bool onBlue = !string.IsNullOrWhiteSpace(self) && blue.Any(p => p.Puuid == self);
        bool onRed = !string.IsNullOrWhiteSpace(self) && red.Any(p => p.Puuid == self);
        bool en = Helper.UiLanguage.IsEnglish;
        string top = !_sidesKnown ? (en ? "Ally" : "我方") : onBlue ? (en ? "B·Me" : "蓝·我") : (en ? "B" : "蓝");
        string bottom = !_sidesKnown ? (en ? "Foe" : "敌方") : onRed ? (en ? "R·Me" : "红·我") : (en ? "R" : "红");
        _blueRate = PanoramaTeam(top, blue);
        _redRate = PanoramaTeam(bottom, red);
        string pending = _sidesKnown ? "" : en ? "Team colors pending\n" : Helper.UiLanguage.T("阵营颜色待确认") + "\n";
        _teamQueueTip.SetToolTip(_teamRates, pending + (en ? "Recent averages, not match predictions" : Helper.UiLanguage.T("近期表现均值，不代表本局获胜概率")) +
            $"\n{_blueRate} ({blue.Count(p => p.LayoutRate.HasValue)}/{blue.Length})\n{_redRate} ({red.Count(p => p.LayoutRate.HasValue)}/{red.Length})");
        UpdateTeamRatesText();
        _teamRates.Visible = blue.Length + red.Length > 0;
    }

    private void UpdateTeamRatesText()
    {
        string text = _teamRates.TextMultiLine ? $"{_blueRate}\n{_redRate}" : $"{_blueRate}  |  {_redRate}";
        // 窄窗先省略指标名，保留两队数值。悬停说明仍使用完整文本。
        if (TextRenderer.MeasureText(text, _teamRates.Font).Width > _teamRates.Width)
            text = text.Replace("  KDA ", " · ");
        if (_teamRates.Text != text) _teamRates.Text = text;
    }
}
