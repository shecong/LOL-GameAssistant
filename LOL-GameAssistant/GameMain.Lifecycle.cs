using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Coaching;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;
using GameFlowPhase = LOL_GameAssistant.Domain.LeagueClient.GameFlowPhase;

namespace LOL_GameAssistant
{
    public partial class GameMain
    {
        /// <summary>
        /// 启动 WebSocket 连接（首次调用）。
        /// LCU 探测内部是 WMI 查询（Win32_Process），同步跑在 UI 线程上会让窗口白屏假死，
        /// 因此探测与连接整体放到后台线程；需要更新界面的地方都会自己切回 UI 线程。
        /// </summary>
        public void ConnectWebSocket() => _connectionMonitor.Start();

        /// <summary>
        /// LCU WebSocket 订阅不会补发“当前阶段”。客户端晚于助手启动、或连接重建时，
        /// 主动读取一次阶段并复用常规阶段处理，避免已经选人/进游戏却没有自动加载数据。
        /// </summary>
        private Task SynchronizeCurrentGameFlowAsync()
        {
            _work.Start(GameWork.PhaseSync, _lifecycle.Token, async token =>
            {
                long revision = GameFlowRevision;
                foreach (int wait in new[] { 0, 750, 2500 })
                {
                    if (wait != 0) await Task.Delay(wait, token);
                    try
                    {
                        string? phase = await _lobbyService.GetGameFlowPhaseAsync(token);
                        if (revision != GameFlowRevision || token.IsCancellationRequested) return;
                        if (string.IsNullOrWhiteSpace(phase)) continue;
                        await TransitionAsync(phase, expected: revision);
                        return;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception error) { RuntimeDiagnostics.Report("游戏阶段", "同步失败", error.Message); }
                }
            });
            return Task.CompletedTask;
        }

        // 阵容需要提前加载时仍保持页面的真实可见性，避免后台绘制战绩和图标。
        internal bool PreloadLiveRoster =>
            HighPerformanceEnabled && gameFlowPhase is (GameFlowPhase.ChampSelect or GameFlowPhase.InProgress);
        internal bool WantsLiveRosterData => PreloadLiveRoster || IsLiveGamePageVisible;

        private void RefreshRosterDemand()
        {
            liveGameForm.NotifyRosterActivity();
            if (gameFlowPhase is not (GameFlowPhase.ChampSelect or GameFlowPhase.InProgress)) return;
            if (liveGameForm.RosterHasConsumer()) StartPhaseDataLoad(gameFlowPhase);
            else StopPhaseDataLoad();
        }

        private async Task RefreshVisibleRosterAsync()
        {
            // 已预取完整的本局阵容时，切回来只需展示缓存。选人仍需核实可能漏掉的阶段切换。
            if (HighPerformanceEnabled && gameFlowPhase == GameFlowPhase.InProgress &&
                !liveGameForm.NeedsVisibleRosterRefresh) return;
            // The page can retain ChampSelect when a transition event has not arrived.
            await liveGameForm.AddView(force: gameFlowPhase is GameFlowPhase.GameStart or GameFlowPhase.Reconnect ||
                gameFlowPhase == GameFlowPhase.ChampSelect && _roster.WhenIdle.IsCompleted);
            if (!IsDisposed && IsLiveGamePageVisible && (gameFlowPhase is GameFlowPhase.ChampSelect or GameFlowPhase.InProgress))
                StartPhaseDataLoad(gameFlowPhase);
        }

        private void StartPhaseDataLoad(GameFlowPhase phase) =>
            _work.Start(GameWork.Roster, PhaseToken, token => LoadPhaseDataAsync(phase, token));

        private void StopPhaseDataLoad() => _work.Stop(GameWork.Roster);

        private Task LoadPhaseDataAsync(GameFlowPhase expectedPhase, CancellationToken cancellationToken)
        {
            bool playing = expectedPhase == GameFlowPhase.InProgress;
            return _roster.RefreshUntilReadyAsync(playing, () =>
            {
                if (IsDisposed || cancellationToken.IsCancellationRequested || gameFlowPhase != expectedPhase) return false;
                var settings = _settingsStore.ReadRuntime();
                return WantsLiveRosterData && liveGameForm.NeedsVisibleRosterRefresh ||
                    !playing && settings.ChampSelectKdaAnnouncementEnabled ||
                    playing && settings.GameKdaAnnouncementEnabled && liveGameForm.NeedsGameAssessmentRoster;
            }, liveGameForm.AddView, cancellationToken);
        }

        /// <summary>
        /// 把后台线程回调切回 UI 线程执行。
        /// LCU 事件流由后台线程回调，
        /// 在池线程上操作控件会在 native 层破坏窗口句柄：Release 未挂调试器时
        /// CheckForIllegalCrossThreadCalls 为 false，不会抛"跨线程操作无效"，
        /// 只会莫名其妙地报"创建窗口句柄时出错"。
        /// </summary>
        /// <returns>true 表示已转投到 UI 线程（或窗口正在退出），调用方应立即返回。</returns>
        private bool RunOnUiThread(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return true;
            if (!InvokeRequired) return false;

            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // 窗口正在销毁，丢弃本次回调
            }
            return true;
        }

