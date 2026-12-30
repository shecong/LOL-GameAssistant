using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class LivePlayerForm
    {
        internal void RetireHistoryLoad()
        {
            if (IsDisposed) return;
            _tagWindow?.Dispose();
            _profile = null;
            _historyRetryTimer.Stop();
            _lifetimeCancellation.Cancel();
        }

        private bool IsHistoryContextCurrent =>
            !IsDisposed && !_lifetimeCancellation.IsCancellationRequested && _historySession == PlayerHistorySession.Key;

        private const int MaximumAutomaticHistoryRetries = 3;
        private int _historyRetryAttempts;
        private bool _historyRetryPending, _resumeHistoryOnReturn;
        private CancellationTokenSource? _historyActivity;
        internal Func<bool>? HistoryHasConsumer;
        private bool CanRetryHistory => HistoryHasConsumer?.Invoke() ?? true;

        internal void RefreshHistoryActivity()
        {
            if (IsDisposed) return;
            if (!CanRetryHistory)
            {
                _historyRetryTimer.Stop();
                _historyActivity?.Cancel();
                return;
            }
            if (_resumeHistoryOnReturn && !_loading && !_lifetimeCancellation.IsCancellationRequested)
            {
                _resumeHistoryOnReturn = false;
                _ = StartLoadAsync();
            }
            else _historyRetryTimer.Enabled = _historyRetryPending && IsHistoryContextCurrent;
        }

        internal Task RefreshHistoryInPlaceAsync() =>
            StartLoadAsync(historyOnly: true, refresh: true);

        private void ScheduleHistoryRetry()
        {
            if (!IsHistoryContextCurrent || _isBot || string.IsNullOrWhiteSpace(_playerPuuid) ||
                _historyRetryAttempts >= MaximumAutomaticHistoryRetries) return;
            _historyRetryDelaySeconds = _historyRetryDelaySeconds == 0 ? 5 : Math.Min(30, _historyRetryDelaySeconds * 2);
            _historyRetryTimer.Interval = _historyRetryDelaySeconds * 1000;
            _historyRetryPending = true;
            RefreshHistoryActivity();
        }

        internal Task RetryHistoryIfScheduledAsync()
        {
            if (!_historyRetryTimer.Enabled || _loading) return Task.CompletedTask;
            _historyRetryTimer.Stop();
            if (!IsHistoryContextCurrent || !CanRetryHistory) return Task.CompletedTask;
            _historyRetryPending = false;
            _historyRetryAttempts++;
            return StartLoadAsync(historyOnly: true);
        }

        private async Task LoadHistoryAsync(CancellationToken cancellationToken, bool historyOnly = false, bool refresh = false)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var repository = PlayerHistoryRepository.For(_matchHistoryService);
            bool awaitingFull = true;
            var progress = new Progress<IReadOnlyList<MatchHistoryGame>>(page =>
            {
                if (!awaitingFull || cancellationToken.IsCancellationRequested || !IsHistoryContextCurrent ||
                    _historySnapshot?.Available == true ||
                    FindForm() is GameMain main && !main.IsLiveGamePageVisible) return;
                var firstRows = LiveHistorySelection.Select(page, HistoryFilter, _currentQueueId, _currentGameMode);
                if (firstRows.Length == 0) return; // Later pages may contain matches in the selected mode.
                _previewPage = page;
                _previewRows = firstRows;
                lblSummary.Text = "部分战绩已加载";
                RenderVisibleHistory(null, preview: true);
                TimingProbe?.Invoke(this, true, true);
                RuntimeDiagnostics.Report("对局摘要列表", "首页已显示", $"{firstRows.Length} 行 · {timer.ElapsedMilliseconds}ms");
            });
            void OnPreview(string session, string puuid, int limit, IReadOnlyList<MatchHistoryGame> page)
            {
                if (limit == MatchDataPolicy.LiveSummaryLimit && session == _historySession && puuid == _playerPuuid)
                    ((IProgress<IReadOnlyList<MatchHistoryGame>>)progress).Report(page);
            }
            PlayerHistorySnapshot snapshot;
            repository.PreviewReceived += OnPreview;
            try { snapshot = await repository.GetBatchAsync(_playerPuuid!, cancellationToken, refresh: refresh, limit: MatchDataPolicy.LiveSummaryLimit); }
            finally
            {
                awaitingFull = false;
                repository.PreviewReceived -= OnPreview;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsHistoryContextCurrent) return;
            if (snapshot.ShouldRetry) ScheduleHistoryRetry();
            else { _historyRetryDelaySeconds = _historyRetryAttempts = 0; _historyRetryPending = false; _historyRetryTimer.Stop(); }
            if (!snapshot.Available)
            {
                string hint = _historyRetryPending ? "，稍后自动重试" : "";
                ShowLoadFailure("获取失败", $"战绩列表获取失败：{snapshot.Error ?? "战绩摘要暂不可用"}{hint}");
                return;
            }
            if (historyOnly && snapshot.IsStale && _historySnapshot is { IsStale: true } previous &&
                previous.AcquiredAt == snapshot.AcquiredAt && RecentEncounterHistory != null && ProfileData != null) return;
            var history = snapshot.Data!;
            _previewPage = _previewRows = [];
            _historySnapshot = snapshot;
            _decodedFor = snapshot;
            _decodedHistory = history;
            _recentPerformancePublished = false;
            SetRecentEncounterHistory(history);
            RenderVisibleHistory(history);
            TimingProbe?.Invoke(this, false, !snapshot.IsStale);
            CompleteAssessment(history);
            _loadingStage = "摘要已显示";
            RuntimeDiagnostics.Report("对局摘要列表", "已显示", $"{LayoutHistory.Count} 行 · {timer.ElapsedMilliseconds}ms");
        }

        // Used only by the explicitly selected real-room fixture in isolated builds.
        internal static Action<LivePlayerForm, bool, bool>? TimingProbe;
        private bool _historyRowsPending;

        internal void RenderPendingHistory()
        {
            if (IsDisposed) return;
            if (_historyRowsPending)
                RenderVisibleHistory(DecodedHistory(), preview: _historySnapshot == null);
            EnsureHistoryArtwork(userReturned: true);
        }

        private bool CanLoadHistoryIcons() => !IsDisposed && !_lifetimeCancellation.IsCancellationRequested &&
            (FindForm() is not GameMain main || main.IsLiveGamePageVisible);

        private void RenderVisibleHistory(MatchHistoryResponse? history, bool preview = false)
        {
            if (!preview && history?.Games == null) return;
            var games = LayoutHistory;
            if (FindForm() is GameMain main && !main.IsLiveGamePageVisible)
            {
                _historyRowsPending = true;
                if (!preview) UpdateHistoryCounters(games);
                return;
            }
            _historyRowsPending = false;
            int scroll = -panelMatches.AutoScrollPosition.Y;
            var existing = panelMatches.Controls.OfType<RecentMatchRow>().ToDictionary(row => row.SummaryGameId);
            long renderStarted = HistoryTiming.Start();
            panelMatches.SuspendLayout();
            try
            {
                var wanted = games.Select(game => game.GameId).ToHashSet();
                foreach (Control control in panelMatches.Controls.Cast<Control>().ToArray())
                    if (control is not RecentMatchRow row || !wanted.Contains(row.SummaryGameId)) control.Dispose();
                if (games.Count == 0 && history?.Games is { MissingSummaryCount: > 0 } missing) panelMatches.Controls.Add(new AntdUI.Label
                {
                    Text = missing.DataWarning,
                    Height = 48,
                    ForeColor = UiTheme.Palette.TextSecondary,
                    Padding = new Padding(8)
                });
                for (int i = 0; i < games.Count; i++)
                {
                    var game = games[i];
                    if (!existing.TryGetValue(game.GameId, out var row))
                    {
                        row = new RecentMatchRow(_gameAssetService, _matchHistoryService)
                        {
                            Width = Math.Max(100, panelMatches.ClientSize.Width - 18),
                            Height = RecentMatchRow.RowHeight,
                            BorrowHistoryIcons = true
                        };
                        row.UseReferenceLayout();
                        panelMatches.Controls.Add(row);
                    }
                    if (panelMatches.Controls.GetChildIndex(row) != i) panelMatches.Controls.SetChildIndex(row, i);
                    _ = row.SetSummaryIfChangedAsync(game, _playerPuuid!);
                    // 预览行会复用。最终列表就绪后才为可见且缺少完整参赛者的战绩补充荣誉。
                    if (!preview) row.EnableAutomaticHonors();
                    row.SetBorrowedHistoryIcon(HistoryIcon(row.BorrowedHistoryChampion));
                }
                if (games.Count == 0 && history?.Games is { MissingSummaryCount: 0 }) panelMatches.Controls.Add(new AntdUI.Label
                {
                    Text = HistoryFilter == LiveHistoryFilter.CurrentMode ? "已获取摘要中暂无当前模式战绩" : "暂无战绩",
                    AutoSize = true,
                    ForeColor = UiTheme.Palette.TextSecondary,
                    Padding = new Padding(8)
                });
            }
            finally { panelMatches.ResumeLayout(); }
            Height = ClassicHeightFor(this, ClassicVisibleRows);
            ResizeMatchRows();
            if (scroll > 0 && scroll != -panelMatches.AutoScrollPosition.Y)
                panelMatches.SetViewportOffset(scroll);
            EnsureHistoryArtwork();
            HistoryTiming.End(renderStarted, "ui", preview ? "preview-rows" : "final-rows");
            if (preview) { OverviewChanged?.Invoke(this, EventArgs.Empty); return; }
            UpdateHistoryCounters(games);
        }

        private void UpdateHistoryCounters(IReadOnlyList<MatchHistoryGame> games)
        {
            var results = games.Select(game => game.GetParticipant(_playerPuuid!)?.stats)
                .Where(stats => stats?.HasWinResult == true).ToArray();
            RecentWins = results.Count(stats => stats!.Win);
            RecentSampleSize = results.Length;
            OverviewChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
