using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LivePlayerForm
{
    // Owned by the player, not by the hidden classic controls used for match details.
    private sealed class HistoryArtwork
    {
        internal Image? Image;
        internal Task? Pending;
        internal int Attempts;
        internal long LastAttempt;
    }

    private readonly Dictionary<int, HistoryArtwork> _historyArtwork = new();
    private IReadOnlyList<MatchHistoryGame>? _artworkFor;

    private int HistoryChampion(MatchHistoryGame game) => game.GetParticipant(_playerPuuid!)?.championId ?? 0;

    private Image? HistoryIcon(int champion) => _historyArtwork.GetValueOrDefault(champion)?.Image;

    internal void EnsureHistoryArtwork(bool userReturned = false)
    {
        if (!CanLoadHistoryIcons() || string.IsNullOrWhiteSpace(_playerPuuid)) return;

        var games = LayoutHistory;
        if (!userReturned && ReferenceEquals(games, _artworkFor)) return;
        _artworkFor = games;
        var targets = games.Select(HistoryChampion).Where(id => id > 0).ToHashSet();
        // Detach classic rows first; they borrow the image and never dispose it.
        foreach (var row in panelMatches.Controls.OfType<RecentMatchRow>())
            row.SetBorrowedHistoryIcon(targets.Contains(row.BorrowedHistoryChampion) ?
                HistoryIcon(row.BorrowedHistoryChampion) : null);
        foreach (int id in _historyArtwork.Keys.Where(id => !targets.Contains(id)).ToArray())
        {
            _historyArtwork.Remove(id, out var removed);
            removed?.Image?.Dispose();
        }
        foreach (int id in targets)
        {
            if (!_historyArtwork.TryGetValue(id, out var state)) _historyArtwork[id] = state = new();
            if (state.Image != null || state.Pending is { IsCompleted: false }) continue;
            if (userReturned && state.Attempts >= 2 && Environment.TickCount64 - state.LastAttempt >= 2500)
                state.Attempts = 1; // a new user-visible visit, not a background retry loop
            if (state.Attempts < 2) state.Pending = FetchHistoryArtworkAsync(id, state);
        }
    }

    private async Task FetchHistoryArtworkAsync(int id, HistoryArtwork state)
    {
        var token = _lifetimeCancellation.Token;
        bool Current() => !token.IsCancellationRequested && !IsDisposed &&
            _historyArtwork.GetValueOrDefault(id) == state;
        while (Current() && state.Attempts < 2 && CanLoadHistoryIcons())
        {
            state.Attempts++;
            state.LastAttempt = Environment.TickCount64;
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                attempt.CancelAfter(TimeSpan.FromSeconds(5));
                var asset = await _gameAssetService.GetChampionIconAsync(id, attempt.Token).WaitAsync(attempt.Token);
                var image = asset == null ? null : await Task.Run(() => ToImage(asset), token);
                if (!Current()) { image?.Dispose(); return; }
                if (image != null)
                {
                    state.Image = image;
                    foreach (var row in panelMatches.Controls.OfType<RecentMatchRow>())
                        if (row.BorrowedHistoryChampion == id) row.SetBorrowedHistoryIcon(image);
                    OverviewChanged?.Invoke(this, EventArgs.Empty);
                    return;
                }
            }
            catch (OperationCanceledException) when (!Current()) { return; }
            catch (Exception error) { RuntimeDiagnostics.Report("对局英雄图标", "暂不可用", error.GetType().Name); }
            if (!Current() || state.Attempts >= 2 || !CanLoadHistoryIcons()) return;
            try { await Task.Delay(350, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void DisposeHistoryArtwork()
    {
        foreach (var entry in _historyArtwork.Values) entry.Image?.Dispose();
        _historyArtwork.Clear();
    }
}
