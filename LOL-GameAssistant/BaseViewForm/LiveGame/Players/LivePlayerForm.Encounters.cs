using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Matches;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LivePlayerForm
{
    private string? _encounterOwner;
    private string _encounterSession = "";
    private string _encounterStatus = "";
    private SharedMatch[] _recentMeetings = [];
    private LocalEncounterArchive? _archive;
    private bool _archiveRequested;
    private EncounterPreferences _savedMeetings = EncounterPreferences.Empty;
    private int _archiveRevision;
    internal EncounterPreferences LocalMeetings => _savedMeetings;
    internal bool CanOpenArchive => _archive != null && _encounterSession == PlayerHistorySession.Key;
    internal bool ArchiveReady { get; private set; }
    internal bool ArchiveFailed { get; private set; }
    internal IReadOnlyList<SharedMatch> Meetings { get; private set; } = [];
    internal string EncounterStatus => UiLanguage.IsEnglish ? _encounterStatus switch
    {
        "遇见检测待确认身份" => "Waiting for player identity",
        "战绩加载后检测" or "等待读取玩家战绩" => "Waiting for player history",
        "本人战绩暂不可用" => "Your match history is unavailable",
        "等待读取本人战绩" => "Waiting for your match history",
        "玩家战绩暂不可用" => "Player history unavailable",
        "近期未遇到" => "No recent encounters",
        _ => UiLanguage.T(_encounterStatus)
    } : UiLanguage.T(_encounterStatus);
    internal string? EncounterOwner => _encounterOwner;

    private void BindEncounterOwner(string? self)
    {
        string session = PlayerHistorySession.Key;
        if (_encounterOwner == self && _encounterSession == session) return;
        _tagWindow?.Dispose();
        _tagWindow = null;
        _encounterOwner = self;
        _encounterSession = session;
        _encounterStatus = "";
        _archiveRevision++;
        _archiveRequested = ArchiveReady = ArchiveFailed = false;
        _savedMeetings = EncounterPreferences.Empty;
        _recentMeetings = [];
        _archive = self == null ? null : new LocalEncounterArchive(self, _playerPuuid!);
    }

    internal async Task RefreshLocalArchiveAsync(int? days = null, string? note = null, SharedMatch? verified = null)
    {
        if (!CanOpenArchive || _archive == null || IsDisposed) return;
        int revision = ++_archiveRevision;
        _archiveRequested = true;
        ArchiveFailed = false;
        var batch = _recentMeetings;
        try
        {
            var saved = await _archive.UpdateAsync(verified == null ? batch : [verified, .. batch], days, note);
            if (IsDisposed || !CanOpenArchive || revision != _archiveRevision) return;
            bool changed = saved.Days != _savedMeetings.Days || saved.Note != _savedMeetings.Note ||
                !saved.Games.SequenceEqual(_savedMeetings.Games);
            _savedMeetings = saved;
            ArchiveReady = true;
            if (changed)
            {
                RefreshEncounterLabel();
                OverviewChanged?.Invoke(this, EventArgs.Empty);
            }
            if (saved.Days > 0 && !batch.SequenceEqual(_recentMeetings)) _ = RefreshLocalArchiveAsync();
        }
        catch (Exception ex)
        {
            if (days != null) throw;
            if (revision == _archiveRevision) ArchiveFailed = true;
            RuntimeDiagnostics.WriteException(ex);
        }
        finally
        {
            if (revision == _archiveRevision && _tagWindow is { IsDisposed: false } window)
                window.RefreshMeetings();
        }
    }

    private void RefreshEncounterLabel()
    {
        Meetings = _savedMeetings.Games.Length == 0 ? _recentMeetings : SharedMatch.Merge(_recentMeetings, _savedMeetings.Games);
        bool en = UiLanguage.IsEnglish;
        int count = Meetings.Count;
        _encounterLabel.Text = count > _recentMeetings.Length
            ? TrTag($"交手 {count} 次", $"Met ×{count}")
            : en && count > 0 ? $"Met ×{count}" : EncounterStatus;
        SetEncounterVisible(count != 0);
        _performanceTip.SetToolTip(_encounterLabel, count == 0 ? "" : EncounterPreview());
        if (_tagWindow is { IsDisposed: false } window) window.RefreshMeetings();
    }

    internal static string When(long stamp, bool year = false) => stamp is > 0 and <= 253402300799999
        ? DateTimeOffset.FromUnixTimeMilliseconds(stamp).ToLocalTime().ToString(year ? "yyyy-MM-dd HH:mm" : "MM-dd HH:mm")
        : "—";

    internal static string Hero(EncounterPlayer player) => player.Champion > 0 ? GetChampionDisplayName(player.Champion) : "—";
    internal static string Relation(SharedMatch game) => game.Allies switch
    {
        true => TrTag("同队", "Ally"), false => TrTag("对手", "Opponent"), _ => TrTag("关系待确认", "Unknown")
    };
    internal static string Outcome(EncounterPlayer player) => player.Won switch
    {
        true => TrTag("胜", "Win"), false => TrTag("负", "Loss"), _ => "—"
    };
    internal static string ModeText(SharedMatch game) => UiLanguage.T(LolGameModeNames.GetModeText(game.Queue.ToString(), game.Mode));
    internal static string DurationText(SharedMatch game) => game.Duration > 0 ? $"{game.Duration / 60}:{game.Duration % 60:00}" : "—";

    internal string EncounterPreview()
    {
        if (Meetings.Count == 0) return EncounterStatus;
        int same = Meetings.Count(m => m.Allies == true), rivals = Meetings.Count(m => m.Allies == false);
        var lines = new List<string>
        {
            TrTag($"遇到 {Meetings.Count} 次 · 同队 {same} · 对手 {rivals}", $"Met {Meetings.Count} times · Allies {same} · Opponents {rivals}")
        };
        foreach (var game in Meetings.Take(3))
        {
            lines.Add($"{When(game.Created)}  {ModeText(game)}  {Relation(game)}  {DurationText(game)}");
            lines.Add($"{TrTag("我", "Me")}  {Hero(game.Me)}  {game.Me.Kda ?? "—"}  {Outcome(game.Me)}   /   {TrTag("对方", "Them")}  {Hero(game.Peer)}  {game.Peer.Kda ?? "—"}  {Outcome(game.Peer)}");
        }
        lines.Add(TrTag("双方各近 50 场有效非自定义对局，按对局 ID 匹配。", "Matched game IDs in each player's last 50 valid non-custom games."));
        if (_savedMeetings.Days > 0) lines.Add(TrTag($"含本地保留的 {_savedMeetings.Days} 天内记录，已去重。", $"Includes saved games from the last {_savedMeetings.Days} days, deduplicated."));
        lines.Add(TrTag("点击查看完整交手档案", "Click for all encounters"));
        return string.Join("\n", lines);
    }

    internal async Task<MatchDetail?> ReadSharedDetailAsync(SharedMatch game, CancellationToken token)
    {
        if (!CanOpenArchive || _encounterOwner == null || Puuid == null) return null;
        string self = _encounterOwner;
        var detail = await PlayerHistoryRepository.For(_matchHistoryService).GetDetailAsync(game.GameId, token);
        if (token.IsCancellationRequested || IsDisposed || !CanOpenArchive || _encounterOwner != self ||
            detail == null || game.TryFillDetail(detail, self, Puuid) is not { } filled) return null;
        if (filled != game)
        {
            _recentMeetings = _recentMeetings.Select(g => g.GameId == game.GameId ? filled : g).ToArray();
            _savedMeetings = _savedMeetings with
            {
                Games = _savedMeetings.Games.Select(g => g.GameId == game.GameId ? filled : g).ToArray()
            };
            RefreshEncounterLabel();
            OverviewChanged?.Invoke(this, EventArgs.Empty);
            if (_savedMeetings.Days > 0) _ = RefreshLocalArchiveAsync(verified: filled);
        }
        return detail;
    }
}
