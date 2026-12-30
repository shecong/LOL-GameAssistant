using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LivePlayerForm
{
    // Alternate layouts read the existing card; they never own its images or start a history request.
    internal string LayoutName => lblName.Text ?? "读取玩家中";

    internal string? QueryIdentity => _isBot || string.IsNullOrWhiteSpace(Puuid) ? null : Puuid;
    internal string LayoutPosition => GetPositionText(_position.Trim()) switch
    {
        var role and ("上路" or "打野" or "中路" or "下路" or "辅助" or "补位") => role,
        _ => ""
    };
    internal string LayoutRank => string.IsNullOrWhiteSpace(_rankLabel.Text) ? "段位待获取" : _rankLabel.Text;
    internal RecentPerformanceLabel LayoutGrade => _cachedAssessment?.Label ?? RecentPerformanceLabel.InsufficientData;
    internal string LayoutAssessment => lblSummary.Text ?? "";
    internal string LayoutScore => _ratingScoreLabel.Text ?? "";
    internal string LayoutRatingTip { get; private set; } = "";
    internal string LayoutChampionSummary { get; private set; } = "";
    internal IReadOnlyList<string> LayoutTraits { get; private set; } = [];
    internal int LayoutSamples { get; private set; }
    internal double? LayoutKdaValue { get; private set; }
    internal double? LayoutRate { get; private set; }
    internal int LayoutStreak { get; private set; }
    internal string LayoutKda => LayoutKdaValue?.ToString("F2") ?? "—";
    internal string LayoutWinRate => LayoutRate is double rate ? $"{rate:0}%" : "—";

    // The icon strip is limited to ten games. Both metrics use the same valid sample, not the strip.
    private void UpdateLayoutStats()
    {
        int wins = 0, killsAndAssists = 0, deaths = 0;
        LayoutSamples = LayoutStreak = 0;
        bool running = true;
        foreach (var game in RecentEncounterHistory ?? [])
        {
            if (HistoryFilter == LiveHistoryFilter.CurrentMode &&
                !MatchModeComparer.IsSameMode(_currentQueueId, _currentGameMode, game)) continue;
            if (game.GetParticipant(Puuid)?.stats is not { HasWinResult: true, HasKdaResult: true } stats)
            {
                running = false;
                continue;
            }
            LayoutSamples++;
            if (stats.Win) wins++;
            killsAndAssists += stats.kills + stats.assists;
            deaths += stats.deaths;
            int sign = stats.Win ? 1 : -1;
            if (running && LayoutStreak * sign >= 0) LayoutStreak += sign;
            else running = false;
        }
        LayoutRate = LayoutSamples == 0 ? null : wins * 100d / LayoutSamples;
        LayoutKdaValue = LayoutSamples == 0 ? null : killsAndAssists / (double)Math.Max(1, deaths);
    }

    internal Image? LayoutPortrait => _ownedChampionImage ?? picProfile.Image;
    internal Image? LayoutPortraitInset => _ownedChampionImage == null ? null : _ownedProfileImage;
    internal string LayoutChampionName => _championId > 0 ? GetChampionDisplayName(_championId) : "";
    internal string LayoutIdentity => lblSub.Text ?? "";
    internal string LayoutTag { get; private set; } = "";
    internal string LayoutGroup => _layoutPremadeNote;
    internal bool LayoutEncounter { get; private set; }
    internal RecentMatchRow? LayoutRow(int index) =>
        index < panelMatches.Controls.Count ? panelMatches.Controls[index] as RecentMatchRow : null;
    internal Image? LayoutIcon(int index) => (uint)index < (uint)LayoutHistory.Count ? HistoryIcon(HistoryChampion(LayoutHistory[index])) : null;
    internal string LayoutHeroName(int index)
    {
        var games = LayoutHistory;
        int id = (uint)index < (uint)games.Count ? HistoryChampion(games[index]) : 0;
        return id > 0 ? GetChampionDisplayName(id) : "";
    }

    internal RankedOverview? LayoutRanks { get; private set; }
    internal RankedQueue? SoloRank => LayoutRanks?.GetQueue(RankedQueues.Solo5x5);
    internal RankedQueue? FlexRank => LayoutRanks?.GetQueue(RankedQueues.Flex5x5);
    internal string RankText(RankedQueue? rank) => RankedDisplayRules.HasRank(rank)
        ? $"{RankedDisplayFormatter.FormatCompact(rank, false)} {rank!.LeaguePoints}"
        : LayoutRanks != null ? "未定级" : "—";
    internal Image? LayoutRankEmblem => EmblemFor(RankedDisplayRules.HasRank(SoloRank) ? SoloRank : FlexRank);

    internal static Image? EmblemFor(RankedQueue? queue)
    {
        string key = queue?.Tier?.ToUpperInvariant() switch
        {
            "CHALLENGER" => "09", "GRANDMASTER" => "08", "MASTER" => "07",
            "DIAMOND" => "05", "EMERALD" => "06", "PLATINUM" => "platinum",
            "GOLD" => "04", "SILVER" => "03", "BRONZE" => "02", "IRON" => "01", _ => "unranked"
        };
        return Properties.Resources.ResourceManager.GetObject(key) as Image;
    }

    private string _layoutPremadeNote = "";

    internal string LayoutNote => string.Join(" · ", new[] { _layoutPremadeNote, CanOpenArchive ? _encounterLabel.Text : "" }
        .Where(text => !string.IsNullOrWhiteSpace(text)));

    internal LiveHistoryFilter HistoryFilter { get; private set; }

    internal void SetHistoryFilter(LiveHistoryFilter filter)
    {
        if (HistoryFilter == filter) return;
        HistoryFilter = filter;
        UpdateLayoutStats();
        _layoutHistorySource = null;
        if (DecodedHistory() is { } history) RenderVisibleHistory(history);
        else if (_previewPage.Count != 0)
        {
            _previewRows = LiveHistorySelection.Select(_previewPage, filter, _currentQueueId, _currentGameMode);
            if (_previewRows.Count > 0) RenderVisibleHistory(null, preview: true);
            else { ShowShimmer(); OverviewChanged?.Invoke(this, EventArgs.Empty); }
        }
    }

    private Application.Matches.PlayerHistorySnapshot? _layoutHistorySource, _decodedFor;
    private MatchHistoryResponse? _decodedHistory;

    private MatchHistoryResponse? DecodedHistory()
    {
        if (!ReferenceEquals(_decodedFor, _historySnapshot))
        {
            _decodedFor = _historySnapshot;
            _decodedHistory = _historySnapshot?.Data;
        }
        return _decodedHistory;
    }
    private IReadOnlyList<MatchHistoryGame> _layoutHistory = [];
    private IReadOnlyList<MatchHistoryGame> _previewPage = [], _previewRows = [];

    internal IReadOnlyList<MatchHistoryGame> LayoutHistory
    {
        get
        {
            if (_historySnapshot == null) return _previewRows;
            if (_layoutHistorySource != _historySnapshot)
            {
                _layoutHistorySource = _historySnapshot;
                _layoutHistory = DecodedHistory()?.Games is { } page
                    ? LiveHistorySelection.Select(page.Games, HistoryFilter, _currentQueueId, _currentGameMode) : [];
            }
            return _layoutHistory;
        }
    }

    internal string LayoutHistoryStatus => _isBot ? "机器人无玩家战绩" :
        string.IsNullOrWhiteSpace(Puuid) ? "客户端尚未提供玩家身份" : _historySnapshot?.DataWarning is { Length: > 0 } warning
        ? warning : _historySnapshot?.Available == true ? (HistoryFilter == LiveHistoryFilter.CurrentMode ? "已获取摘要中暂无当前模式战绩" : "暂无战绩") : RecentEncounterUnavailable ? "战绩暂不可用，请点击获取数据重试" : "正在加载战绩…";
}
