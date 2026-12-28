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

    private readonly AntdUI.Label _ratingScoreLabel = new()
    {
        Name = "lblRatingScore",
        Text = "",
        AutoSize = false,
        TextAlign = ContentAlignment.MiddleRight,
        BackColor = Color.Transparent,
        Font = new Font(UiMetrics.FontFamily, 8.5F, FontStyle.Bold)
    };

    private string _kdaText = "KDA —";
    private string? _ratingNotice;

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
        if (_isBot || _playerPuuid == myPuuid) { SetEncounterVisible(false); return; }
        var shared = ownIds == null ? [] : RecentEncounterHistory?.Where(game => ownIds.Contains(game.GameId)).ToArray() ?? [];
        bool historyLoading = RecentEncounterHistory == null && !RecentEncounterUnavailable;
        _encounterLabel.Text = string.IsNullOrWhiteSpace(myPuuid) ? "遇见检测待确认身份"
            : historyLoading ? "战绩加载后检测"
            : ownIds == null ? ownUnavailable ? "本人战绩暂不可用" : "等待读取本人战绩"
            : RecentEncounterHistory == null ? RecentEncounterUnavailable ? "玩家战绩暂不可用" : "等待读取玩家战绩"
            : shared.Length > 0 ? $"近期遇到 {shared.Length} 次" : "近期未遇到";
        SetEncounterVisible(shared.Length > 0);
        _encounterLabel.ForeColor = shared.Length > 0 ? UiTheme.Palette.Accent : UiTheme.Palette.TextSecondary;
        _performanceTip.SetToolTip(_encounterLabel,
            "比对你和该玩家各自最近50场非自定义有效对局，不限日期；仅统计相同对局 ID。" +
            (!historyLoading && (ownIds == null ? ownUnavailable : RecentEncounterUnavailable) ? "战绩暂不可用时，可点击上方“获取数据”重试。" :
            shared.Length > 0 ? $"最近一次：{DateTimeOffset.FromUnixTimeMilliseconds(shared.Max(game => game.GameCreation)).ToLocalTime():MM-dd HH:mm}" : "未遇到仅代表此统计范围内无共同记录。"));
    }

    private void SetEncounterVisible(bool visible)
    {
        if (LayoutEncounter == visible) return;
        LayoutEncounter = visible;
        _encounterLabel.Visible = visible;
        RecalcHeaderLayout();
    }

    private void ApplyRatingColor(ThemePalette palette)
    {
        _ratingScoreLabel.ForeColor = lblSummary.ForeColor = LayoutGrade switch
        {
            RecentPerformanceLabel.Upper => palette.IsDark ? Color.FromArgb(114, 222, 162) : Color.FromArgb(19, 114, 75),
            RecentPerformanceLabel.Human => palette.IsDark ? Color.FromArgb(207, 150, 250) : Color.FromArgb(120, 58, 165),
            RecentPerformanceLabel.Lower => palette.IsDark ? Color.FromArgb(255, 128, 125) : Color.FromArgb(183, 47, 45),
            RecentPerformanceLabel.Medium => palette.Accent,
            _ => palette.TextSecondary
        };
    }

    internal void ShowRecentAssessment(RecentModePerformanceAssessment assessment, string? notice = null)
    {
        _cachedAssessment = assessment;
        _ratingNotice = notice;
        bool en = UiLanguage.IsEnglish;
        bool rated = assessment.HasEnoughSample && assessment.Label != RecentPerformanceLabel.InsufficientData;
        string trend = assessment.TrendText switch
        {
            "状态上升" => "↑", "状态下降" => "↓", "状态平稳" => "→", _ => ""
        };
        lblSummary.Text = assessment.IsReferenceOnly ? (en ? "Ref." : "仅供参考") : en ? assessment.Label switch
        {
            RecentPerformanceLabel.Upper => "High", RecentPerformanceLabel.Medium => "Mid",
            RecentPerformanceLabel.Lower => "Low", RecentPerformanceLabel.Human => "Poor", _ => "N/A"
        } : UiLanguage.T(RecentPerformanceLabelFormatter.GetText(assessment));
        _ratingScoreLabel.Text = rated ? $"{assessment.Score}{trend}" : "";
        LayoutTraits = assessment.Tags.Take(2).Select(UiLanguage.T).ToArray();
        LayoutChampionSummary = en && assessment.EnglishChampionSummary.Length != 0
            ? assessment.EnglishChampionSummary : UiLanguage.T(assessment.ChampionSummary);
        string rate = assessment.HasWinRate ? $" · {(en ? "WR" : "胜率")} {assessment.WinRate:0}%" : "";
        string scope = assessment.UsesAllModes ? en ? " · All modes" : " · 各模式" : "";
        string kda = assessment.SampleSize > 0
            ? $"KDA {ChampSelectKdaAnnouncementBuilder.FormatKda(assessment.Kda)} · {assessment.SampleSize}{(en ? " games" : "场")}"
            : en ? "KDA —" : $"KDA — · {assessment.NoKdaSampleReason ?? "无有效KDA样本"}";
        _kdaText = en ? kda + rate + scope : UiLanguage.T(kda + rate + scope);
        string detail = en && assessment.EnglishDetail.Length != 0 ? assessment.EnglishDetail : UiLanguage.T(assessment.Detail);
        LayoutRatingTip = string.Join("\n", new[] { notice, detail, en ? "" : UiLanguage.T(_historySnapshot?.ScopeText) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        _performanceTip.SetToolTip(_kdaLabel, LayoutRatingTip);
        _performanceTip.SetToolTip(lblSummary, LayoutRatingTip);
        _performanceTip.SetToolTip(_ratingScoreLabel, LayoutRatingTip);
        if (_championId > 0)
        {
            string heroTip = string.Join("\n", new[] { lblChampionNow.Text, LayoutChampionSummary,
                en ? "Click to copy ID. Double-click for match history." : UiLanguage.T("单击复制玩家 ID；双击查询该玩家战绩") }
                .Where(value => !string.IsNullOrEmpty(value)));
            _copyTip?.SetToolTip(lblChampionNow, heroTip);
            _copyTip?.SetToolTip(picCurrent, heroTip);
        }
        ApplyRatingColor(UiTheme.Palette);
        RecalcHeaderLayout();
    }

    private void RefreshRatingLanguage(object? sender, EventArgs e)
    {
        if (IsDisposed || _cachedAssessment == null) return;
        ShowRecentAssessment(_cachedAssessment, _ratingNotice);
        OverviewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ConfigureClassicCard()
    {
        headerPanel.Height = WindowLayout.Px(this, HeaderHeight);
        _rankLabel.AutoEllipsis = true;
        headerPanel.Controls.Add(_ratingScoreLabel);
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
        UiLanguage.Changed += RefreshRatingLanguage;
        Disposed += (_, _) => UiLanguage.Changed -= RefreshRatingLanguage;
    }

    private void LayoutReferenceHeader()
    {
        int Px(int value) => WindowLayout.Px(headerPanel, value);
        int right = Math.Max(Px(220), headerPanel.ClientSize.Width - Px(8));
        bool champion = _championId > 0;
        picProfile.SetBounds(Px(8), Px(6), Px(32), Px(32));
        picCurrent.SetBounds(Px(44), Px(4), Px(36), Px(36));
        int left = Px(champion ? 86 : 48);
        int scoreWidth = Px(LayoutScore.Length == 0 ? 0 : 39);
        int gradeWidth = Px(scoreWidth == 0 ? 58 : 42);
        _ratingScoreLabel.SetBounds(right - scoreWidth, Px(2), scoreWidth, Px(21));
        lblSummary.SetBounds(right - scoreWidth - gradeWidth, Px(2), gradeWidth, Px(21));
        int rankWidth = string.IsNullOrWhiteSpace(_rankLabel.Text) ? 0 :
            Math.Min(TextRenderer.MeasureText(_rankLabel.Text, _rankLabel.Font).Width + Px(8),
                Math.Max(0, lblSummary.Left - left - Px(72)));
        _rankLabel.SetBounds(lblSummary.Left - Px(4) - rankWidth, Px(2), rankWidth, Px(21));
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
        int encounterWidth = LayoutEncounter ? Px(84) : 0;
        _kdaLabel.SetBounds(Px(8), Px(44), right - encounterWidth - Px(10), Px(20));
        _encounterLabel.SetBounds(right - encounterWidth, Px(44), encounterWidth, Px(20));
        // 窄卡片只显示容得下的完整标签，悬浮详情始终保留全部信息。
        string summary = _kdaText;
        foreach (var trait in LayoutTraits)
        {
            string candidate = $"{summary} · {trait}";
            if (TextRenderer.MeasureText(candidate, _kdaLabel.Font).Width <= _kdaLabel.Width)
                summary = candidate;
        }
        if (_kdaLabel.Text != summary) _kdaLabel.Text = summary;
    }
}
