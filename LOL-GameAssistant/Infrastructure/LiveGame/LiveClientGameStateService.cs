using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.LiveGame;

namespace LOL_GameAssistant.Infrastructure.LiveGame;

/// <summary>本机 Live Client Data API 的基础设施适配器。</summary>
public sealed class LiveClientGameStateService : ILiveClientGameStateService
{
    private readonly GameDataSnapshotService<LiveClientGameSnapshot> _live =
        new(ReadSnapshotAsync, () => PlayerHistorySession.Key, TimeSpan.FromMilliseconds(450));
    private readonly GameDataSnapshotService<IReadOnlyList<LiveScoreboardPlayer>> _scores =
        new(LocalLiveClientDataReader.GetScoreboardAsync, () => PlayerHistorySession.Key, TimeSpan.FromMilliseconds(250));
    public void Invalidate() { _live.Invalidate(); _scores.Invalidate(); }

    public Task<IReadOnlyList<LiveScoreboardPlayer>?> GetScoreboardAsync(CancellationToken cancellationToken = default) =>
        _scores.GetAsync(cancellationToken);

    /// <summary>读取当前玩家的金币、装备及游戏时间状态。</summary>
    public async Task<LivePlayerState?> GetOwnStateAsync(CancellationToken cancellationToken = default)
    {
        LocalLiveClientOwnState? state = await LocalLiveClientDataReader.GetOwnStateAsync(cancellationToken).ConfigureAwait(false);
        return state == null ? null : new LivePlayerState(state.CurrentGold, state.Items, state.GameTimeSeconds);
    }

    /// <summary>读取当前游戏状态的完整快照。</summary>
    public Task<LiveClientGameSnapshot?> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        _live.GetAsync(cancellationToken);

    private static async Task<LiveClientGameSnapshot?> ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        LocalLiveClientSnapshot? snapshot = await LocalLiveClientDataReader.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return snapshot == null
            ? null
            : new LiveClientGameSnapshot(snapshot.CurrentGold, snapshot.Items, snapshot.GameTimeSeconds, snapshot.GameMode) { Telemetry = snapshot.Telemetry };
    }

    /// <summary>读取游戏客户端返回的当前玩法模式。</summary>
    public Task<string?> GetGameModeAsync(CancellationToken cancellationToken = default) =>
        LocalLiveClientDataReader.GetGameModeAsync(cancellationToken);

    /// <summary>读取当前对局已进行的秒数。</summary>
    public Task<int?> GetGameTimeSecondsAsync(CancellationToken cancellationToken = default) =>
        LocalLiveClientDataReader.GetGameTimeSecondsAsync(cancellationToken);
}