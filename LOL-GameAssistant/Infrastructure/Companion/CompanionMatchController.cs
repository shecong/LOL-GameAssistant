using LOL.Companion;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Matches;
using Newtonsoft.Json.Linq;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Companion;

// 本机上下文只参与相等性检查，不序列化到网络消息。
internal sealed record MatchContext(long Revision, GameFlowPhase Phase, string Session,
    string Account, string Party, bool CanStart, bool Pending, string Mode)
{
    internal bool IdentityKnown => Account.Length > 0 || Phase is GameFlowPhase.Closed or GameFlowPhase.None;

    public ControlAction[] Actions(bool allowed)
    {
        ControlAction Make(string id, string label, GameFlowPhase expected, string hint, string? blocked = null)
        {
            string reason = !allowed ? "请在电脑端开启对局控制" : Phase != expected ? hint :
                Account == "" || Party == "" ? "正在等待客户端确认账号与队列" : blocked ?? "";
            return new(id, label, reason.Length == 0, reason.Length == 0 ? Mode : reason);
        }
        string? answered = Pending ? null : "匹配确认尚未就绪或已经答复";
        return [
            Make("match.start", "开始匹配", GameFlowPhase.Lobby, "请先在电脑上进入匹配大厅",
                CanStart ? null : "客户端暂不允许开始，请检查队长权限与分路"),
            Make("match.cancel", "取消排队", GameFlowPhase.Matchmaking, "当前没有排队"),
            Make("match.accept", "接受对局", GameFlowPhase.ReadyCheck, "等待找到对局", answered),
            Make("match.decline", "拒绝对局", GameFlowPhase.ReadyCheck, "等待找到对局", answered)
        ];
    }
}

internal sealed class CompanionMatchController(ILobbyService lobby, IClientFeatureService features,
    ILcuRequestSender lcu, Func<(long Revision, GameFlowPhase Phase)> readPhase,
    Func<string, long, CancellationToken, Task<bool>> beforeAction)
{
    public bool Current(MatchContext context) => readPhase() == (context.Revision, context.Phase) &&
        PlayerHistorySession.Key == context.Session;

    private async Task<JObject?> ReadObjectAsync(string path, CancellationToken token)
    {
        string? data = await lcu.GetStringAsync(path, token);
        return string.IsNullOrWhiteSpace(data) ? null : JObject.Parse(data);
    }

    public async Task<MatchContext> ReadAsync(bool authorized, CancellationToken token)
    {
        var (revision, phase) = readPhase();
        var session = PlayerHistorySession.Current.Capture();
        var empty = new MatchContext(revision, phase, session.Key, "", "", false, false, "");
        if (!authorized || phase == GameFlowPhase.Closed) return empty;
        bool queue = phase is GameFlowPhase.Lobby or GameFlowPhase.Matchmaking or GameFlowPhase.ReadyCheck;
        // 不用战绩缓存推断当前身份。手机端看不到账号、房间号和成员标识。
        var accountTask = ReadObjectAsync("/lol-summoner/v1/current-summoner", token);
        var flowTask = lobby.GetGameFlowPhaseAsync(token);
        var partyTask = queue ? lobby.GetLobbyAsync(token) : Task.FromResult<LobbySnapshot?>(null);
        var readyTask = phase == GameFlowPhase.ReadyCheck
            ? ReadObjectAsync("/lol-matchmaking/v1/ready-check", token) : Task.FromResult<JObject?>(null);
        await Task.WhenAll(accountTask, flowTask, partyTask, readyTask);
        string? account = accountTask.Result?.Value<string>("puuid");
        if (!Current(empty) || string.IsNullOrWhiteSpace(account) || flowTask.Result != phase.ToString() ||
            (session.Account != null && session.Account != account)) return empty;
        var identified = empty with { Account = account };
        if (partyTask.Result is not { IsCustom: false, QueueId: > 0 } party || party.LocalPlayerPuuid != account)
            return identified;

        string context = JsonSerializer.Serialize(new
        {
            party.QueueId, party.PartyId, party.LocalPrimaryPosition, party.LocalSecondaryPosition,
            Members = party.PartyMembers.Select(m => m.Puuid).Order(StringComparer.Ordinal)
        });
        JObject? ready = readyTask.Result;
        return identified with
        {
            Party = context, CanStart = party.CanStartActivity,
            Pending = ready?.Value<string>("state") == "InProgress" && ready.Value<string>("playerResponse") == "None",
            Mode = LolGameModeNames.GetModeText(party.QueueId.ToString(), party.GameMode)
        };
    }

    public async Task<ControlResult> ExecuteAsync(ControlCommand command, MatchContext expected, CancellationToken token)
    {
        ControlResult Result(bool success, string message) => new(command.RequestId, success, message);
        using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
        check.CancelAfter(TimeSpan.FromSeconds(3));
        var current = await ReadAsync(true, check.Token);
        if (current != expected || !current.Actions(true).Any(a => a.Enabled && a.Id == command.Action) ||
            !await beforeAction(command.Action, expected.Revision, check.Token) || !Current(expected))
            return Result(false, "账号、队列或游戏阶段已变化，请刷新后重试。");
        check.Token.ThrowIfCancellationRequested();
        try
        {
            switch (command.Action)
            {
                case "match.start":
                    await lobby.StartMatchmakingAsync(token);
                    return Result(true, "客户端已接受开始匹配请求。");
                case "match.cancel":
                    return await lcu.DeleteAsync("/lol-lobby/v2/lobby/matchmaking/search", token)
                        ? Result(true, "客户端已接受取消排队请求。")
                        : Result(false, "取消排队未确认，请查看电脑端最新状态。");
                case "match.accept":
                    await lobby.AcceptReadyCheckAsync(token);
                    return Result(true, "客户端已接受对局确认。");
                case "match.decline":
                    return (await features.DeclineReadyCheckAsync(token)).Succeeded
                        ? Result(true, "客户端已收到拒绝对局请求。")
                        : Result(false, "拒绝对局未确认，请检查确认窗口是否已结束。");
                default:
                    return Result(false, "不支持的对局操作。");
            }
        }
        catch (HttpRequestException error) when (error.StatusCode != null)
        {
            return Result(false, "客户端未接受操作，请检查当前队列、队伍限制和匹配阶段。");
        }
    }
}
