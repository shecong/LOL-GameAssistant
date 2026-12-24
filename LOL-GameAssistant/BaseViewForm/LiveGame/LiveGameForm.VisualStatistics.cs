using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Pengu;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LiveGameForm
{
    private string _visualStatisticsContext = "";
    private string[] _visualStatisticsAllies = [];
    private HashSet<string> _visualStatisticsPlayers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PenguPlayerStatistic> _visualStatistics = new(StringComparer.Ordinal);
    private int _visualStatisticsQueue;
    private readonly object _visualWriteGate = new();
    private bool _visualWriterRunning, _visualWritePending;
    private PenguPlayerStatistics? _queuedVisualStatistics;

    private bool PrepareVisualStatistics(
        IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team1,
        IEnumerable<(string Puuid, string Name, int ChampionId, string Position, bool IsBot)> team2,
        string? self, int queueId)
    {
        if (Program.GameMain.gameFlowPhase != GameFlowPhase.ChampSelect) return false;
        var first = team1.ToArray();
        var second = team2.ToArray();
        var allies = first.Any(member => member.Puuid == self) ? first : second.Any(member => member.Puuid == self) ? second : [];
        _visualStatisticsAllies = allies.Where(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid))
            .Select(member => member.Puuid).Order(StringComparer.Ordinal).ToArray();
        _visualStatisticsPlayers = first.Concat(second).Where(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid))
            .Select(member => member.Puuid).ToHashSet(StringComparer.Ordinal);
        string context = PlayerHistorySession.Key + ":" + queueId + ":" + string.Join(",", _visualStatisticsAllies) +
            ":" + string.Join(",", _visualStatisticsPlayers.Order(StringComparer.Ordinal));
        if (context == _visualStatisticsContext) return false;
        _visualStatisticsContext = context;
        _visualStatisticsQueue = queueId;
        _visualStatistics.Clear();
        PublishVisualStatistics();
        return true;
    }

    private void PublishVisualStatistics()
    {
        if (_services.PublishVisualStatistics == null) return;
        PenguPlayerStatistics? snapshot = _visualStatisticsContext.Length == 0 ? null :
            new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _visualStatisticsQueue, _visualStatisticsAllies,
                new Dictionary<string, PenguPlayerStatistic>(_visualStatistics));
        lock (_visualWriteGate)
        {
            _queuedVisualStatistics = snapshot; // latest-only, including phase clears
            _visualWritePending = true;
            if (_visualWriterRunning) return;
            _visualWriterRunning = true;
        }
        _ = Task.Run(WriteVisualStatisticsAsync);
    }

    private async Task WriteVisualStatisticsAsync()
    {
        var publish = _services.PublishVisualStatistics;
        if (publish == null) return;
        while (true)
        {
            await Task.Delay(120).ConfigureAwait(false);
            PenguPlayerStatistics? snapshot;
            lock (_visualWriteGate)
            {
                if (!_visualWritePending) { _visualWriterRunning = false; return; }
                snapshot = _queuedVisualStatistics;
                _visualWritePending = false;
            }
            try { publish(snapshot); }
            catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
        }
    }
}