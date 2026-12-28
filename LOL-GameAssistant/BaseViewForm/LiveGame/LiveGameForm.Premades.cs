using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using Panel = AntdUI.Panel;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class LiveGameForm
    {
        /// <summary>
        /// 将本局房间标识的分组结果应用到表头与玩家卡片。
        /// </summary>
        private void ApplyPremadeResult(CurrentPartyDetectionResult detection)
        {
            _currentPartyDetection = detection;
            detection = detection.WithHistoryFallback(_historyParties);
            PremadeDetectionResult result = detection.Groups;
            lblTeamTitle1.Text = _teamTitleBase1;
            lblTeamTitle2.Text = _teamTitleBase2;

            SetTeamQueueTag(_teamQueueTag1, detection.GetTeamStatus(0), detection.GetTeamDetail(0));
            SetTeamQueueTag(_teamQueueTag2, detection.GetTeamStatus(1), detection.GetTeamDetail(1));

            ApplyPremadeToPanel(panelTeam1, result);
            ApplyPremadeToPanel(panelTeam2, result);
        }

        /// <summary>重置历史同队关系推断状态。</summary>
        private void ResetHistoryParties()
        {
            _historyPartyCancellation?.Cancel();
            _historyPartyCancellation?.Dispose();
            _historyPartyCancellation = null;
            _historyPartyTask = Task.CompletedTask;
            _historyPartySignature = "";
            _historyParties = new([]);
        }

        /// <summary>当前组队数据不足时启动历史战绩推断。</summary>
        private void StartHistoryPartyFallback(IReadOnlyList<GameTeamMember> blue, IReadOnlyList<GameTeamMember> red)
        {
            if (_currentPartyDetection == null) return;
            if (Program.GameMain.gameFlowPhase is not (GameFlowPhase.ChampSelect or GameFlowPhase.InProgress)) return;
            var teamOne = _currentPartyDetection.NeedsHistoryFallback(0)
                ? blue.Where(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid)).Select(member => new TeamMemberIdentity(member.Puuid, member.SummonerName)).ToArray() : [];
            var teamTwo = _currentPartyDetection.NeedsHistoryFallback(1)
                ? red.Where(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid)).Select(member => new TeamMemberIdentity(member.Puuid, member.SummonerName)).ToArray() : [];
            if (teamOne.Length < 2) teamOne = [];
            if (teamTwo.Length < 2) teamTwo = [];
            string signature = $"{Program.GameMain.gameFlowPhase}:blue:{string.Join(",", teamOne.Select(player => player.Puuid).Order())}|red:{string.Join(",", teamTwo.Select(player => player.Puuid).Order())}";
            if (signature == _historyPartySignature) return;
            ResetHistoryParties();
            _historyPartySignature = signature;
            ApplyPremadeResult(_currentPartyDetection);
            if (teamOne.Length == 0 && teamTwo.Length == 0) return;
            _historyPartyCancellation = new CancellationTokenSource();
            _historyPartyTask = DetectHistoryPartiesAsync(signature, teamOne, teamTwo, _historyPartyCancellation.Token);
        }

        /// <summary>从近期战绩推断可能的同队关系。</summary>
        private async Task DetectHistoryPartiesAsync(string signature, IReadOnlyList<TeamMemberIdentity> blue,
            IReadOnlyList<TeamMemberIdentity> red, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _services.PremadeDetectionService.DetectLiveAsync(blue, red, cancellationToken);
                if (IsDisposed || cancellationToken.IsCancellationRequested || signature != _historyPartySignature) return;
                _historyParties = result;
                if (_currentPartyDetection != null) ApplyPremadeResult(_currentPartyDetection);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { RuntimeDiagnostics.Report("疑似开黑检测", "未完成", ex.Message); }
        }

        /// <summary>
        /// 给单个队伍面板中的卡片设置/清除开黑标记。
        /// </summary>
        private static void ApplyPremadeToPanel(
            Control panel,
            PremadeDetectionResult result)
        {
            foreach (Control card in panel.Controls)
            {
                if (card is not LivePlayerForm player || player.Puuid == null) continue;
                var group = result.GroupByPuuid.GetValueOrDefault(player.Puuid);
                player.SetPremadeGroup(group?.Index, group?.Names?.ToList(), group?.IsInferred ?? false);
            }
        }
    }
}