        /// <summary>
        /// WebSocket 连接状态变化处理
        /// </summary>
        private void WebSocketChange(bool connected)
        {
            if (RunOnUiThread(() => WebSocketChange(connected))) return;
            _match.ClientCapabilities.Invalidate();
            _match.OpggBuildApplyService.ResetClientContext();
            _match.PlayerProfileService.ResetClientContext();
            _live.RankedStatsService.ResetClientContext();
            LOL_GameAssistant.Infrastructure.LeagueClient.ChampionSelectSessionCache.Shared.Clear();
            _postGame.ConnectionChanged();
            _connectionLost = !connected;
            home.NotifyClientConnection(connected);

            if (connected)
            {
                RuntimeDiagnostics.Report("LCU WebSocket", "已连接", "已订阅游戏流程事件");
                infoMsg.AddMsg("WebSocket已连接");
                // 连接成功后重新订阅事件（重连后 LCU 侧需要重新订阅）
                _ = _eventStream.SubscribeToJsonApiEventsAsync();
                _ = SynchronizeCurrentGameFlowAsync();
            }
            else
            {
                _lifecycle.Suspend();
                CancelAutoAccept();
                _autoActionStartedForChampSelect = false;
                StopOpggChampSelectMonitor();
                PresentPhase();
                _recommendationCoordinator.NotifyGamePhaseChanged("Closed");
                liveGameForm.ResetRosterCache();
                RuntimeDiagnostics.Report("LCU WebSocket", "已断开", "正在重新检测 lockfile 与客户端端口");
                infoMsg.AddMsg("WebSocket已断开，正在检测 LCU 端口变化...");
            }
        }

        /// <summary>将事件连接错误转为界面可显示的状态提示。</summary>
        private void WebSocketError(string err)
        {
            RuntimeDiagnostics.Report("LCU WebSocket", "错误", err);
            AddInfoMessage(err);
        }

        /// <summary>显示事件连接正在重连的状态。</summary>
        private void WebSocketReconnecting(string message)
        {
            RuntimeDiagnostics.Report("LCU WebSocket", "重连中", message);
            AddInfoMessage(message);
        }

        /// <summary>所有后台连接反馈都通过此方法切回界面线程。</summary>
        private void AddInfoMessage(string message)
        {
            if (RunOnUiThread(() => AddInfoMessage(message))) return;
            infoMsg.AddMsg(message);
        }

        /// <summary>处理基础设施已解析的 LCU 事件；表现层不再解析 WebSocket 原始 JSON。</summary>
        private async Task LeagueClientEventReceived(LeagueClientEvent gameEvent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                await this.InvokeAsync(async token => await LeagueClientEventReceived(gameEvent, token), cancellationToken);
                return;
            }

