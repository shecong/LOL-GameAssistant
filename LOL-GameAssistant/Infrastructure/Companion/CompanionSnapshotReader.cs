using LOL.Companion;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Matches;

namespace LOL_GameAssistant.Infrastructure.Companion;

/// <summary>只从现有游戏阶段和脱敏快照取值，采样不依赖窗口是否可见。</summary>
internal sealed class CompanionSnapshotReader(ILiveClientGameStateService live,
    Func<(long Revision, GameFlowPhase Phase)> readPhase)
{
    internal async Task<CompanionSnapshot> ReadAsync(CancellationToken token)
    {
        var initial = readPhase();
        LiveClientGameSnapshot? game = null;
        if (initial.Phase == GameFlowPhase.InProgress)
        {
            using var sample = CancellationTokenSource.CreateLinkedTokenSource(token);
            sample.CancelAfter(TimeSpan.FromSeconds(2));
            try { game = await live.GetSnapshotAsync(sample.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (Exception e) when (e is HttpRequestException or Newtonsoft.Json.JsonException) { }
        }
        token.ThrowIfCancellationRequested();
        var current = readPhase();
        return Project(current.Phase, current == initial ? game : null);
    }

    private static string Text(string? value, int max = 48) =>
        value != null && value.Length <= max && !value.Any(char.IsControl) ? value.Trim() : "";

    private static string Lane(string value) => Text(value, 16).ToUpperInvariant() switch
    {
        "TOP" => "上路",
        "JUNGLE" => "打野",
        "MIDDLE" or "MID" => "中路",
        "BOTTOM" or "BOT" or "ADC" => "下路",
        "UTILITY" or "SUPPORT" => "辅助",
        "NONE" or "INVALID" => "",
        _ => Text(value, 16)
    };

    internal static CompanionSnapshot Project(GameFlowPhase phase, LiveClientGameSnapshot? game)
    {
        string stage = phase switch
        {
            GameFlowPhase.Closed => "disconnected",
            GameFlowPhase.None => "idle",
            GameFlowPhase.Lobby => "lobby",
            GameFlowPhase.Matchmaking => "searching",
            GameFlowPhase.ReadyCheck => "ready",
            GameFlowPhase.ChampSelect => "draft",
            GameFlowPhase.InProgress or GameFlowPhase.GameStart or GameFlowPhase.Reconnect => "playing",
            GameFlowPhase.WaitingForStats or GameFlowPhase.EndOfGame or GameFlowPhase.TerminatedInError => "results",
            _ => "unknown"
        };
        var telemetry = game?.Telemetry;
        var self = telemetry?.Self;
        var players = telemetry is { HasCompleteRoster: true, Players.Count: > 0 and <= 16 } && self != null
            ? telemetry.Players.Select(p => new CompanionPlayer(p.IsAlly, p.IsSelf, Text(p.Champion), Lane(p.Position),
                p.Level, p.Kills, p.Deaths, p.Assists, p.CreepScore)).ToArray() : null;
        int? TeamKills(bool ally)
        {
            var team = players?.Where(p => p.Ally == ally).ToArray();
            return team is { Length: > 0 } && team.All(p => p.Kills.HasValue) ? team.Sum(p => p.Kills) : null;
        }
        string mode = string.IsNullOrWhiteSpace(game?.GameMode) ? "" : LolGameModeNames.GetModeText(null, game.GameMode);
        return new CompanionSnapshot(phase != GameFlowPhase.Closed, stage, Text(mode), Text(self?.Champion),
            game?.GameTimeSeconds, TeamKills(true), TeamKills(false), self?.Kills, self?.Deaths, self?.Assists,
            self?.CreepScore, self?.Level ?? telemetry?.Level, telemetry?.Gold, players);
    }
}
