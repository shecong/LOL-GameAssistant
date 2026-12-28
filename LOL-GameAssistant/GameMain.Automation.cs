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
        // 手机端手动处理 ReadyCheck 时，同步停掉本轮自动接受。取消排队后避免刚回大厅又自动排队。
        private Task<bool> BeforeCompanionMatchAsync(string action, long revision, CancellationToken token) =>
            InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || revision != GameFlowRevision || _connectionLost) return false;
                if (action is "match.accept" or "match.decline")
                {
                    if (_readyCheckDeclinedByUser) return false;
                    CancelAutoAccept();
                    if (action == "match.decline") _readyCheckDeclinedByUser = true;
                }
                _lastAutoMatchAttempt = DateTimeOffset.UtcNow;
                return true;
            }, token);

        /// <summary>根据持久化延迟范围安排一次自动接受；同一轮 Ready Check 不重复排队。</summary>
        internal void ResumeAutomations()
        {
            _live.Automation.Resume();
            if (gameFlowPhase == GameFlowPhase.ReadyCheck) ScheduleAutoAccept();
            if (gameFlowPhase == GameFlowPhase.ChampSelect)
            {
                _work.Stop(GameWork.DraftActions);
                _autoActionStartedForChampSelect = false;
                _work.Start(GameWork.DraftActions, PhaseToken, AutoBanPickLoopAsync);
            }
            if (gameFlowPhase == GameFlowPhase.Lobby) _ = TryAutoMatchAsync();
            if (gameFlowPhase is GameFlowPhase.EndOfGame or GameFlowPhase.WaitingForStats)
                _ = _postGame.FinishAsync(_windowLifetime.Token, resume: true);
        }

        private void ScheduleAutoAccept()
        {
            if (_readyCheckDeclinedByUser || _autoAcceptCts != null) return;

            AssistantSettings config = _settingsStore.Load();
            if (_live.Automation.IsPaused || !config.AutoAccept) return;

            _autoAcceptCts = new CancellationTokenSource();
            _ = AcceptReadyCheckAfterDelayAsync(config, _autoAcceptCts);
        }

        /// <summary>等待配置的延迟后接受匹配确认，并响应取消信号。</summary>
        private async Task AcceptReadyCheckAfterDelayAsync(AssistantSettings config, CancellationTokenSource source)
        {
            try
            {
                int min = Math.Max(0, config.AutoAcceptDelayMinMilliseconds);
                int max = Math.Max(min, config.AutoAcceptDelayMaxMilliseconds);
                int delay = min == max ? min : Random.Shared.Next(min, max + 1);
                if (delay > 0)
                    await Task.Delay(delay, source.Token).ConfigureAwait(true);

                if (_live.Automation.IsPaused || source.Token.IsCancellationRequested || _readyCheckDeclinedByUser ||
                    gameFlowPhase != GameFlowPhase.ReadyCheck)
                {
                    return;
                }

                await _lobbyService.AcceptReadyCheckAsync(source.Token).ConfigureAwait(true);
                AddInfoMessage(delay > 0 ? $"已延迟 {delay}ms 自动接受对局" : "已自动接受对局");
            }
            catch (OperationCanceledException)
            {
                // 阶段结束、用户拒绝或应用关闭时，取消本轮延迟是预期行为。
            }
            catch (Exception ex)
            {
                RuntimeDiagnostics.Report("自动接受", "执行失败", ex.Message);
                AddInfoMessage($"自动接受失败：{ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_autoAcceptCts, source))
                {
                    _autoAcceptCts.Dispose();
                    _autoAcceptCts = null;
                }
            }
        }

        /// <summary>取消尚未执行的自动接受任务。</summary>
        private void CancelAutoAccept()
        {
            CancellationTokenSource? source = _autoAcceptCts;
            _autoAcceptCts = null;
            source?.Cancel();
            source?.Dispose();
        }

        /// <summary>
        /// 选人阶段后台处理自动禁用和自动选用英雄。
        /// 禁用和选用分别快速轮询，避免错过各自的短暂动作窗口。
        /// </summary>
        private async Task AutoBanPickLoopAsync(CancellationToken token)
        {
            if (_live.Automation.IsPaused || _autoActionStartedForChampSelect) return;
            _autoActionStartedForChampSelect = true;

            try
            {
                // 读取持久化配置（避免设置页未打开时读取到内存默认值）
                var config = _settingsStore.Load();
                bool autoBanEnabled = config.AutoBan;
                bool autoPickEnabled = config.AutoPick;
                var cachedBanIds = ResolveChampionIds(config.BanChampions);
                var cachedPickIds = ResolveChampionIds(config.PickChampions);

                // 自动抢英雄立即开始，独立于自动禁用循环。
                Task pickTask = autoPickEnabled && cachedPickIds.Count > 0
                    ? AutoPickFastLoopAsync(cachedPickIds, config, token)
                    : Task.CompletedTask;

                // 禁用窗口通常很短，快速检查直到首次成功；成功后不再重复提交。
                while (!_live.Automation.IsPaused && autoBanEnabled && cachedBanIds.Count > 0 &&
                       gameFlowPhase == GameFlowPhase.ChampSelect && !token.IsCancellationRequested)
                {
                    try
                    {
                        if (await _championSelectService.AutoBanAsync(cachedBanIds, token))
                        {
                            AddInfoMessage("自动禁用英雄成功");
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        RuntimeDiagnostics.Report("自动禁英雄", "重试中", ex.Message);
                    }

                    await Task.Delay(
                        TimeSpan.FromMilliseconds(250),
                        token).ConfigureAwait(false);
                }

                // 等待快速抢英雄任务正常收尾，避免留下未观察的后台任务。
                await pickTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 窗体关闭时正常取消
            }
            catch (Exception ex)
            {
                RuntimeDiagnostics.Report("自动禁选英雄", "失败", ex.Message);
                AddInfoMessage($"自动禁选英雄失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 快速尝试自动选英雄：首次立即请求，选人动作尚未生成时每 100ms 重试一次。
        /// </summary>
        private async Task AutoPickFastLoopAsync(
            List<int> pickChampionIds,
            AssistantSettings config,
            CancellationToken token)
        {
            const int RetryDelayMilliseconds = 100;

            while (!_live.Automation.IsPaused && gameFlowPhase == GameFlowPhase.ChampSelect && !token.IsCancellationRequested)
            {
                try
                {
                    if (_live.Automation.IsPaused) return;
                    if (config.SkipAutoPickOnFill && await ShouldSkipAutoPickForFillAsync(token))
                    {
                        AddInfoMessage("检测到补位，已跳过自动选人");
                        return;
                    }
                    if (await _championSelectService.AutoPickAsync(
                        pickChampionIds,
                        lockIn: !config.AutoPickPreselectOnly,
                        cancellationToken: token))
                    {
                        AddInfoMessage(config.AutoPickPreselectOnly ? "已自动预选英雄" : "自动选用英雄成功");
                        return;
                    }
                }
                catch
                {
                    // 选人会话尚未准备好时静默重试，不影响自动抢英雄流程。
                }

                await Task.Delay(RetryDelayMilliseconds, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 仅在客户端同时给出偏好分路和实际分路时判定补位；信息缺失时继续自动选人，
        /// 避免在没有分路概念的模式误跳过。
        /// </summary>
        private async Task<bool> ShouldSkipAutoPickForFillAsync(CancellationToken cancellationToken)
        {
            ChampionSelectionSnapshot? selection = await _championSelectService.GetSessionAsync(cancellationToken);
            if (selection == null) return false;

            var me = selection.MyTeam.FirstOrDefault(member => member.CellId == selection.LocalPlayerCellId);
            if (me?.IsAutofilled == true) return true;
            LobbySnapshot? lobby = await _lobbyService.GetLobbyAsync(cancellationToken);
            if (lobby == null) return false;
            string assigned = NormalizePosition(me?.AssignedPosition);
            string primary = NormalizePosition(lobby.LocalPrimaryPosition);
            string secondary = NormalizePosition(lobby.LocalSecondaryPosition);
            if (string.IsNullOrEmpty(assigned) || string.IsNullOrEmpty(primary)) return false;

            return !string.Equals(assigned, primary, StringComparison.Ordinal) &&
                   !string.IsNullOrEmpty(secondary) &&
                   !string.Equals(assigned, secondary, StringComparison.Ordinal);
        }

        /// <summary>将分路别名归一化，供方案选择和推荐匹配使用。</summary>
        private static string NormalizePosition(string? position) => position?.Trim().ToUpperInvariant() switch
        {
            "TOP" => "TOP",
            "JUNGLE" or "JNG" => "JUNGLE",
            "MIDDLE" or "MID" => "MIDDLE",
            "BOTTOM" or "BOT" or "ADC" => "BOTTOM",
            "UTILITY" or "SUPPORT" or "SUP" => "UTILITY",
            _ => ""
        };

        /// <summary>
        /// 把设置中的英雄名列表转换为英雄 ID 列表。
        /// </summary>
        private List<int> ResolveChampionIds(List<string> names)
        {
            return names
                .Select(_match.ChampionCatalog.FindIdByDisplayName)
                .OfType<int>()
                .ToList();
        }

        /// <summary>
        /// 选人期间检查当前预选或已选英雄。自动配置和同英雄去重由 CoachForm 管理，
        /// 使该功能不依赖用户是否正停留在智能建议页。
        /// </summary>
        private void StartOpggChampSelectMonitor()
        {
            StopOpggChampSelectMonitor();
            coachForm.ResetOpggChampSelectPrompt();
            _lastAramBenchPoll = DateTimeOffset.MinValue;
            _lastAramBenchSwapKey = "";
            _work.Start(GameWork.DraftBuild, PhaseToken, MonitorOpggChampSelectAsync);
            RuntimeDiagnostics.Report("OP.GG 选人推荐", "监测中", "已进入选人阶段，开始检测预选或已选英雄");
        }

        /// <summary>停止选人阶段的推荐监控并取消等待任务。</summary>
        private void StopOpggChampSelectMonitor()
        {
            _work.Stop(GameWork.DraftBuild);
            coachForm.ResetOpggChampSelectPrompt();
        }

        /// <summary>跟踪选人阶段变化，在英雄或场景变化后触发推荐流程。</summary>
        private async Task MonitorOpggChampSelectAsync(CancellationToken cancellationToken)
        {
            while (gameFlowPhase == GameFlowPhase.ChampSelect && !cancellationToken.IsCancellationRequested)
            {
                // 异常只在单次轮询内消化：写在循环外的话，一次偶发失败会让整个选人阶段
                // 再也不提示 OP.GG，而界面上没有任何反馈。
                try
                {
                    await _skinTools.ObserveChampionSelectionAsync(await _championSelectService.GetSessionAsync(cancellationToken), cancellationToken);
                    AssistantSettings buildSettings = _settingsStore.Load();
                    // 手动推荐仅在有需求时采集上下文。自动配置始终跟随选人，不受页面或模式限制。
                    if (buildSettings.AutoApplyRuneBuild ||
                        buildSettings.OpggBuildAssistantEnabled && coachForm.CanPrepareBuilds(HighPerformanceEnabled))
                        await coachForm.PromptOpggBuildIfNeededAsync(cancellationToken);
                    if (buildSettings.AutoSwapAramBench &&
                        DateTimeOffset.UtcNow - _lastAramBenchPoll >= TimeSpan.FromSeconds(1))
                    {
                        _lastAramBenchPoll = DateTimeOffset.UtcNow;
                        await TryAutoSwapAramBenchAsync(buildSettings, cancellationToken);
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(550), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // 选人结束、离开客户端或关闭主窗口时正常停止。
                    break;
                }
                catch (Exception ex)
                {
                    RuntimeDiagnostics.Report("OP.GG 选人推荐", "监测失败", ex.Message);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>按已配置的英雄优先级尝试交换大乱斗备选英雄。</summary>
        private async Task TryAutoSwapAramBenchAsync(AssistantSettings settings, CancellationToken cancellationToken)
        {
            if (_live.Automation.IsPaused) return;
            int[] priority = ResolveChampionIds(settings.AramBenchPriorityChampions).Distinct().ToArray();
            if (priority.Length == 0) return;
            LobbySnapshot? lobby = await _lobbyService.GetLobbyAsync(cancellationToken);
            ActiveGameSnapshot? game = lobby == null || (lobby.QueueId == 0 && string.IsNullOrWhiteSpace(lobby.GameMode))
                ? await _lobbyService.GetCurrentSessionAsync(cancellationToken) : null;
            string mode = lobby?.GameMode ?? game?.GameMode ?? "";
            int queueId = lobby?.QueueId ?? game?.QueueId ?? 0;
            if (queueId is not (450 or 2400 or 3270) &&
                !string.Equals(mode, "ARAM", StringComparison.OrdinalIgnoreCase) &&
                !mode.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase)) return;
            ChampionSelectionSnapshot? selection = await _championSelectService.GetSessionAsync(cancellationToken);
            if (selection == null || selection.BenchChampionIds.Count == 0) return;
            int current = selection.MyTeam.FirstOrDefault(member =>
                member.CellId == selection.LocalPlayerCellId)?.ChampionId ?? 0;
            if (current <= 0) return;
            int? target = AramBenchPriorityResolver.Choose(current, selection.BenchChampionIds, priority);
            if (_live.Automation.IsPaused) return;
            if (!target.HasValue) return;
            string attemptKey = $"{current}:{target.Value}";
            if (attemptKey == _lastAramBenchSwapKey &&
                DateTimeOffset.UtcNow - _lastAramBenchSwapAttempt < TimeSpan.FromSeconds(3)) return;
            _lastAramBenchSwapKey = attemptKey;
            _lastAramBenchSwapAttempt = DateTimeOffset.UtcNow;
            ClientFeatureResult result = await _clientFeatureService.SwapAramBenchAsync(target.Value, cancellationToken);
            if (result.Succeeded) AddInfoMessage($"大乱斗优先英雄：已从 {current} 交换为 {target.Value}");
            else RuntimeDiagnostics.Report("大乱斗自动交换", "失败", result.Message);
        }
    }
}