            if (string.Equals(gameEvent.Uri, "/lol-gameflow/v1/gameflow-phase", StringComparison.Ordinal))
            {
                RuntimeDiagnostics.Report("游戏流程", gameEvent.Data, "来自 LCU 游戏流程事件");
                await TransitionAsync(gameEvent.Data, cancellationToken);
                infoMsg.AddMsg(gameEvent.Data);
            }
            else if (string.Equals(gameEvent.Uri, "/lol-matchmaking/v1/ready-check", StringComparison.Ordinal))
            {
                ObserveReadyCheckResponse(gameEvent.Data);
            }
            else if (string.Equals(gameEvent.Uri, "/lol-champ-select/v1/session", StringComparison.Ordinal))
            {
                var selection = Infrastructure.LeagueClient.ChampionSelectionSnapshotMapper.ParseEvent(gameEvent.Data);
                if (selection != null)
                {
                    _overlays.Observe(selection);
                    if (gameFlowPhase == GameFlowPhase.ChampSelect && WantsLiveRosterData &&
                        liveGameForm.ObserveDraftRoster(selection))
                        StartPhaseDataLoad(GameFlowPhase.ChampSelect);
                    RunOnUiThread(() => _ = _skinTools.ObserveChampionSelectionAsync(selection));
                }
            }
        }

        /// <summary>
        /// 仅在明确收到 Declined 时抑制本轮自动接受，保证手动拒绝不会被延迟任务覆盖。
        /// </summary>
        private void ObserveReadyCheckResponse(string data)
        {
            if (!data.Contains("\"playerResponse\":\"Declined\"", StringComparison.OrdinalIgnoreCase) &&
                !data.Contains("\"playerResponse\": \"Declined\"", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _readyCheckDeclinedByUser = true;
            CancelAutoAccept();
            AddInfoMessage("检测到手动拒绝，本轮不再自动接受");
        }

        /// <summary>
        /// 游戏流程状态处理
        /// </summary>
        /// <param name="statustype"></param>
        private async Task TransitionAsync(string? statustype, CancellationToken cancellationToken = default,
            long? expected = null, long gameId = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed || !IsHandleCreated || _connectionLost) return;
            if (InvokeRequired)
            {
                await this.InvokeAsync(async token => await TransitionAsync(statustype, token, expected, gameId), cancellationToken);
                return;
            }
            var before = _lifecycle.Session;
            if (!_lifecycle.Move(statustype, expected, gameId)) return;
            long revision = GameFlowRevision;
            GameFlowPhase parsedPhase = gameFlowPhase;
            statustype = parsedPhase.ToString();
            if (before != null && _lifecycle.Session != null && !ReferenceEquals(before, _lifecycle.Session))
            {
                _overlays.Apply(GameFlowPhase.Closed, _settingsStore.Load());
                liveGameForm.ResetRosterCache();
            }
            _postGame.Observe(parsedPhase);
            home.NotifyGamePhase(parsedPhase);
            if (parsedPhase != GameFlowPhase.ChampSelect) Infrastructure.LeagueClient.ChampionSelectSessionCache.Shared.Clear();
            PresentPhase();
            if (parsedPhase != GameFlowPhase.ReadyCheck)
            {
                CancelAutoAccept();
                _readyCheckDeclinedByUser = false;
            }
            _recommendationCoordinator.NotifyGamePhaseChanged(statustype);

            if (parsedPhase != GameFlowPhase.ChampSelect)
            {
                _work.Stop(GameWork.DraftActions);
                _autoActionStartedForChampSelect = false;
                StopOpggChampSelectMonitor();
            }
            switch (parsedPhase)
            {
                case GameFlowPhase.Closed:
                case GameFlowPhase.None:
                    _ = CaptureRankedLpAsync(start: false);
                    StopPhaseDataLoad();
                    liveGameForm.ResetRosterCache();
                    break;

                case GameFlowPhase.Lobby:
                    _ = CaptureRankedLpAsync(start: false);
                    StopPhaseDataLoad();
                    liveGameForm.ResetRosterCache();
                    //在大厅,如果有开启自动对局,则自动开启
                    _ = TryAutoMatchAsync();
                    if (IsLiveGamePageVisible) _ = liveGameForm.AddView(force: true);
                    else _ = liveGameForm.CapturePartyLobbyAsync(PhaseToken);
                    break;

                case GameFlowPhase.Matchmaking:
                    StopPhaseDataLoad();
                    _ = liveGameForm.CapturePartyLobbyAsync(PhaseToken);
                    break;

                case GameFlowPhase.ReadyCheck:
                    StopPhaseDataLoad();
                    ScheduleAutoAccept();
                    liveGameForm.ResetRosterCache(clearPartySnapshots: false);
                    break;

                case GameFlowPhase.ChampSelect:
                    // 有数据需求时立即加载，选人会话未就绪时由协调器有限重试。
                    StartPhaseDataLoad(GameFlowPhase.ChampSelect);
                    _work.Start(GameWork.DraftActions, PhaseToken, AutoBanPickLoopAsync);
                    StartOpggChampSelectMonitor();
                    break;

                case GameFlowPhase.GameStart:
                    if (_lifecycle.Session is { } loading) _ = CaptureRankedLpAsync(start: true, loading.Lifetime);
                    StopPhaseDataLoad();
                    break;

                case GameFlowPhase.InProgress:
                    _work.Start(GameWork.SessionIdentity, PhaseToken, async token =>
                    {
                        // Do not delay entering the game for the LCU roster.
                        await Task.Delay(1000, token);
                        var data = await _roster.ReadSessionAsync(token);
                        if (data is { GameId: > 0 } && !token.IsCancellationRequested)
                            await TransitionAsync("InProgress", expected: revision, gameId: data.GameId);
                    });
                    if (_lifecycle.Session is { } playing) _ = CaptureRankedLpAsync(start: true, playing.Lifetime);
                    // 游戏进程、实时客户端接口和全员阵容并非同时可用，使用同一套延迟加载策略。
                    StartPhaseDataLoad(GameFlowPhase.InProgress);
                    break;

                case GameFlowPhase.WaitingForStats:
                case GameFlowPhase.TerminatedInError:
                case GameFlowPhase.EndOfGame:
                    _ = CaptureRankedLpAsync(start: false);
                    StopPhaseDataLoad();
                    //结束对局：通知 + 刷新战绩
                    // 该局已经结束，清除对局页阵容和房间标识；下一局重新读取会话。
                    liveGameForm.ResetRosterCache();
                    _ = _postGame.FinishAsync(_windowLifetime.Token);
                    _ = liveGameForm.AddView();
                    break;

                default:
                    break;
            }
        }

        private async Task CaptureRankedLpAsync(bool start, CancellationToken session = default)
        {
            try
            {
                if (start) await _match.RankedLpTracker.CaptureStartAsync(session);
                else await _match.RankedLpTracker.CaptureEndAsync(_windowLifetime.Token);
            }
            catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested || session.IsCancellationRequested) { }
            catch (Exception ex) { RuntimeDiagnostics.WriteException(ex); }
        }
    }
}
