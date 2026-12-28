using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>仅预取最近三场。逐个读取并复用查询详情缓存，为用户主动点开的对局留出并发余量。</summary>
internal sealed class RecentDetailPrefetch : IDisposable
{
    private readonly UiRequestScope _loads = new();

    internal void Cancel() => _loads.Cancel();
    public void Dispose() => _loads.Dispose();

    internal async Task LoadAsync(IMatchHistoryService source, string puuid, IEnumerable<MatchHistoryGame> games)
    {
        using var request = _loads.Begin();
        var session = PlayerHistorySession.Current.Capture();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(request.Token, session.Token);
        var repository = PlayerHistoryRepository.For(source);
        var recent = games.Where(g => g.GameId > 0).OrderByDescending(g => g.GameCreation)
            .DistinctBy(g => g.GameId).Take(3).ToArray();
        foreach (var game in recent)
        {
            if (lifetime.IsCancellationRequested || session.Key != PlayerHistorySession.Key) return;
            try
            {
                await repository.GetSelectedDetailAsync(game.GameId, detail =>
                    detail.GameId == game.GameId && detail.GetParticipant(puuid) != null &&
                    (game.PlatformId.Length == 0 || detail.PlatformId.Length == 0 || game.PlatformId == detail.PlatformId),
                    refresh: false, lifetime.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error)
            {
                // 预取失败不改变列表状态，用户仍可点击重试。
                RuntimeDiagnostics.Report("近期详情预取", "暂不可用", error.GetType().Name);
            }
        }
    }
}
