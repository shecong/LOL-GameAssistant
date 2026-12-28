using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class HomeForm
{
    private readonly RecentDetailPrefetch _recentDetails = new();
    private readonly System.Windows.Forms.Timer _idleRefresh = new() { Interval = 180_000 };
    private readonly System.Windows.Forms.Timer _settlement = new() { Interval = 4_000 };
    private bool _pageActive = true, _powerSaving, _loaded, _disconnected, _playing;
    private bool _refreshPending, _renderPending, _loadingPlayer, _automaticLoad;
    private int _settlementRevision;
    private string? _historySession;

    private void InitializePerformance()
    {
        // 仅在后台空闲时轮询个人统计，不覆盖搜索结果或翻页浏览位置。
        _idleRefresh.Tick += (_, _) =>
        {
            if (_loadingPlayer || UserStatus != 1 || game_pagin.Current > 1) return;
            _refreshPending = true;
            _ = ApplyHomeDemandAsync();
        };
        _settlement.Tick += (_, _) =>
        {
            _settlement.Stop();
            _settlementRevision++;
            _refreshPending = true;
            _ = ApplyHomeDemandAsync();
        };
        Disposed += (_, _) =>
        {
            _idleRefresh.Dispose();
            _settlement.Dispose();
            _recentDetails.Dispose();
        };
    }

    internal void NotifyGamePhase(GameFlowPhase phase)
    {
        if (IsDisposed || Disposing) return;
        if (phase is GameFlowPhase.Matchmaking or GameFlowPhase.ReadyCheck or GameFlowPhase.ChampSelect or
            GameFlowPhase.GameStart or GameFlowPhase.InProgress or GameFlowPhase.Reconnect)
        {
            _playing = true;
            _idleRefresh.Stop();
        }
        else if (phase is GameFlowPhase.WaitingForStats or GameFlowPhase.EndOfGame or GameFlowPhase.Lobby or GameFlowPhase.None)
        {
            // 等待结算数据落地，连续的 WaitingForStats、EndOfGame、Lobby 只刷新一次。
            if (_playing && phase is (GameFlowPhase.WaitingForStats or GameFlowPhase.EndOfGame))
                _settlement.Start();
            _playing = false;
            UpdateIdleTimer();
        }
    }

    private void UpdateIdleTimer() =>
        _idleRefresh.Enabled = _loaded && !_powerSaving && !_pageActive && !_playing && !_disconnected;

    internal void NotifyClientConnection(bool connected)
    {
        if (IsDisposed || Disposing) return;
        _disconnected = !connected;
        _refreshPending = true;
        if (!connected)
        {
            _playing = false;
            _settlement.Stop();
            _idleRefresh.Stop();
            CancelHomeLoad();
            _historySession = null;
            _renderPending = false;
            matchlists = null;
            _historySnapshot = null;
            if (inp_playname.Text == (UserStatus == 1 ? userinfo : userOhterinfo)?.RiotId) inp_playname.Text = "";
            userinfo = userOhterinfo = null;
            UserStatus = 1;
            ClearAccountDisplay();
            play_name.Text = "等待 LOL 客户端";
            play_number.Text = "";
            _regionName.Text = UiLanguage.T("未连接");
            UpdateModeCounts(null, "等待重新连接");
            UpdateModeOptions();
            InitPagin(null);
            ShowHistoryMessage("登录客户端后显示近期战绩");
            return;
        }
        _ = ApplyHomeDemandAsync();
    }

    internal void NotifyPageActivity(bool active, bool highPerformance)
    {
        if (IsDisposed || Disposing) return;
        bool powerSaving = !highPerformance;
        bool modeChanged = _powerSaving != powerSaving;
        bool returning = !_pageActive && active;
        _pageActive = active;
        _powerSaving = powerSaving;
        if (_powerSaving) _recentDetails.Cancel();
        if (!active && _powerSaving && _automaticLoad)
        {
            CancelHomeLoad();
            _refreshPending = true;
        }
        if (returning && UserStatus == 1 && !_loadingPlayer &&
            (_historySession != PlayerHistorySession.Key || _historySnapshot == null ||
                game_pagin.Current <= 1 && DateTimeOffset.UtcNow - _historySnapshot.AcquiredAt >= MatchDataPolicy.Freshness))
            _refreshPending = true;
        if (modeChanged && matchlists != null)
        {
            _renderPending = true;
            if (!active && highPerformance && !_refreshPending && !_loadingPlayer)
                PrefetchHomeDetails();
        }
        _ = ApplyHomeDemandAsync();
    }

    private void ClearAccountDisplay()
    {
        play_HeadIcon.Image = null;
        _ownedProfileImage?.Dispose();
        _ownedProfileImage = null;
        play_dj.Text = play_next.Text = "";
        play_jd.Value = 0;
        ApplyRankedStats(null, null, "");
    }

    private void CancelHomeLoad()
    {
        _loads.Cancel();
        _regionLoads.Cancel();
        _pages.Cancel();
        _recentDetails.Cancel();
        _loadingPlayer = _automaticLoad = false;
        if (IsHandleCreated) Search_Player.Loading = refeash.Loading = false;
    }

    private void PrefetchHomeDetails()
    {
        var player = UserStatus == 1 ? userinfo : userOhterinfo;
        if (!_powerSaving && _historySession == PlayerHistorySession.Key && player != null &&
            matchlists?.Games?.Games is { Count: > 0 } games)
            _ = _recentDetails.LoadAsync(_matchHistoryService, player.Puuid, games);
    }

    private Task ApplyHomeDemandAsync()
    {
        UpdateIdleTimer();
        if (!_loaded || _disconnected || !_pageActive && _powerSaving) return Task.CompletedTask;
        if (_refreshPending && !_loadingPlayer && UserStatus == 1)
        {
            _refreshPending = false;
            return LoadPlayerAsync(null, refreshHistory: true, automatic: true);
        }
        if (_pageActive && _renderPending && _historySession == PlayerHistorySession.Key)
        {
            _renderPending = false;
            return UpdateGame_paginAsync();
        }
        return Task.CompletedTask;
    }
}
