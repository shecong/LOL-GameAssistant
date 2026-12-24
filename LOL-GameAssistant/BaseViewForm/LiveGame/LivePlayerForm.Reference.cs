using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LivePlayerForm
{
    internal int? PlayerLevel { get; private set; }
    internal int RecentWins { get; private set; }
    internal int RecentSampleSize { get; private set; }

    internal event EventHandler? OverviewChanged;

    private const int HeaderHeight = 66;
    internal const int ClassicHeight = HeaderHeight + LiveHistorySelection.Limit * RecentMatchRow.ClassicRowHeight + 4;
    // 按行取整后再求和，避免 125% 缩放时最后一行被裁切或产生内层滚动条。
    internal static int ClassicHeightFor(Control control) => WindowLayout.Px(control, HeaderHeight) +
        LiveHistorySelection.Limit * WindowLayout.Px(control, RecentMatchRow.ClassicRowHeight) + 2 * WindowLayout.Px(control, 2);

    internal IReadOnlyList<MatchHistoryGame>? RecentEncounterHistory { get; private set; }
    internal bool RecentEncounterUnavailable { get; private set; }

    private readonly AntdUI.Label _kdaLabel = new()
    {
        Name = "lblRecentKda",
        Text = "KDA —",
        AutoSize = false,
        AutoEllipsis = true,
        BackColor = Color.Transparent,
        Font = new Font(UiMetrics.FontFamily, 8F)
    };

    private readonly AntdUI.Label _encounterLabel = new()
    {
        Name = "lblRecentEncounter",
        Visible = false,
        AutoSize = false,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleRight,
        BackColor = Color.Transparent,
        Font = new Font(UiMetrics.FontFamily, 8F)
    };

    internal void SetRecentEncounterHistory(MatchHistoryResponse history)
    {
        RecentEncounterHistory = SelectEncounterHistory(history);
        UpdateLayoutStats();
        RecentEncounterUnavailable = false;
        OverviewChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static IReadOnlyList<MatchHistoryGame> SelectEncounterHistory(MatchHistoryResponse history) =>
        history.Games?.Games.Where(game => game.GameId > 0 && game.IsCompletedGame() && !game.IsCustomGame())
            .DistinctBy(game => game.GameId).OrderByDescending(game => game.GameCreation).Take(50).ToArray() ?? [];

    internal void UpdateRecentEncounter(string? myPuuid, IReadOnlyList<MatchHistoryGame>? ownHistory, bool ownUnavailable = false) =>
        UpdateRecentEncounterWithIds(myPuuid, ownHistory?.Select(game => game.GameId).ToHashSet(), ownUnavailable);

    internal void UpdateRecentEncounterWithIds(string? myPuuid, HashSet<long>? ownIds, bool ownUnavailable)
    {
        if (_isBot || _playerPuuid == myPuuid) { _encounterLabel.Visible = false; return; }
        var shared = ownIds == null ? [] : RecentEncounterHistory?.Where(game => ownIds.Contains(game.GameId)).ToArray() ?? [];
        bool historyLoading = RecentEncounterHistory == null && !RecentEncounterUnavailable;
        _encounterLabel.Text = string.IsNullOrWhiteSpace(myPuuid) ? "遇见检测待确认身份"
            : historyLoading ? "战绩加载后检测"
            : ownIds == null ? ownUnavailable ? "本人战绩暂不可用" : "等待读取本人战绩"
            : RecentEncounterHistory == null ? RecentEncounterUnavailable ? "玩家战绩暂不可用" : "等待读取玩家战绩"
            : shared.Length > 0 ? $"近期遇到 {shared.Length} 次" : "近期未遇到";
        _encounterLabel.Visible = shared.Length > 0;
        _encounterLabel.ForeColor = shared.Length > 0 ? UiTheme.Palette.Accent : UiTheme.Palette.TextSecondary;
        _performanceTip.SetToolTip(_encounterLabel,
            "比对你和该玩家各自最近50场非自定义有效对局，不限日期；仅统计相同对局 ID。" +
            (!historyLoading && (ownIds == null ? ownUnavailable : RecentEncounterUnavailable) ? "战绩暂不可用时，可点击上方“获取数据”重试。" :
            shared.Length > 0 ? $"最近一次：{DateTimeOffset.FromUnixTimeMilliseconds(shared.Max(game => game.GameCreation)).ToLocalTime():MM-dd HH:mm}" : "未遇到仅代表此统计范围内无共同记录。"));
    }

    internal void ShowRecentAssessment(RecentModePerformanceAssessment assessment)
    {
        string rate = assessment.HasWinRate ? $" · 胜率 {assessment.WinRate:0}%" : "";
        _kdaLabel.Text = assessment.SampleSize > 0
            ? $"KDA {assessment.Kda:F2} · {assessment.SampleSize}场{rate}{(assessment.UsesAllModes ? " · 各模式" : "")}" : $"KDA — · {assessment.NoKdaSampleReason ?? "无有效KDA样本"}";
        _kdaLabel.ForeColor = UiTheme.Palette.TextPrimary;
        _performanceTip.SetToolTip(_kdaLabel, $"{_historySnapshot?.ScopeText}\n{assessment.Detail}");
    }

    private bool UseLoadedAssessmentOnFailure(string reason)
    {
        if (_cachedAssessment is not { SampleSize: > 0 } assessment) return false;
        lblSummary.Text = RecentPerformanceLabelFormatter.GetText(assessment);
        ShowRecentAssessment(assessment);
        string detail = $"{reason}。当前评分保留已获取摘要的计算结果。{assessment.Detail}";
        _performanceTip.SetToolTip(lblSummary, detail);
        _performanceTip.SetToolTip(_kdaLabel, detail);
        PublishRecentPerformance(assessment);
        return true;
    }

    private void ConfigureClassicCard()
    {
        headerPanel.Height = WindowLayout.Px(this, HeaderHeight);
        _rankLabel.AutoEllipsis = true;
        headerPanel.Controls.Add(_kdaLabel);
        headerPanel.Controls.Add(_encounterLabel);
        lblSummary.AutoEllipsis = true;
        lblSummary.Font = new Font(UiMetrics.FontFamily, 8F);
        panelMatches.BringToFront();
        void FitClassicCard()
        {
            Padding = new Padding(WindowLayout.Px(this, 2));
            headerPanel.Height = WindowLayout.Px(this, HeaderHeight);
            Height = ClassicHeightFor(this);
            LayoutReferenceHeader();
            ResizeMatchRows();
        }
        HandleCreated += (_, _) => FitClassicCard();
        DpiChangedAfterParent += (_, _) => FitClassicCard();
    }

    private void LayoutReferenceHeader()
    {
        int Px(int value) => WindowLayout.Px(headerPanel, value);
        int right = Math.Max(Px(220), headerPanel.ClientSize.Width - Px(8));
        bool champion = _championId > 0;
        picProfile.SetBounds(Px(8), Px(6), Px(32), Px(32));
        picCurrent.SetBounds(Px(44), Px(4), Px(36), Px(36));
        int left = Px(champion ? 86 : 48);
        int rankWidth = string.IsNullOrWhiteSpace(_rankLabel.Text) ? 0 :
            Math.Min(TextRenderer.MeasureText(_rankLabel.Text, _rankLabel.Font).Width + Px(8),
                Math.Max(0, right - left - Px(130)));
        lblSummary.SetBounds(right - Px(58), Px(2), Px(58), Px(21));
        _rankLabel.SetBounds(right - Px(62) - rankWidth, Px(2), rankWidth, Px(21));
        lblName.SetBounds(left, Px(2), Math.Max(1, _rankLabel.Left - left - Px(4)), Px(21));

        int groupWidth = Px(LayoutGroup.Length == 0 ? 0 : LayoutGroup.Length > 3 ? 68 : 44);
        lblPremadeTag.SetBounds(right - groupWidth, Px(24), groupWidth, Px(19));
        int available = right - groupWidth - left;
        int championWidth = champion ? Math.Clamp(available - Px(104), 0, Px(116)) : 0;
        // 窄卡片保留英雄图标，不挤掉玩家编号或开黑标签。
        if (championWidth < Px(86)) championWidth = 0;
        lblChampionNow.Visible = championWidth > 0;
        lblChampionNow.SetBounds(left + available - championWidth, Px(24), championWidth, Px(19));
        lblSub.SetBounds(left, Px(24), Math.Max(1, available - championWidth - Px(3)), Px(19));
        _kdaLabel.SetBounds(Px(8), Px(44), right - Px(94), Px(20));
        _encounterLabel.SetBounds(right - Px(84), Px(44), Px(84), Px(20));
    }
}
