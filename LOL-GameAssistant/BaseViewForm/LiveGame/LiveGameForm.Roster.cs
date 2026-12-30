using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.LiveGame;
using GameFlowPhase = LOL_GameAssistant.Domain.LeagueClient.GameFlowPhase;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class LiveGameForm
    {
        /// <summary>
        /// 刷新对局信息；<paramref name="force"/> 为 true 时重新评估公告状态，兼容的卡片仍原地更新。
        /// </summary>
        public Task AddView(bool force = false) => _roster.RefreshAsync(force, LoadCurrentPhaseAsync,
            () => !IsDisposed && !Disposing, RuntimeDiagnostics.WriteException,
            Program.GameMain?.GameFlowRevision ?? 0);

        private async Task LoadCurrentPhaseAsync(bool force)
        {
            // 缓存的 gameFlowPhase 只由 WebSocket 事件驱动，而 LCU 订阅时不会补发当前阶段，
            // 所以启动/重连时若已经在大厅或对局中，这个值会停在默认值，
            // 表现就是"点刷新没反应"。用户主动刷新、或当前阶段不可渲染时，主动问一次 LCU。
            var phase = Program.GameMain.gameFlowPhase;
            if (force || !IsRenderablePhase(phase))
            {
                long revision = Program.GameMain.GameFlowRevision;
                string? livePhase = await _lobbyService.GetGameFlowPhaseAsync(Program.GameMain.PhaseToken);
                if (revision != Program.GameMain.GameFlowRevision) return;
                await Program.GameMain.ApplyGameFlowPhaseAsync(livePhase, revision);
                if (IsDisposed || Disposing) return;
                phase = Program.GameMain.gameFlowPhase;
            }

            bool rosterPhase = phase is GameFlowPhase.ChampSelect or GameFlowPhase.InProgress;
            if (rosterPhase)
            {
                NotifyRosterActivity();
                if (!RosterHasConsumer()) return;
            }
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(Program.GameMain.PhaseToken,
                _dataLifetime.Token, rosterPhase ? _rosterInterest.Token : default);
            var token = scope.Token;
            async Task<T> Fresh<T>(Task<T> request)
            {
                var value = await request.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                return value;
            }
            _rosterSnapshots.ObservePhase(phase);
            if (phase == GameFlowPhase.ChampSelect)
            {
                string? draftMembers = _draftMembers;
                var draft = _championSelectService.GetSessionAsync(token);
                LobbySnapshot? gameInfo = _rosterSnapshots.ResolveLobby(await Fresh(ReadPartyLobbyAsync(token)));
                ChampionSelectionSnapshot? selection = _rosterSnapshots.ResolveSelection(await Fresh(draft));
                _visibleRosterIncomplete = draftMembers != _draftMembers || selection == null ||
                    selection.MyTeam.Count == 0 || selection.TheirTeam.Count == 0 ||
                    selection.MyTeam.Concat(selection.TheirTeam).Any(member => string.IsNullOrWhiteSpace(member.Puuid));
                if (selection != null)
                {
                    string? selectionMyPuuid = selection.MyTeam
                        .FirstOrDefault(member => member.CellId == selection.LocalPlayerCellId)?.Puuid;
                    if (string.IsNullOrWhiteSpace(selectionMyPuuid)) selectionMyPuuid = gameInfo?.LocalPlayerPuuid;
                    if (string.IsNullOrWhiteSpace(selectionMyPuuid)) selectionMyPuuid = await Fresh(GetMyPuuidAsync(token));
                    ActiveGameSnapshot? flow = null;
                    // 选人阶段也尝试取得双方的组队标识；失败仍可显示选人阵容。
                    try { flow = await Fresh(_roster.ReadSessionAsync(token)); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch { /* 会话切换时仍可使用大厅信息。 */ }
                    string mode = !string.IsNullOrWhiteSpace(gameInfo?.GameMode)
                        ? gameInfo.GameMode : flow?.GameMode ?? "选人阶段";
                    int queueId = gameInfo?.QueueId is > 0 ? gameInfo.QueueId : flow?.QueueId ?? 0;
                    // Champ select gives allies first, not necessarily blue first.
                    var allies = MapSelectionMembers(selection.MyTeam, flow, gameInfo);
                    var enemies = MapSelectionMembers(selection.TheirTeam, flow, gameInfo);
                    bool? redSide = SelectionOnRedSide(allies, enemies, selectionMyPuuid, flow, gameInfo);
                    RenderTeams(
                        redSide == true ? enemies : allies,
                        redSide == true ? allies : enemies,
                        force,
                        selectionMyPuuid,
                        queueId,
                        mode, sidesKnown: redSide.HasValue);
                    return;
                }

                // 极短暂的选人会话切换期可能拿不到 session，继续用大厅数据兜底展示。
                if (gameInfo == null)
                {
                    lblGameInfo.Text = "未获取到选人阵容";
                    return;
                }

                // 大厅/选人阶段优先取本地成员 puuid，判断我方队伍
                string? myPuuid = string.IsNullOrEmpty(gameInfo.LocalPlayerPuuid)
                    ? await Fresh(GetMyPuuidAsync(token))
                    : gameInfo.LocalPlayerPuuid;
                RenderTeams(
                    gameInfo.Team100,
                    gameInfo.Team200,
                    force,
                    myPuuid,
                    gameInfo.QueueId,
                    gameInfo.GameMode, sidesKnown: gameInfo.IsCustom || gameInfo.Team200.Count > 0);
            }
            else if (phase == GameFlowPhase.Lobby)
            {
                LobbySnapshot? gameInfo = _rosterSnapshots.ResolveLobby(await Fresh(ReadPartyLobbyAsync(token)));
                if (gameInfo == null)
                {
                    lblGameInfo.Text = "未获取到大厅信息";
                    return;
                }

                string? myPuuid = string.IsNullOrEmpty(gameInfo.LocalPlayerPuuid)
                    ? await Fresh(GetMyPuuidAsync(token))
                    : gameInfo.LocalPlayerPuuid;
                RenderTeams(
                    gameInfo.Team100,
                    gameInfo.Team200,
                    force,
                    myPuuid,
                    gameInfo.QueueId,
                    gameInfo.GameMode, sidesKnown: gameInfo.IsCustom || gameInfo.Team200.Count > 0);
            }
            else if (phase == GameFlowPhase.InProgress)
            {
                long generation = ++_rosterRenderGeneration;
                ActiveGameSnapshot? session = _rosterSnapshots.ResolveSession(await Fresh(_roster.ReadSessionAsync(token)));
                if (session == null)
                {
                    lblGameInfo.Text = "未获取到对局信息";
                    return;
                }

                if (_recoveredRoster is { GameId: > 0 } saved && saved.GameId == session.GameId &&
                    VisibleRosterRecovery.Incomplete(session) && !VisibleRosterRecovery.Incomplete(saved))
                    session = saved;
                _visibleRosterIncomplete = VisibleRosterRecovery.Incomplete(session);
                if (!_visibleRosterIncomplete && session.GameId > 0) _recoveredRoster = session;

                Task? partyRecovery = null;
                if (!_partyRecoveryAttempted)
                {
                    _partyRecoveryAttempted = true;
                    partyRecovery = CapturePartyLobbyAsync(Program.GameMain.PhaseToken);
                }
                // Start history reads as soon as the roster is known. Party
                // recovery is enrichment, not a barrier for card rendering.
                if (IsHandleCreated && Program.GameMain.IsLiveGamePageVisible && _lastRenderedPhase != GameFlowPhase.InProgress)
                    _ = PrefetchRosterHistoryAsync(session.TeamOne.Concat(session.TeamTwo)
                        .Where(p => !p.IsBot && !string.IsNullOrWhiteSpace(p.Puuid))
                        .Select(p => p.Puuid).Distinct().ToArray());
                var rosterClock = System.Diagnostics.Stopwatch.GetTimestamp();
                if (Program.GameMain.IsLiveGamePageVisible && !RosterCardsPresent())
                {
                    SetGameInfo(session.GameMode, session.QueueId);
                    lblGameInfo.Text += $" · 蓝方 {session.TeamOne.Count} 人 / 红方 {session.TeamTwo.Count} 人 · 正在确认对局信息…";
                }
                var identity = GetMyPuuidAsync(token);
                string liveGameMode = string.IsNullOrWhiteSpace(session.GameMode)
                    ? await Fresh(_services.LiveClientGameStateService.GetGameModeAsync(token)) ?? "" : "";
                string currentMode = string.IsNullOrWhiteSpace(liveGameMode) ? session.GameMode : liveGameMode;
                long revisionAtRender = Program.GameMain.GameFlowRevision;
                // 身份与可选模式补充并行，游戏会话已有模式时无需访问实时端点。
                string? myPuuid = await Fresh(identity);
                RenderTeams(
                    session.TeamOne,
                    session.TeamTwo,
                    force,
                    myPuuid,
                    session.QueueId,
                    currentMode);
                if (RuntimeDiagnostics.Enabled)
                    RuntimeDiagnostics.Report("对局阵容", "名单已就绪", $"会话到名单 {System.Diagnostics.Stopwatch.GetElapsedTime(rosterClock).TotalMilliseconds:F0} ms");
                if (_visibleRosterIncomplete && Program.GameMain.WantsLiveRosterData)
                {
                    try
                    {
                        using var visible = CancellationTokenSource.CreateLinkedTokenSource(token, _visibleRecoveryLifetime.Token);
                        var repaired = await RecoverVisibleRosterAsync(session, myPuuid, visible.Token);
                        if (visible.IsCancellationRequested) return;
                        if (repaired != null && !IsDisposed && revisionAtRender == Program.GameMain.GameFlowRevision)
                        {
                            session = repaired;
                            RuntimeDiagnostics.Report("对局阵容补齐", "使用局内已公开身份",
                                $"蓝方可查 {repaired.TeamOne.Count(p => !p.IsBot && !string.IsNullOrWhiteSpace(p.Puuid))} · 红方可查 {repaired.TeamTwo.Count(p => !p.IsBot && !string.IsNullOrWhiteSpace(p.Puuid))}");
                            _recoveredRoster = repaired;
                            _visibleRosterIncomplete = VisibleRosterRecovery.Incomplete(repaired);
                            RenderTeams(repaired.TeamOne, repaired.TeamTwo, false, myPuuid, repaired.QueueId, currentMode);
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException) { /* the visible page no longer needs this fallback */ }
                    catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
                }
                if (partyRecovery != null)
                    _ = EnrichWhenPartyReadyAsync();

                async Task EnrichWhenPartyReadyAsync()
                {
                    try
                    {
                        await partyRecovery;
                        if (!IsDisposed && !token.IsCancellationRequested && generation == _rosterRenderGeneration &&
                            revisionAtRender == Program.GameMain.GameFlowRevision)
                            RenderTeams(session.TeamOne, session.TeamTwo, false, myPuuid, session.QueueId, currentMode);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
                }
            }
            else
            {
                // 当前阶段拿不到阵容（匹配中、结算中、空闲等）。
                // 至少要给出阶段提示，否则点了刷新界面毫无变化，看起来就像按钮坏了。
                if (panelTeam1.Controls.Count == 0 && panelTeam2.Controls.Count == 0)
                {
                    lblGameInfo.Text = $"{phase.GetChineseName()} · 当前阶段暂无对局数据";
                }
            }
        }

        /// <summary>
        /// 该阶段能否拿到阵容数据（其余阶段如匹配中/结算中/空闲都取不到）。
        /// </summary>
        private static bool IsRenderablePhase(GameFlowPhase phase) =>
            phase is GameFlowPhase.Lobby or GameFlowPhase.ChampSelect or GameFlowPhase.InProgress;

        // 选人列表只有相对敌我。普通大厅的 Team100 可能只是组队成员，不能据此判断蓝方。
        internal static bool? SelectionOnRedSide(IReadOnlyList<GameTeamMember> allies,
            IReadOnlyList<GameTeamMember> enemies, string? self, ActiveGameSnapshot? flow, LobbySnapshot? lobby)
        {
            var ours = allies.Select(m => m.Puuid).Append(self ?? "").Where(p => !string.IsNullOrWhiteSpace(p)).ToHashSet();
            var theirs = enemies.Select(m => m.Puuid).Where(p => !string.IsNullOrWhiteSpace(p)).ToHashSet();
            bool? Check(IReadOnlyList<GameTeamMember> blue, IReadOnlyList<GameTeamMember> red)
            {
                bool onBlue = blue.Any(m => ours.Contains(m.Puuid)) || red.Any(m => theirs.Contains(m.Puuid));
                bool onRed = red.Any(m => ours.Contains(m.Puuid)) || blue.Any(m => theirs.Contains(m.Puuid));
                return onBlue == onRed ? null : onRed;
            }
            if (flow != null && Check(flow.TeamOne, flow.TeamTwo) is bool known) return known;
            return lobby != null && (lobby.IsCustom || lobby.Team200.Count > 0)
                ? Check(lobby.Team100, lobby.Team200) : null;
        }

        /// <summary>将选人阶段成员转换为队伍展示所需的身份信息。</summary>
        private static IReadOnlyList<GameTeamMember> MapSelectionMembers(
            IReadOnlyList<ChampionSelectionMember> members,
            ActiveGameSnapshot? flow,
            LobbySnapshot? lobby)
        {
            var flowByPuuid = (flow?.TeamOne ?? Array.Empty<GameTeamMember>())
                .Concat(flow?.TeamTwo ?? Array.Empty<GameTeamMember>())
                .Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                .DistinctBy(member => member.Puuid, StringComparer.Ordinal)
                .ToDictionary(member => member.Puuid, StringComparer.Ordinal);
            var lobbyByPuuid = (lobby?.PartyMembers ?? Array.Empty<GameTeamMember>())
                .Concat(lobby?.Team100 ?? Array.Empty<GameTeamMember>())
                .Concat(lobby?.Team200 ?? Array.Empty<GameTeamMember>())
                .Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                .DistinctBy(member => member.Puuid, StringComparer.Ordinal)
                .ToDictionary(member => member.Puuid, StringComparer.Ordinal);

            return members.OrderBy(member => member.CellId).Select(member =>
            {
                string puuid = member.Puuid ?? "";
                flowByPuuid.TryGetValue(puuid, out GameTeamMember? flowMember);
                lobbyByPuuid.TryGetValue(puuid, out GameTeamMember? lobbyMember);
                return new GameTeamMember
                {
                    Puuid = puuid,
                    SummonerName = !string.IsNullOrWhiteSpace(flowMember?.SummonerName)
                        ? flowMember.SummonerName
                        : string.IsNullOrWhiteSpace(puuid) ? $"玩家 {member.CellId}" : "加载玩家信息…",
                    ChampionId = member.ChampionId,
                    Position = member.AssignedPosition,
                    PartyId = !string.IsNullOrWhiteSpace(flowMember?.PartyId)
                        ? flowMember.PartyId : lobbyMember?.PartyId ?? "",
                    TeamParticipantId = flowMember?.TeamParticipantId ?? 0
                };
            }).ToArray();
        }

        /// <summary>
        /// 获取当前登录召唤师的 puuid（带缓存，用于判断队友/对手）。
        /// </summary>
        private async Task<ActiveGameSnapshot?> RecoverVisibleRosterAsync(ActiveGameSnapshot session,
            string? self, CancellationToken token)
        {
            if (VisibleRosterRecovery.SplitRiotId(_myRiotId) == null && !string.IsNullOrWhiteSpace(self))
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    var account = await _playerProfileService.GetCurrentAsync(wait.Token).WaitAsync(wait.Token);
                    if (account?.Puuid == self) _myRiotId = account.RiotId;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
            }
            if (!Program.GameMain.WantsLiveRosterData || session.GameId <= 0 ||
                VisibleRosterRecovery.SplitRiotId(_myRiotId) == null) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(7));
            try
            {
                var scoreboard = await _services.LiveClientGameStateService.GetScoreboardAsync(deadline.Token)
                    .WaitAsync(deadline.Token);
                if (scoreboard == null || !Program.GameMain.WantsLiveRosterData) return null;
                return await VisibleRosterRecovery.ResolveAsync(session, self, _myRiotId, scoreboard,
                    _playerProfileService, deadline.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        }

        private async Task<string?> GetMyPuuidAsync(CancellationToken token = default)
        {
            if (!string.IsNullOrEmpty(_myPuuid)) return _myPuuid;
            try
            {
                var player = await _playerProfileService.GetCurrentAsync(token);
                token.ThrowIfCancellationRequested();
                _myPuuid = player?.Puuid;
                _myRiotId = player?.RiotId;
            }
            catch
            {
                // 获取失败时按未知队伍处理，不阻塞对局展示
            }
            return _myPuuid;
        }

        private Task PrefetchRosterHistoryAsync(string[] players, bool includeProfiles = false)
        {
            if (!RosterHasConsumer()) return Task.CompletedTask;
            NotifyRosterActivity();
            var phaseToken = Program.GameMain.PhaseToken;
            var lifetime = _dataLifetime.Token;
            var interest = _rosterInterest.Token;
            var session = PlayerHistorySession.Current.Capture();
            return Task.Run(async () =>
            {
                using var scope = CancellationTokenSource.CreateLinkedTokenSource(phaseToken, lifetime, interest, session.Token);
                try
                {
                    if (session.Key != PlayerHistorySession.Key) return;
                    var histories = Task.WhenAll(players.Select(puuid => PlayerHistoryRepository.For(_matchHistoryService)
                        .GetBatchAsync(puuid, scope.Token, limit: MatchDataPolicy.LiveSummaryLimit)));
                    await Task.WhenAll(histories, includeProfiles ? PrefetchProfilesAsync(players, scope.Token) : Task.CompletedTask);
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
            });
        }

        private Task PrefetchProfilesAsync(string[] players, CancellationToken token) =>
            Parallel.ForEachAsync(players, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token },
                async (puuid, cancellation) =>
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    timeout.CancelAfter(MatchDataPolicy.SmallRequestTimeout);
                    try
                    {
                        if (_playerProfileService is CachedPlayerProfileService profiles)
                            await profiles.GetRecentAsync(puuid, timeout.Token);
                        if (_services.RankedStatsService is CachedRankedStatsService ranks)
                            await ranks.GetRecentAsync(puuid, timeout.Token);
                    }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
                    catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
                });

        internal Task LoadPlayerCardsConcurrentlyAsync() => Task.WhenAll(panelTeam1.Controls.OfType<LivePlayerForm>()
            .Concat(panelTeam2.Controls.OfType<LivePlayerForm>()).Select(card => card.EnsureDataLoadedAsync()));
    }
}
