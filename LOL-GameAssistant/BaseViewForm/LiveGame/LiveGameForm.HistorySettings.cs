using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Settings;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LiveGameForm
{
    private LiveHistoryFilter _historyFilter;
    private int _classicVisibleRows = ClassicHistoryRows.Default;

    internal void SetClassicHistoryRows(int rows)
    {
        rows = ClassicHistoryRows.Normalize(rows);
        if (_classicVisibleRows == rows) return;
        _classicVisibleRows = rows;
        // 全景模式下不重绘隐藏的经典卡片，切回时统一应用到既有卡片。
        LayoutPlayerCards();
    }

    internal void SetHistoryFilter(LiveHistoryFilter filter)
    {
        _historyFilter = Enum.IsDefined(filter) ? filter : LiveHistoryFilter.Latest;
        foreach (var card in panelTeam1.Controls.OfType<LivePlayerForm>().Concat(panelTeam2.Controls.OfType<LivePlayerForm>()))
            card.SetHistoryFilter(_historyFilter);
        UpdateTeamOverview();
    }
}
