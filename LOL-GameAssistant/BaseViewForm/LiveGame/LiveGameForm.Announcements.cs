using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LiveGame;
using LOL_GameAssistant.Infrastructure.Pengu;
using GameFlowPhase = LOL_GameAssistant.Domain.LeagueClient.GameFlowPhase;
using Panel = AntdUI.Panel;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class LiveGameForm
    {
        /// <summary>
        /// 按当前选人阵容建立一次性公告的等待清单，只登记我方玩家：
        /// 敌方战绩照常显示在卡片上，但不参与公告汇总，公告也不再等他们。
        /// 阵容未变时保留已完成结果，强制刷新不会重复发送；阵容变更时才丢弃上一套结果。
        /// </summary>
        private void PrepareChampSelectAssessments(
            string signature,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team1,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team2,
            string? myPuuid)
        {
            bool enabled = Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect &&
                _settings.Load().ChampSelectKdaAnnouncementEnabled;
            if (!enabled)
            {
                ResetChampSelectAssessments();
                return;
            }

            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> allyTeam =
                myPuuid != null && team1.Any(member => member.Puuid == myPuuid)
                    ? team1
                    : myPuuid != null && team2.Any(member => member.Puuid == myPuuid)
                        ? team2
                        : Enumerable.Empty<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)>();

            var allies = allyTeam.ToArray();
            if (string.Equals(signature, _champSelectAssessmentSignature, StringComparison.Ordinal))
            {
                // 换楼只更新楼层，不清空已完成评估，也不重复发送。
                _champSelectAssessmentOrder.Clear();
                _champSelectAssessmentOrder.AddRange(allies.Select(member => member.Puuid));
                return;
            }
            ResetChampSelectAssessments();
            _champSelectAssessmentOrder.AddRange(allies.Select(member => member.Puuid));
            _champSelectAssessmentSignature = signature;
            foreach (string puuid in allies
                         .Where(member => !member.IsBot)
                         .Select(member => member.Puuid)
                         .Where(puuid => !string.IsNullOrWhiteSpace(puuid)))
            {
                _expectedChampSelectAssessmentPuuids.Add(puuid);
            }
        }

        /// <summary>切换选人阶段时取消待发送任务并重置本局发送状态。</summary>
        internal void OnChampionSelectPhaseChanged(bool active)
        {
            if (_champSelectPhaseActive == active) return;
            _champSelectPhaseActive = active;
            _champSelectAnnouncementDelivery = new();
            ResetChampSelectAssessments();
            if (active) TrySendChampSelectKdaAnnouncement();
        }

        /// <summary>清理阵容结果并取消旧阵容的等待，保留本次选人已发送标记。</summary>
        private void ResetChampSelectAssessments()
        {
            _champSelectAnnouncementLifetime.Cancel();
            _champSelectAnnouncementLifetime.Dispose();
            _champSelectAnnouncementLifetime = new();
            if (!_champSelectAnnouncementDelivery.IsSent)
                _champSelectAnnouncementDelivery = new();
            _champSelectAssessments.Clear();
            _champSelectAssessmentOrder.Clear();
            _expectedChampSelectAssessmentPuuids.Clear();
            _champSelectAssessmentSignature = "";
        }

        /// <summary>准备本局玩家表现评估的数据和发送状态。</summary>
        private void PrepareGameAssessments(
            string signature,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team1,
            IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team2)
        {
            bool enabled = Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress;
            if (!enabled)
            {
                ResetGameAssessments();
                return;
            }
            if (!_kda.RosterToken.IsCancellationRequested && string.Equals(signature, _gameAssessmentSignature, StringComparison.Ordinal))
            {
                // 强制重建卡片时同步位置，保留评估与公告状态，小键盘仍对应当前卡片顺序。
                _gameAssessmentRoster.Clear();
                _expectedGameAssessmentPuuids.Clear();
                foreach (var member in team1) AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "蓝方");
                foreach (var member in team2) AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "红方");
                ScheduleGameKda();
                return;
            }

            ClearAssessmentData();
            _kda.Begin(Program.GameMain.PhaseToken);
            _gameAssessmentSignature = signature;
            foreach (var member in team1)
                AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "蓝方");
            foreach (var member in team2)
                AddGameAssessmentPlayer(member.Puuid, member.Name, member.IsBot, "红方");
            ScheduleGameKda();
        }

        /// <summary>将一名玩家加入本局评估集合。</summary>
        private void AddGameAssessmentPlayer(string puuid, string name, bool isBot, string team)
        {
            puuid ??= "";
            _gameAssessmentRoster.Add((puuid, name ?? "未知玩家", team));
            if (!isBot && !string.IsNullOrWhiteSpace(puuid))
                _expectedGameAssessmentPuuids.Add(puuid);
        }

        /// <summary>清空本局评估缓存及相关发送标记。</summary>
        private void ResetGameAssessments()
        {
            _kda.Reset();
            ClearAssessmentData();
        }

        private void ClearAssessmentData()
        {
            _gameAssessments.Clear();
            _expectedGameAssessmentPuuids.Clear();
            _gameAssessmentRoster.Clear();
            _gameAssessmentSignature = "";
        }

        private void ScheduleGameKda()
        {
            if (_gameAssessmentRoster.Count == 0) return;
            if (_expectedGameAssessmentPuuids.All(_gameAssessments.ContainsKey)) _kda.MarkReady();
            if (!_settings.ReadRuntime().GameKdaAnnouncementEnabled) return;
            _ = _kda.ScheduleAsync(SendGameKdaAnnouncement, e => RuntimeDiagnostics.WriteException(e));
        }

        /// <summary>接收玩家近期表现结果并更新本局评估状态。</summary>
        private void OnPlayerRecentPerformanceReady(object? sender, PlayerRecentPerformanceEventArgs result)
        {
            if (IsDisposed) return;
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect && _visualStatisticsPlayers.Contains(result.Puuid))
            {
                _visualStatistics[result.Puuid] = PenguPlayerStatistic.FromAssessment(result.Assessment);
                PublishVisualStatistics();
            }
            if (Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress)
            {
                if (!_expectedGameAssessmentPuuids.Contains(result.Puuid)) return;
                _gameAssessments[result.Puuid] = result;
                if (_expectedGameAssessmentPuuids.All(puuid => _gameAssessments.ContainsKey(puuid)))
                    _kda.MarkReady();
                return;
            }
            if (_champSelectAnnouncementDelivery.IsSent || Program.GameMain.gameFlowPhase != GameFlowPhase.ChampSelect ||
                !_expectedChampSelectAssessmentPuuids.Contains(result.Puuid)) return;

            _champSelectAssessments[result.Puuid] = result;
            TrySendChampSelectKdaAnnouncement();
        }

        internal bool AreChampSelectAssessmentsReady =>
            _expectedChampSelectAssessmentPuuids.Count > 0 &&
            _expectedChampSelectAssessmentPuuids.All(puuid =>
                _champSelectAssessments.GetValueOrDefault(puuid)?.Assessment != null);

        private void TrySendChampSelectKdaAnnouncement()
        {
            if (IsDisposed || !_champSelectPhaseActive || _champSelectAnnouncementDelivery.IsSent ||
                !AreChampSelectAssessmentsReady || Program.GameMain?.gameFlowPhase != GameFlowPhase.ChampSelect) return;
            var token = _champSelectAnnouncementLifetime.Token;
            _ = _champSelectAnnouncementDelivery.SendAsync(
                SendChampSelectKdaAnnouncementAsync,
                () => !IsDisposed && _champSelectPhaseActive && AreChampSelectAssessmentsReady &&
                    Program.GameMain?.gameFlowPhase == GameFlowPhase.ChampSelect &&
                    _settings.Load().ChampSelectKdaAnnouncementEnabled,
                token);
        }

        /// <summary>启动游戏内逐人 KDA 测评发送。</summary>
        private Task SendGameKdaAnnouncement(CancellationToken token)
        {
            if (_kda.Sent || _kda.Sending || _gameAssessmentRoster.Count == 0 ||
                Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return Task.CompletedTask;
            var settings = _settings.Load();
            if (!settings.GameKdaAnnouncementEnabled) return Task.CompletedTask;

            _kda.Sending = true;
            return SendGameKdaAnnouncementAsync(_gameAssessmentSignature,
                _kda.Generation, settings, token);
        }

        /// <summary>快捷键主动发送当前双方评估；不受自动公告开关或已发送标记限制。</summary>
        public async Task SendGameKdaManuallyAsync(int? playerSlot = null)
        {
            if (IsDisposed || Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
            long revision = Program.GameMain.GameFlowRevision;
            if (_kda.Sending || _manualKdaRevision == revision)
            {
                Program.GameMain.infoMsg.AddMsg("对局 KDA 正在发送，请稍后再试。");
                return;
            }
            _manualKdaRevision = revision;
            try
            {
                NotifyRosterActivity();
                ShowPendingRoster();
                await SendManualKdaCoreAsync(playerSlot);
            }
            finally
            {
                if (_manualKdaRevision == revision)
                {
                    _manualKdaRevision = null;
                    NotifyRosterActivity();
                }
            }
        }

        private async Task SendManualKdaCoreAsync(int? playerSlot)
        {
            var phase = Program.GameMain.PhaseToken;
            if (_gameAssessmentRoster.Count == 0)
            {
                await AddView();
                if (IsDisposed || phase.IsCancellationRequested || Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress || _kda.Sending) return;
                if (_gameAssessmentRoster.Count == 0)
                {
                    Program.GameMain.infoMsg.AddMsg("阵容尚未就绪，请稍后再按 KDA 快捷键。");
                    return;
                }
            }
            _kda.Sending = true;
            int generation = _kda.Generation;
            var token = _kda.RosterToken;
            try
            {
                int? gameTime = await _services.LiveClientGameStateService.GetGameTimeSecondsAsync(token);
                token.ThrowIfCancellationRequested();
                if (IsDisposed || generation != _kda.Generation ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
                if (gameTime is null or < 5)
                {
                    Program.GameMain.infoMsg.AddMsg("游戏尚未就绪，请进入对局后再按 KDA 快捷键。");
                    return;
                }
                var settings = _settings.Load();
                // A first hotkey press can now be the first roster load. Allow the cards to
                // complete, but never send a delayed message after leaving this match.
                await _kda.WaitAsync(TimeSpan.FromSeconds(4), token);
                if (IsDisposed || generation != _kda.Generation ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
                await WaitForPremadeAnnouncementAsync(token);
                token.ThrowIfCancellationRequested();
                if (IsDisposed || generation != _kda.Generation ||
                    Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress) return;
                IReadOnlyList<string> messages;
                if (playerSlot is int slot)
                {
                    string? message = BuildPlayerKdaMessage(slot);
                    if (message == null)
                    {
                        Program.GameMain.infoMsg.AddMsg("此小键盘位置没有对应玩家，未发送。");
                        return;
                    }
                    messages = BuildPremadeAnnouncementMessages(settings.GameKdaPremadeAnnouncementEnabled, slot).Append(message).ToArray();
                }
                else messages = BuildCurrentGameKdaMessages(settings.GameKdaOnePlayerPerLine);
                var result = await Program.GameMain.SendGameKdaAnnouncementAsync(messages, settings, requireForeground: true, cancellationToken: token);
                token.ThrowIfCancellationRequested();
                if (IsDisposed || generation != _kda.Generation) return;
                if (playerSlot == null && result.SentCount == messages.Count && messages.Count > 0) _kda.Sent = true;
                Program.GameMain.infoMsg.AddMsg($"手动对局 KDA：{result.Message}（{result.SentCount}/{messages.Count} 条）");
                RuntimeDiagnostics.Report("对局 KDA 快捷键", "手动发送", result.Message);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!IsDisposed) Program.GameMain.infoMsg.AddMsg($"手动对局 KDA 未发送：{ex.Message}");
            }
            finally
            {
                if (!IsDisposed && generation == _kda.Generation) _kda.Sending = false;
            }
        }

        /// <summary>组织一名玩家的 KDA 测评消息。</summary>
        internal string? BuildPlayerKdaMessage(int slot)
        {
            if (slot is < 0 or > 9) return null;
            string team = slot < 5 ? "蓝方" : "红方";
            var members = _gameAssessmentRoster.Where(member => member.Team == team).ToArray();
            int position = slot % 5;
            if (position >= members.Length) return null;
            var member = members[position];
            _gameAssessments.TryGetValue(member.Puuid, out var result);
            var player = new GameKdaPlayerSummary(team, result?.DisplayName ?? member.Name, result?.Assessment);
            var custom = _settings.Load().GameKdaCustomRemarks;
            if (result?.Assessment is { } assessment && custom.TryGetValue(assessment.Label.ToString(), out string? remark)
                && !string.IsNullOrWhiteSpace(remark))
                return GameKdaAnnouncementBuilder.BuildSharpPlayer(player, position + 1, custom);
            return GameKdaAnnouncementBuilder.Build([player], lineWidths: LoadChatLineWidths()).Single();
        }

        /// <summary>读取后端保存的聊天行宽校准。</summary>
        private GameChatLineWidths LoadChatLineWidths()
        {
            var settings = _settings.Load();
            return new(settings.GameChatFirstLineWidth, settings.GameChatContinuationLineWidth);
        }

        /// <summary>根据本局玩家集合组织游戏聊天测评消息。</summary>
        private IReadOnlyList<string> BuildCurrentGameKdaMessages(bool onePlayerPerLine)
        {
            var players = _gameAssessmentRoster.Select(member =>
            {
                PlayerRecentPerformanceEventArgs? result = null;
                if (!string.IsNullOrWhiteSpace(member.Puuid))
                    _gameAssessments.TryGetValue(member.Puuid, out result);
                return new GameKdaPlayerSummary(member.Team,
                    result?.DisplayName ?? member.Name, result?.Assessment);
            }).ToArray();
            var messages = BuildPremadeAnnouncementMessages(_settings.Load().GameKdaPremadeAnnouncementEnabled)
                .Concat(GameKdaAnnouncementBuilder.Build(players, onePlayerPerLine, LoadChatLineWidths())).ToArray();
            RuntimeDiagnostics.Report("双方 KDA 文案", "已生成",
                $"蓝方 {players.Count(player => player.Team == "蓝方")} 人，红方 {players.Count(player => player.Team == "红方")} 人，共 {messages.Length} 条；各条字符数 {string.Join(",", messages.Select(message => message.Length))}");
            return messages;
        }

        /// <summary>将逐人 KDA 测评消息交给游戏聊天发送器。</summary>
        private async Task SendGameKdaAnnouncementAsync(string signature, int generation,
            LOL_GameAssistant.Domain.Settings.AssistantSettings settings, CancellationToken token)
        {
            IReadOnlyList<string> messages = [];
            int sentCount = 0;
            try
            {
                while (!IsDisposed && generation == _kda.Generation &&
                       signature == _gameAssessmentSignature &&
                       Program.GameMain.gameFlowPhase == GameFlowPhase.InProgress &&
                       _settings.ReadRuntime().GameKdaAnnouncementEnabled)
                {
                    // InProgress 在加载画面就会出现；实时客户端接口可用后才允许注入聊天按键。
                    int? gameTime = await _services.LiveClientGameStateService.GetGameTimeSecondsAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (gameTime is null or < 5)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), token);
                        continue;
                    }

                    // 等待游戏就绪或前台期间，卡片可能已经补齐战绩；首条发送前重新生成文案。
                    // 部分发送后保持原批次，避免拆分条数变化导致重复或遗漏。
                    if (sentCount == 0)
                    {
                        await WaitForPremadeAnnouncementAsync(token);
                        token.ThrowIfCancellationRequested();
                        if (IsDisposed || generation != _kda.Generation || signature != _gameAssessmentSignature ||
                            Program.GameMain.gameFlowPhase != GameFlowPhase.InProgress ||
                            !_settings.ReadRuntime().GameKdaAnnouncementEnabled) return;
                        messages = BuildCurrentGameKdaMessages(settings.GameKdaOnePlayerPerLine);
                        if (messages.Count == 0) return;
                    }
                    GameShoutSendResult result = await Program.GameMain.SendGameKdaAnnouncementAsync(
                        messages.Skip(sentCount).ToArray(), settings, requireForeground: true, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    if (IsDisposed || generation != _kda.Generation ||
                        signature != _gameAssessmentSignature) return;
                    sentCount += result.SentCount;
                    if (sentCount >= messages.Count)
                    {
                        _kda.Sent = true;
                        Program.GameMain.infoMsg.AddMsg("对局双方近期 KDA 评估已注入游戏聊天；请确认聊天窗口。");
                        RuntimeDiagnostics.Report("对局 KDA 评估", "按键已注入", result.Message);
                        return;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
                if (sentCount > 0 && !IsDisposed && generation == _kda.Generation)
                    Program.GameMain.infoMsg.AddMsg($"对局 KDA 评估已注入 {sentCount}/{messages.Count} 条，对局结束或设置关闭后停止发送。");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (IsDisposed || generation != _kda.Generation) return;
                Program.GameMain.infoMsg.AddMsg($"对局双方近期 KDA 评估未发送：{ex.Message}");
                RuntimeDiagnostics.Report("对局 KDA 评估", "发送失败", ex.Message);
            }
            finally
            {
                if (!IsDisposed && generation == _kda.Generation)
                    _kda.Sending = false;
            }
        }

        /// <summary>组织选人阶段的近期表现测评文本。</summary>
        private string BuildChampSelectKdaAnnouncement(IReadOnlyList<string>? orderedPuuids = null)
        {
            var settings = _settings.Load();
            if (!settings.ChampSelectKdaAnnouncementEnabled) return "";

            var players = (orderedPuuids ?? _champSelectAssessmentOrder)
                .Select((puuid, index) => (Puuid: puuid, Floor: index + 1))
                .Where(member => orderedPuuids != null || _expectedChampSelectAssessmentPuuids.Contains(member.Puuid))
                .Select(member => new ChampSelectKdaPlayerSummary(member.Floor,
                    _champSelectAssessments.GetValueOrDefault(member.Puuid)?.Assessment,
                    _champSelectAssessments.GetValueOrDefault(member.Puuid)?.DisplayName ?? ""));
            return ChampSelectKdaAnnouncementBuilder.Build(players, settings.ChampSelectKdaAnnouncementTemplate);
        }

        /// <summary>将选人阶段测评内容发送到客户端聊天。</summary>
        private async Task<bool> SendChampSelectKdaAnnouncementAsync(CancellationToken token)
        {
            bool CanSend() => !IsDisposed && !token.IsCancellationRequested && _champSelectPhaseActive &&
                AreChampSelectAssessmentsReady &&
                Program.GameMain.gameFlowPhase == GameFlowPhase.ChampSelect &&
                _settings.Load().ChampSelectKdaAnnouncementEnabled &&
                !_services.Automation.IsPaused;
            try
            {
                if (!CanSend()) return false;
                // 战绩齐备并等待四秒后发送，使用已确认的开黑信息。
                var session = await _championSelectService.GetSessionAsync(token);
                if (!CanSend()) return false;
                if (session == null || session.MyTeam.Count == 0)
                {
                    RuntimeDiagnostics.Report("选人 KDA 评估", "等待", "当前阵容尚未确认，等待下一次阵容刷新");
                    return false;
                }
                if (!_expectedChampSelectAssessmentPuuids.SetEquals(session.MyTeam
                    .Where(member => !string.IsNullOrWhiteSpace(member.Puuid))
                    .Select(member => member.Puuid))) return false;
                // 发出前按最新 CellId 重新生成，避免等待聊天会话时换楼导致编号过期。
                string message = BuildChampSelectKdaAnnouncement(session.MyTeam.OrderBy(member => member.CellId)
                    .Select(member => member.Puuid ?? "").ToArray());
                if (string.IsNullOrWhiteSpace(message)) return false;
                message = AddChampSelectPremadeMessages(message, session,
                    _settings.Load().GameKdaPremadeAnnouncementEnabled);
                string signature = _champSelectAssessmentSignature;
                var result = await _services.ChampionSelectChatService.SendAsync(message,
                    () => CanSend() && signature == _champSelectAssessmentSignature, token);
                if (!CanSend()) return result.Succeeded;
                if (result.Succeeded)
                    Program.GameMain.infoMsg.AddMsg("选人近期 KDA 评估已发送到聊天窗口。");
                else
                    RuntimeDiagnostics.Report("选人 KDA 评估", "等待重试", result.Message);
                return result.Succeeded;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception e) { if (CanSend()) RuntimeDiagnostics.Report("选人 KDA 评估", "发送失败", e.Message); return false; }
        }
    }
}
