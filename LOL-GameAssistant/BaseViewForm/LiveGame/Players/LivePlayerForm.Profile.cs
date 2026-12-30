using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LivePlayerForm
{
    private readonly AntdUI.Label _profileLink = new()
    {
        Name = "liveProfile", AutoSize = false, AutoEllipsis = true, TextMultiLine = false,
        Font = new Font(UiMetrics.FontFamily, 8F), TextAlign = ContentAlignment.MiddleCenter
    };

    private LivePlayerProfile? _profile;
    private string _profilePreview = "";
    private string _previewLanguage = "";
    internal LivePlayerProfile? ProfileData => IsHistoryContextCurrent ? _profile : null;
    internal string ProfilePreview
    {
        get
        {
            if (ProfileData == null) return "";
            // 全景隐藏的原卡片可能还没有窗口句柄，收不到语言更改事件。
            if (_previewLanguage != UiLanguage.Mode) RefreshProfilePreview();
            return _profilePreview;
        }
    }
    internal int ProfileChampion => _championId;
    internal string ProfilePosition => MatchParticipant.ResolvePosition(_position, null, null, null, null, null);
    internal string ProfileMode => UiLanguage.T(LolGameModeNames.GetModeText(_currentQueueId.ToString(), _currentGameMode));
    // 旧分页接口可能只在返回的摘要上标记离线缓存。仓库封装时间并非原战绩读取时间。
    internal string ProfileUpdated => (_decodedHistory?.AcquiredAt ??
        (_decodedHistory?.IsCached == true && _historySnapshot?.IsStale != true ? null : _historySnapshot?.AcquiredAt))
        ?.ToLocalTime().ToString("MM-dd HH:mm") ?? TrTag("时间未知", "Time unknown");
    internal string ProfileSource => _decodedHistory?.Games?.Source switch
    {
        "LCU" => "LCU", "SGP" => "SGP", _ => TrTag("战绩摘要", "History")
    };
    internal bool ProfileUnavailable => RecentEncounterUnavailable || _historySnapshot != null && ProfileData == null;
    internal static string ProfileHero(int id) => id > 0 ? GetChampionDisplayName(id) : "—";

    private void UpdateProfile(PlayerMatchStatistics? statistics)
    {
        // 不让可选的画像展示影响原有评分、战绩加载或喊话。
        _profile = null;
        try
        {
            if (statistics != null && IsHistoryContextCurrent && QueryIdentity is { } player)
                _profile = CompositeRating.Profile(statistics, player, _currentQueueId, _currentGameMode,
                    DateTimeOffset.UtcNow, _historySnapshot?.IsStale == true || _decodedHistory?.IsCached == true,
                    _decodedHistory?.Games?.MissingSummaryCount ?? 0);
            RefreshProfilePreview();
        }
        catch (Exception error)
        {
            _profile = null;
            _profilePreview = "";
            RuntimeDiagnostics.WriteException(error);
        }
    }

    private void RefreshProfilePreview()
    {
        if (_profileLink.IsDisposed) return;
        _profileLink.Text = TrTag("画像", "Profile");
        _profileLink.AccessibleName = UiLanguage.T("玩家画像");
        _profilePreview = ProfileData is { } data ? ProfilePresentation.Preview(data, data.Slice(), ProfileMode) : "";
        _previewLanguage = UiLanguage.Mode;
        _performanceTip.SetToolTip(_profileLink, string.IsNullOrEmpty(_profilePreview)
            ? TrTag("点击查看玩家画像", "Open player profile")
            : _profilePreview + "\n" + TrTag("点击查看逐项依据", "Click for evidence"));
    }
}
