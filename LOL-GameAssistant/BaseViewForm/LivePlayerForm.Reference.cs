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
        headerPanel.Height = HeaderHeight;
        headerPanel.Controls.Add(_kdaLabel);
        headerPanel.Controls.Add(_encounterLabel);
        lblSummary.AutoEllipsis = true;
        lblSummary.Font = new Font(UiMetrics.FontFamily, 8F);
        panelMatches.BringToFront();
    }

    private void LayoutReferenceHeader()
    {
        int right = Math.Max(220, headerPanel.ClientSize.Width - 8);
        bool champion = _championId > 0;
        picProfile.SetBounds(8, 6, 32, 32);
        picCurrent.SetBounds(44, 4, 36, 36);
        int left = champion ? 86 : 48;
        int rankWidth = string.IsNullOrWhiteSpace(_rankLabel.Text) ? 0 :
            TextRenderer.MeasureText(_rankLabel.Text, _rankLabel.Font).Width + 8;
        lblSummary.SetBounds(right - 58, 2, 58, 21);
        _rankLabel.SetBounds(right - 62 - rankWidth, 2, rankWidth, 21);
        lblName.SetBounds(left, 2, Math.Max(1, _rankLabel.Left - left - 4), 21);

        int groupWidth = LayoutGroup.Length == 0 ? 0 : LayoutGroup.Length > 3 ? 68 : 44;
        lblPremadeTag.SetBounds(right - groupWidth, 24, groupWidth, 19);
        int available = right - groupWidth - left;
        int championWidth = champion ? Math.Clamp(available - 104, 0, 116) : 0;
        // 窄卡片保留英雄图标，不挤掉玩家编号或开黑标签。
        if (championWidth < 86) championWidth = 0;
        lblChampionNow.Visible = championWidth > 0;
        lblChampionNow.SetBounds(left + available - championWidth, 24, championWidth, 19);
        lblSub.SetBounds(left, 24, Math.Max(1, available - championWidth - 3), 19);
        _kdaLabel.SetBounds(8, 44, right - 94, 20);
        _encounterLabel.SetBounds(right - 84, 44, 84, 20);
    }
}
