using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class LivePlayerForm
    {
        /// <summary>设置变化时只复用本局的已解码摘要，并将新结果交给尚未发送的公告。</summary>
        internal void RefreshPerformanceRating()
        {
            if (!IsHistoryContextCurrent || _isBot || DecodedHistory() is not { Games: not null } history) return;
            _recentPerformancePublished = false;
            CompleteAssessment(history);
        }

        private void CompleteAssessment(MatchHistoryResponse history, bool publish = true)
        {
            // 纯本地计算。英雄晚到或换选时刷新熟练度，不重新触发自动喊话。
            try
            {
                var statistics = PlayerAnalysisCoordinator.Analyze(history, _playerPuuid!, _currentQueueId, _currentGameMode,
                    LolGameModeNames.GetModeText(_currentQueueId.ToString(), _currentGameMode), _championId);
                UpdateProfile(statistics);
                var assessment = statistics.Assessment;
                ShowRecentAssessment(assessment);
                if (publish) PublishRecentPerformance(assessment);
            }
            catch (Exception ex)
            {
                UpdateProfile(null);
                if (!IsDisposed && publish)
                    ShowLoadFailure("评分暂不可用", $"近期战绩已加载；评分请求失败：{ex.Message}");
                else RuntimeDiagnostics.WriteException(ex);
            }
        }

        /// <summary>通知外部订阅者当前玩家的近期表现结果。</summary>
        private void PublishRecentPerformance(RecentModePerformanceAssessment? assessment)
        {
            if (_recentPerformancePublished || IsDisposed || string.IsNullOrWhiteSpace(_playerPuuid)) return;
            _recentPerformancePublished = true;
            _cachedAssessment = assessment;
            OverviewChanged?.Invoke(this, EventArgs.Empty);
            RecentPerformanceReady?.Invoke(this, new PlayerRecentPerformanceEventArgs(
                _playerPuuid,
                AnnouncementDisplayName,
                _isAlly,
                assessment, !_headerLoadStarted || _playerIdentityReady));
        }

        // 查询失败时发送端按楼层兜底，不能把 UI 的加载占位文字当成玩家昵称。
        internal string AnnouncementDisplayName => lblName.Text is "加载玩家信息…" or "加载玩家信息..." or "未知玩家"
            ? "" : lblName.Text ?? "";

        /// <summary>向订阅者重新发布已加载的近期表现结果。</summary>
        internal void ReplayRecentPerformance()
        {
            if (!_recentPerformancePublished || IsDisposed || string.IsNullOrWhiteSpace(_playerPuuid)) return;
            RecentPerformanceReady?.Invoke(this, new PlayerRecentPerformanceEventArgs(
                _playerPuuid, AnnouncementDisplayName, _isAlly, _cachedAssessment,
                !_headerLoadStarted || _playerIdentityReady));
        }
    }
}
