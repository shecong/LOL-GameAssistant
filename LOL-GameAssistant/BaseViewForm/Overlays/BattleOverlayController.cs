using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>A read-only, non-activating scoreboard which lets mouse input pass through to the game.</summary>
internal sealed partial class BattleOverlayController : IDisposable
{
    private const int DesignWidth = 1120;
    private const int DesignHeight = 680;
    private readonly ILobbyService _lobby;
    private readonly BattleOverlayService _details;
    private readonly ILiveClientGameStateService _live;
    private readonly IGameAssetService _assets;
    private readonly IChampionCatalog _champions;
    private const int RosterInterval = 2000;
    private const int FastScoreInterval = 500;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = RosterInterval };
    private readonly System.Windows.Forms.Timer _frameTimer = new() { Interval = 150 };
    private readonly Dictionary<string, BattleOverlayPlayer> _players = new();
    private readonly Dictionary<int, Image> _icons = new();
    private readonly HashSet<string> _loading = new();
    private readonly HashSet<int> _loadingIcons = new();
    private readonly Dictionary<string, Image> _loadoutIcons = new();
    private readonly HashSet<string> _loadingLoadoutIcons = new();
    private readonly Dictionary<string, DateTimeOffset> _loadoutIconRetryAt = new();
    private readonly Dictionary<string, DateTimeOffset> _retryAt = new();
    private CancellationTokenSource? _tracking;
    private CancellationTokenSource? _visibleReads;
    private BattleOverlayLayout _layout;
    private Rectangle _gameBounds;
    private string? _clientKey, _account;
    private IReadOnlyList<LiveScoreboardPlayer>? _scores;
    private ActiveGameSnapshot? _session;
    private string _signature = "";
    private string _hotkeyText = "·";
    private Bitmap? _surface;
    private bool _dirty = true;
    private bool _refreshing;
    private bool _refreshingScores;
    private int _scoreTicks;
    private int _rosterConfirmations;
    private int _laneReads;
    private long _lastScoreAt;
    private IReadOnlyList<LiveScoreboardPlayer>? _positionHints;
    private BattleBrief? _brief;
    internal bool OverlayVisible { get; private set; }
    private int _generation;

    public BattleOverlayController() : this(AppCompositionRoot.LobbyService, AppCompositionRoot.BattleOverlayService,
        AppCompositionRoot.LiveClientGameStateService, AppCompositionRoot.GameAssetService, AppCompositionRoot.ChampionCatalog, AppCompositionRoot.GameOverlay)
    { }

    internal BattleOverlayController(ILobbyService lobby, BattleOverlayService details, ILiveClientGameStateService live,
        IGameAssetService assets, IChampionCatalog champions, IGameOverlayBridge? overlay = null)
    {
        _overlay = overlay;
        _lobby = lobby; _details = details; _live = live; _assets = assets; _champions = champions;
        _timer.Tick += (_, _) =>
        {
            if (!OverlayVisible || _tracking == null || IsDisposed) return;
            ObserveClient();
            // 只有经典版需要高频计分板。情报版仅在缺少阵容或分路时取数。
            if (++_scoreTicks * _timer.Interval < RosterInterval)
            {
                if (_layout == BattleOverlayLayout.Classic) _ = RefreshScoresAsync(_visibleReads!.Token);
            }
            else
                _ = RefreshAsync();
        };
        _frameTimer.Tick += (_, _) => PublishFrame();
        UiLanguage.Changed += LanguageChanged;
    }

    private readonly IGameOverlayBridge? _overlay;
    internal Size ClientSize { get; set; } = new(DesignWidth, DesignHeight);
    public bool IsDisposed { get; private set; }

    internal void DrawToBitmap(Bitmap bitmap, Rectangle bounds)
    {
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.FromArgb(18, 24, 36));
        OnPaint(new PaintEventArgs(graphics, bounds));
    }

    internal void ConfigurePerformance(bool highPerformance)
    {
        int interval = highPerformance ? FastScoreInterval : RosterInterval;
        if (IsDisposed || _timer.Interval == interval) return;
        _scoreTicks = 0;
        _timer.Interval = interval;
        // 只在内容变更后启动一次，将同时到达的资料、图标和战绩合并到同一帧。
        _frameTimer.Interval = highPerformance ? 66 : 150;
    }

    public void StartTracking()
    {
        if (_tracking != null || IsDisposed) return;
        _tracking = new CancellationTokenSource();
        if (OverlayVisible) BeginVisibleReads();
    }

    public void StopTracking()
    {
        Hide();
        ResetMatch();
        _clientKey = _account = null;
        _surface?.Dispose(); _surface = null;
    }

    private void ResetMatch()
    {
        _generation++;
        _tracking?.Cancel();
        _tracking?.Dispose();
        _tracking = null;
        _session = null;
        _signature = "";
        _rosterConfirmations = 0;
        _laneReads = 0;
        _positionHints = null;
        _scores = null;
        _players.Clear();
        _loading.Clear();
        _retryAt.Clear();
        RefreshOverlay();
    }

    private void ObserveClient()
    {
        var current = PlayerHistorySession.Current.Capture();
        if (_clientKey != null && _clientKey != current.Key)
        {
            bool active = _tracking != null;
            EndVisibleReads();
            ResetMatch();
            if (active)
            {
                _tracking = new CancellationTokenSource();
                if (OverlayVisible) BeginVisibleReads();
            }
        }
        _clientKey = current.Key;
        if (_account == current.Account) return;
        _account = current.Account;
        RefreshOverlay();
    }

    private void BeginVisibleReads()
    {
        if (_tracking == null || _visibleReads != null) return;
        _visibleReads = CancellationTokenSource.CreateLinkedTokenSource(_tracking.Token);
        _timer.Start();
        _ = RefreshAsync();
    }

    private void EndVisibleReads()
    {
        _timer.Stop();
        _visibleReads?.Cancel();
        _visibleReads?.Dispose();
        _visibleReads = null;
        _refreshing = _refreshingScores = false;
    }

    internal void ConfigureLayout(BattleOverlayLayout layout)
    {
        if (IsDisposed) return;
        if (!Enum.IsDefined(layout)) layout = BattleOverlayLayout.Standard;
        if (_layout == layout) return;
        // 经典版可能已收到修正后的分路。退出时仅保留身份、英雄名和分路。
        if (_layout == BattleOverlayLayout.Classic && _scores != null) RememberPositions(_scores);
        _layout = layout;
        if (OverlayVisible) ClientSize = CalculatePanelSize(_gameBounds, Screen.FromRectangle(_gameBounds).Bounds, layout);
        if (layout == BattleOverlayLayout.Classic && _visibleReads != null)
        {
            // 情报版阵容稳定后会停止读计分板，切回经典时不必等下一轮定时刷新。
            if (_scores is not { Count: > 0 } || Environment.TickCount64 - _lastScoreAt >= _timer.Interval)
            {
                _scores = null;
                _ = RefreshScoresAsync(_visibleReads.Token);
            }
            else EnsureLoadoutIcons(_scores, _visibleReads.Token);
        }
        RefreshOverlay();
    }

    internal static Size CalculatePanelSize(Rectangle game, Rectangle screen, BattleOverlayLayout layout)
    {
        var full = CalculateSize(game, screen);
        return layout == BattleOverlayLayout.Compact
            ? new(Math.Max(1, full.Width * CompactWidth / DesignWidth), Math.Max(1, full.Height * CompactHeight / DesignHeight))
            : full;
    }

    internal static Size CalculateSize(Rectangle gameBounds, Rectangle screen)
    {
        var area = Rectangle.Intersect(gameBounds, screen);
        if (area.Width <= 0 || area.Height <= 0) area = screen;
        float scale = Math.Min(Math.Clamp(area.Height / 960f, 1.15f, 1.42f), Math.Min(area.Width * .90f / DesignWidth, area.Height * .85f / DesignHeight));
        return new Size(Math.Max(1, (int)(DesignWidth * scale)), Math.Max(1, (int)(DesignHeight * scale)));
    }

    public void ShowForGame(Rectangle gameBounds, string hotkey)
    {
        if (IsDisposed) return;
        ObserveClient();
        _gameBounds = gameBounds;
        var previousSize = ClientSize;
        bool changed = _hotkeyText != hotkey;
        _hotkeyText = hotkey;
        ClientSize = CalculatePanelSize(gameBounds, Screen.FromRectangle(gameBounds).Bounds, _layout);
        bool firstFrame = !OverlayVisible;
        OverlayVisible = true;
        if (changed || previousSize != ClientSize) _dirty = true;
        if (firstFrame || changed || previousSize != ClientSize) PublishFrame();
        if (firstFrame) BeginVisibleReads();
    }

    public void Hide()
    {
        OverlayVisible = false;
        EndVisibleReads();
        // 同局复用段位和战绩，但下次按下必须等新的实时计分板，尤其不能重放上一次的复活秒数。
        _scores = null;
        if (_signature.Length == 0)
        {
            _session = null;
            _positionHints = null;
            _brief = null;
        }
        // 情报位图不包含本局动态数值；资料未变时再次按下可以直接复用。
        if (_layout == BattleOverlayLayout.Classic || _session == null) _dirty = true;
        _frameTimer.Stop();
        _overlay?.HidePanel(GameOverlayPanelKind.Battle);
    }

    private void LanguageChanged(object? sender, EventArgs args) => RefreshOverlay();

    internal void RefreshPerformanceRatings()
    {
        if (_session == null || IsDisposed) return;
        foreach (var key in _players.Keys.ToArray())
            _players[key] = _details.Recalculate(_players[key], _session);
        RefreshOverlay();
    }

    private void RefreshOverlay()
    {
        _brief = null;
        _dirty = true;
        if (OverlayVisible && !IsDisposed && _overlay != null && !_frameTimer.Enabled)
            _frameTimer.Start();
    }

    private void PublishFrame()
    {
        _frameTimer.Stop();
        if (!OverlayVisible || IsDisposed || _overlay == null) return;
        // 账号切换可能发生在读取完成和帧合并之间，避免旧账号资料出现在下一帧。
        if (_clientKey != PlayerHistorySession.Key) ObserveClient();
        if (_surface?.Size != ClientSize)
        {
            _surface?.Dispose();
            _surface = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppArgb);
            _dirty = true;
        }
        if (_dirty) DrawToBitmap(_surface, new Rectangle(Point.Empty, ClientSize));
        _dirty = false;
        _overlay.PublishPanel(new(GameOverlayPanelKind.Battle, Image: _surface));
    }

    private async Task RefreshAsync()
    {
        _scoreTicks = 0;
        if (!OverlayVisible || _refreshing || _visibleReads == null || IsDisposed) return;
        _refreshing = true;
        CancellationToken token = _visibleReads.Token;
        try
        {
            // 初次打开并行兜底。阵容稳定后保留已有分路，停止读取不展示的实时数据。
            bool needsLive = _layout == BattleOverlayLayout.Classic || _signature.Length == 0;
            if (!needsLive && _session != null && _laneReads < 2 && _brief?.Board.Aligned != true &&
                (BattleBoard.IsRift(_session) || _session.TeamOne.Concat(_session.TeamTwo).Any(m => m.ChampionId <= 0)))
            {
                _laneReads++;
                needsLive = true;
            }
            await Task.WhenAll(RefreshRosterAsync(token), needsLive ? RefreshScoresAsync(token) : Task.CompletedTask);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !IsDisposed)
                RuntimeDiagnostics.Report("对局信息面板", "等待数据", ex.Message);
        }
        finally { if (!token.IsCancellationRequested) _refreshing = false; }
    }

    private async Task RefreshScoresAsync(CancellationToken token)
    {
        if (_refreshingScores || !OverlayVisible || token.IsCancellationRequested || IsDisposed) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        _refreshingScores = true;
        try
        {
            var liveScores = await _live.GetScoreboardAsync(timeout.Token).WaitAsync(timeout.Token);
            if (token.IsCancellationRequested || !OverlayVisible || IsDisposed) return;
            _lastScoreAt = Environment.TickCount64;
            // 即使情报版不重绘，也保留最新计分板供切换经典版时使用。
            bool unchanged = SameDisplayedScores(_scores, liveScores, _layout);
            _scores = liveScores;
            if (_layout == BattleOverlayLayout.Classic && _scores != null && (!unchanged || _loadoutIconRetryAt.Count > 0))
                EnsureLoadoutIcons(_scores, token);
            if (unchanged) return;
            if (_scores != null)
            {
                if (_layout != BattleOverlayLayout.Classic) RememberPositions(_scores);
                if (string.IsNullOrEmpty(_signature)) _session = CreateLiveRoster(_scores);
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            RuntimeDiagnostics.Report("本局实时数据", "等待数据", ex.Message);
            if (_scores == null) return;
            _scores = null;
        }
        finally { if (!token.IsCancellationRequested) _refreshingScores = false; }
        if (token.IsCancellationRequested || IsDisposed) return;
        if (_scores == null && _signature.Length == 0) _session = null;
        RefreshOverlay();
    }

    private void RememberPositions(IReadOnlyList<LiveScoreboardPlayer> scores)
    {
        if (scores.Count == 0 || _positionHints != null && scores.Count < _positionHints.Count) return;
        _positionHints = scores.Select(p => new LiveScoreboardPlayer(p.RiotId, p.SummonerName, p.Team,
            null, null, null, null, null) { Position = p.Position, ChampionName = p.ChampionName }).ToArray();
    }

    internal static bool SameDisplayedScores(IReadOnlyList<LiveScoreboardPlayer>? previous,
        IReadOnlyList<LiveScoreboardPlayer>? current, BattleOverlayLayout layout)
    {
        if (ReferenceEquals(previous, current)) return true;
        if (previous == null || current == null || previous.Count != current.Count) return false;
        for (int i = 0; i < previous.Count; i++)
        {
            var before = previous[i];
            var after = current[i];
            if (ReferenceEquals(before, after)) continue;
            // 客户端名单缺失时，各布局都通过这些字段还原阵容。
            if (before.RiotId != after.RiotId || before.SummonerName != after.SummonerName ||
                before.Team != after.Team || before.IsBot != after.IsBot ||
                before.ChampionName != after.ChampionName || before.Position != after.Position) return false;
            if (layout != BattleOverlayLayout.Classic) continue;
            if (before.Kills != after.Kills || before.Deaths != after.Deaths || before.Assists != after.Assists ||
                before.CreepScore != after.CreepScore || before.Loadout != after.Loadout ||
                before.VisionScore != after.VisionScore && VisionText(before) != VisionText(after)) return false;
        }
        return true;
    }

    private static string VisionText(LiveScoreboardPlayer scores) => scores.VisionScore?.ToString("0") ?? "—";

    private async Task RefreshRosterAsync(CancellationToken token)
    {
        // 部分客户端的房间号、分路晚于名单到达。仅补读两轮，不因这些变化清空战绩。
        bool stable = _signature.Length > 0 && _session is { TeamOne.Count: 5, TeamTwo.Count: 5, ExpectedPlayersPerTeam: 0 or 5 } old &&
            old.TeamOne.Concat(old.TeamTwo).All(m => m.ChampionId > 0 && (m.IsBot || !string.IsNullOrEmpty(m.Puuid)));
        bool confirm = stable && _layout != BattleOverlayLayout.Classic && _rosterConfirmations < 2 &&
            BattleBoard.NeedsSupplement(_session!);
        var session = stable && !confirm ? _session : await ReadSessionAsync(token);
        if (token.IsCancellationRequested || !OverlayVisible || IsDisposed) return;
        if (confirm)
        {
            _rosterConfirmations++;
            session = BattleBoard.Supplement(_session!, session);
        }
        if (session != null && session.TeamOne.Count + session.TeamTwo.Count > 0)
        {
            string signature = $"{session.GameId}:{session.QueueId}:{session.GameMode}:{session.TeamOne.Count}:" +
                string.Join("|", session.TeamOne.Concat(session.TeamTwo).Select(m => $"{MemberKey(m)}:{m.IsBot}"));
            if (signature != _signature)
            {
                if (_signature.Length > 0 && _session?.GameId != session.GameId)
                {
                    _positionHints = null;
                    _scores = null;
                }
                _generation++;
                _signature = signature;
                _rosterConfirmations = 0;
                _laneReads = 0;
                _players.Clear(); _loading.Clear(); _retryAt.Clear();
                RefreshOverlay();
            }
            if (!ReferenceEquals(session, _session) && (_session == null || _session.ExpectedPlayersPerTeam != session.ExpectedPlayersPerTeam ||
                !_session.TeamOne.Concat(_session.TeamTwo).Select(p => (p.Position, p.PartyId))
                    .SequenceEqual(session.TeamOne.Concat(session.TeamTwo).Select(p => (p.Position, p.PartyId)))))
                RefreshOverlay();
            _session = session;
            var matchToken = _tracking!.Token;
            foreach (var member in session.TeamOne.Concat(session.TeamTwo))
            {
                string key = MemberKey(member);
                if (!_loading.Contains(key) && (_retryAt.TryGetValue(key, out var retry)
                    ? retry <= DateTimeOffset.UtcNow : !_players.ContainsKey(key)))
                {
                    _loading.Add(key);
                    _ = LoadPlayerAsync(member, session, _generation, matchToken);
                }
                if (member.ChampionId > 0 && !_icons.ContainsKey(member.ChampionId) && _loadingIcons.Add(member.ChampionId))
                    _ = LoadIconAsync(member.ChampionId, matchToken);
            }
        }
    }

    private async Task<ActiveGameSnapshot?> ReadSessionAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { return await _lobby.GetCurrentSessionAsync(timeout.Token).WaitAsync(timeout.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !IsDisposed)
                RuntimeDiagnostics.Report("对局阵容", "等待客户端数据", ex.Message);
            return null;
        }
    }

    private ActiveGameSnapshot CreateLiveRoster(IReadOnlyList<LiveScoreboardPlayer> scores)
    {
        GameTeamMember Member(LiveScoreboardPlayer player) => new()
        {
            SummonerName = string.IsNullOrWhiteSpace(player.RiotId) ? player.SummonerName : player.RiotId,
            ChampionId = _champions?.FindIdByDisplayName(player.ChampionName) ?? 0,
            Position = player.Position,
            IsBot = player.IsBot
        };
        return new()
        {
            TeamOne = scores.Where(p => p.Team == "ORDER").Select(Member).ToArray(),
            TeamTwo = scores.Where(p => p.Team == "CHAOS").Select(Member).ToArray()
        };
    }

    private void EnsureLoadoutIcons(IReadOnlyList<LiveScoreboardPlayer> scores, CancellationToken token)
    {
        foreach (var loadout in scores.Select(p => p.Loadout).OfType<LiveGameLoadout>())
        {
            foreach (var rune in new[] { loadout.Keystone, loadout.PrimaryRuneTree, loadout.SecondaryRuneTree })
                EnsureLoadoutIcon(rune, true, token);
            EnsureLoadoutIcon(loadout.SpellOne, false, token);
            EnsureLoadoutIcon(loadout.SpellTwo, false, token);
        }
    }

    private void EnsureLoadoutIcon(LiveGameAbility? ability, bool rune, CancellationToken token)
    {
        if (ability is not { Id: > 0 }) return;
        string key = $"{(rune ? "rune" : "spell")}:{ability.Id}";
        if (_loadoutIcons.ContainsKey(key) || _loadingLoadoutIcons.Contains(key) ||
            (_loadoutIconRetryAt.TryGetValue(key, out var retry) && retry > DateTimeOffset.UtcNow)) return;
        _loadingLoadoutIcons.Add(key);
        _ = LoadLoadoutIconAsync(ability.Id, rune, key, token);
    }

    private async Task LoadLoadoutIconAsync(int id, bool rune, string key, CancellationToken token)
    {
        try
        {
            var asset = await (rune ? _assets.GetRuneIconAsync(id, token) : _assets.GetSummonerSpellIconAsync(id, token))
                .WaitAsync(TimeSpan.FromSeconds(5), token);
            if (token.IsCancellationRequested || IsDisposed) return;
            if (asset == null || asset.IsEmpty) { _loadoutIconRetryAt[key] = DateTimeOffset.UtcNow.AddSeconds(30); return; }
            using var stream = new MemoryStream(asset.Content);
            using var image = Image.FromStream(stream);
            _loadoutIcons[key] = new Bitmap(image);
            _loadoutIconRetryAt.Remove(key);
            RefreshOverlay();
        }
        catch { if (!token.IsCancellationRequested && !IsDisposed) _loadoutIconRetryAt[key] = DateTimeOffset.UtcNow.AddSeconds(30); }
        finally
        {
            _loadingLoadoutIcons.Remove(key);
            // 同图标在切换对局时可能等待上一轮请求释放，允许新一轮在下次取数时补齐。
            if (token.IsCancellationRequested && !IsDisposed) _loadoutIconRetryAt[key] = DateTimeOffset.MinValue;
        }
    }

    private static string MemberKey(GameTeamMember member) =>
        $"{member.Puuid}:{member.SummonerName}:{member.ChampionId}";

    private async Task LoadPlayerAsync(GameTeamMember member, ActiveGameSnapshot session, int generation, CancellationToken token)
    {
        try
        {
            BattleOverlayPlayer player = await _details.GetPlayerAsync(member, session, token,
                updated => StorePlayer(updated, generation, token));
            if (token.IsCancellationRequested || generation != _generation || IsDisposed) return;
            string key = MemberKey(member);
            StorePlayer(player, generation, token);
            if (!member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid) &&
                player.NeedsRetry)
                _retryAt[key] = DateTimeOffset.UtcNow.AddSeconds(30);
            else _retryAt.Remove(key);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && generation == _generation && !IsDisposed)
            {
                _retryAt[MemberKey(member)] = DateTimeOffset.UtcNow.AddSeconds(30);
                RuntimeDiagnostics.Report("对局玩家资料", "等待重试", ex.Message);
            }
        }
        finally { if (generation == _generation) _loading.Remove(MemberKey(member)); }
    }

    private void StorePlayer(BattleOverlayPlayer player, int generation, CancellationToken token)
    {
        if (token.IsCancellationRequested || generation != _generation || IsDisposed) return;
        string key = MemberKey(player.Member);
        if (_players.TryGetValue(key, out var previous))
        {
            player = player.Merge(previous);
            if (player == previous) return;
        }
        _players[key] = player;
        RefreshOverlay();
    }

    private async Task LoadIconAsync(int championId, CancellationToken token)
    {
        try
        {
            var asset = await _assets.GetChampionIconAsync(championId, token).WaitAsync(TimeSpan.FromSeconds(5), token);
            if (token.IsCancellationRequested || IsDisposed || asset == null || asset.IsEmpty) return;
            using var stream = new MemoryStream(asset.Content);
            using var image = Image.FromStream(stream);
            _icons[championId] = new Bitmap(image);
            RefreshOverlay();
        }
        catch { /* Names still render when artwork is unavailable. */ }
        finally { _loadingIcons.Remove(championId); }
    }

    internal void SetPreviewData(ActiveGameSnapshot session, IEnumerable<BattleOverlayPlayer> players,
        IReadOnlyList<LiveScoreboardPlayer>? scores = null)
    {
        _session = session;
        _positionHints = null;
        _players.Clear();
        foreach (var player in players) _players[MemberKey(player.Member)] = player;
        _scores = scores;
        RefreshOverlay();
    }

    private void OnPaint(PaintEventArgs e)
    {
        if (_layout != BattleOverlayLayout.Classic)
        {
            DrawBoard(e.Graphics, _layout == BattleOverlayLayout.Compact);
            return;
        }
        Graphics g = e.Graphics;
        g.ScaleTransform(ClientSize.Width / (float)DesignWidth, ClientSize.Height / (float)DesignHeight);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(Color.FromArgb(65, 84, 110));
        g.DrawRectangle(border, 0, 0, DesignWidth - 1, DesignHeight - 1);
        bool en = UiLanguage.IsEnglish;
        DrawText(g, en ? "MATCH DETAILS" : "对局详情", new RectangleF(26, 14, 620, 34), 19, Color.White, true);
        DrawText(g, en ? $"Hold {_hotkeyText} to view · Release to hide" : $"按住 {_hotkeyText} 查看 · 松开隐藏",
            new RectangleF(685, 20, 410, 24), 10, Color.FromArgb(167, 182, 204));
        DrawTeam(g, _session?.TeamOne ?? [], 22, true, en);
        DrawTeam(g, _session?.TeamTwo ?? [], 572, false, en);
        if (_session == null || _session.TeamOne.Count + _session.TeamTwo.Count == 0)
            DrawText(g, en ? "Waiting for the game roster…" : "正在等待本局阵容，进入对局后自动加载…",
                new RectangleF(300, 250, 600, 50), 14, Color.LightGray);
        string queue = RankSourceText(_session?.QueueId ?? 0, en);
        DrawText(g, en ? $"Rank / season: {queue} · Last 50 KDA / champion rate: same mode first, all modes if unavailable, excluding custom · Up to {MatchDataPolicy.LiveSummaryLimit} summaries"
            : $"段位 / 赛季战绩：{queue}  ·  近50场KDA / 英雄胜率：同模式优先，无样本转全模式（排除自定义） · 最多{MatchDataPolicy.LiveSummaryLimit}条摘要",
            new RectangleF(26, 630, 1070, 22), 9, Color.FromArgb(147, 164, 188));
        int ready = _players.Values.Count(player => !player.Member.IsBot &&
            !string.IsNullOrWhiteSpace(player.Member.Puuid) && player.HistoryLoaded && player.HistoryComplete);
        int total = (_session?.TeamOne ?? []).Concat(_session?.TeamTwo ?? [])
            .Count(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid));
        int cached = _players.Values.Count(player => player.HistoryFromCache);
        var latest = _players.Values.Select(player => player.HistoryAcquiredAt).Max();
        string timestamp = latest?.ToLocalTime().ToString("HH:mm") ?? "—";
        DrawText(g, en ? $"Summaries: {ready}/{total} · Cached: {cached} · Latest: {timestamp} · Limited sample · Aggregate KDA · Missing: —"
            : $"摘要已就绪 {ready}/{total} 人 · 缓存 {cached} 人 · 最近获取 {timestamp} · 有限样本 · KDA按总击杀助攻 / 总死亡计算 · 缺失显示 —",
            new RectangleF(26, 654, 1070, 20), 9, Color.FromArgb(127, 143, 165));
    }

    private void DrawTeam(Graphics g, IReadOnlyList<GameTeamMember> members, int x, bool blue, bool en)
    {
        Color accent = blue ? Color.FromArgb(85, 173, 255) : Color.FromArgb(255, 116, 136);
        using var heading = new SolidBrush(blue ? Color.FromArgb(27, 51, 77) : Color.FromArgb(65, 34, 48));
        g.FillRectangle(heading, x, 62, 526, 33);
        DrawText(g, blue ? (en ? "BLUE TEAM" : "蓝方") : (en ? "RED TEAM" : "红方"),
            new RectangleF(x + 12, 65, 420, 26), 12, accent, true);
        DrawText(g, en ? "Player / Champion" : "玩家 / 英雄", new RectangleF(x + 10, 101, 162, 22), 9, Color.LightSlateGray);
        DrawText(g, en ? "Rank / Season" : "段位 / 赛季", new RectangleF(x + 186, 101, 100, 22), 9, Color.LightSlateGray);
        DrawText(g, en ? "Recent / Last 50 KDA" : "近10场 / 近50场KDA", new RectangleF(x + 299, 101, 110, 22), 9, Color.LightSlateGray);
        DrawText(g, en ? "Live / Vision" : "本局 / 视野", new RectangleF(x + 422, 101, 105, 22), 9, Color.LightSlateGray);
        for (int index = 0; index < Math.Max(5, members.Count); index++)
        {
            // Two-team modes with more than five players fit in the same panel.
            int rows = Math.Max(5, members.Count);
            float rowHeight = 490f / rows;
            if (index >= members.Count) continue;
            var rowState = g.Save();
            g.TranslateTransform(0, 126 + index * rowHeight);
            g.ScaleTransform(1, rowHeight / 98f);
            float y = 0;
            GameTeamMember member = members[index];
            _players.TryGetValue(MemberKey(member), out var player);
            using var background = new SolidBrush(index % 2 == 0 ? Color.FromArgb(25, 33, 48) : Color.FromArgb(21, 29, 43));
            g.FillRectangle(background, x, y, 526, 95);
            float iconSize = 43;
            if (_icons.TryGetValue(member.ChampionId, out var icon)) g.DrawImage(icon, x + 10, y + 10, iconSize, iconSize);
            else { using var placeholder = new SolidBrush(Color.FromArgb(43, 57, 78)); g.FillRectangle(placeholder, x + 10, y + 10, iconSize, iconSize); }
            DrawText(g, player?.Name ?? member.SummonerName, new RectangleF(x + 61, y + 7, 119, 23), 10, Color.White, true);
            DrawText(g, member.ChampionId > 0 ? _champions.GetDisplayName(member.ChampionId) : (en ? "Unknown champion" : "英雄待获取"),
                new RectangleF(x + 61, y + 29, 119, 20), 9, accent);
            DrawText(g, ChampionRateText(player, en),
                new RectangleF(x + 61, y + 49, 119, 12), 7, Color.LightSlateGray);
            DrawText(g, player is { ChampionGames: > 0 } ? RecordCounts(player.ChampionWins, player.ChampionLosses, en) : "—",
                new RectangleF(x + 61, y + 61, 119, 11), 7, Color.LightSlateGray);
            DrawText(g, member.IsBot ? (en ? "Bot" : "机器人") : RankText(player?.Rank, en),
                new RectangleF(x + 186, y + 9, 111, 24), 10, Color.FromArgb(234, 205, 145));
            DrawText(g, RankRateText(player?.Rank, en),
                new RectangleF(x + 186, y + 35, 111, 18), 8, Color.LightSlateGray);
            DrawText(g, player?.Rank is { TotalGames: > 0, HasWinLossRecord: true } rank ? RecordCounts(rank.Wins, rank.Losses, en) : "—",
                new RectangleF(x + 186, y + 53, 111, 18), 7, Color.LightSlateGray);
            if (player?.RecentResults is { Count: > 0 } results)
                for (int i = 0; i < results.Count; i++)
                {
                    using var brush = new SolidBrush(results[i] ? Color.FromArgb(63, 183, 149) : Color.FromArgb(223, 96, 114));
                    g.FillRectangle(brush, x + 299 + i * 10, y + 15, 7, 13);
                }
            else DrawText(g, "—", new RectangleF(x + 299, y + 9, 110, 22), 10, Color.LightSlateGray);
            var rating = player?.History.Assessment;
            string kdaScope = rating?.UsesAllModes == true ? (en ? "All KDA" : "全模式KDA") : (en ? "KDA" : "近50场 KDA");
            if (rating is { HasEnoughSample: true })
            {
                string grade = en ? $"{(rating.IsComposite ? "Form" : "KDA")} {rating.Score}" :
                    $"{RecentPerformanceLabelFormatter.GetText(rating)} {rating.Score}分";
                DrawText(g, grade, new RectangleF(x + 422, y + 61, 103, 16), 8,
                    rating.Label == RecentPerformanceLabel.Upper ? Color.MediumAquamarine : Color.LightSteelBlue);
            }
            DrawText(g, player?.RecentKda is double kda ? $"{kdaScope} {kda:0.00}" : $"{kdaScope} —",
                new RectangleF(x + 299, y + 32, 110, 20), 9, Color.LightGray);
            DrawText(g, RecentRecordText(player, en), new RectangleF(x + 299, y + 51, 110, 13), 7,
                player is { HistoryLoaded: true, HistoryComplete: false } ? Color.FromArgb(234, 205, 145) : Color.LightSlateGray);
            DrawText(g, RecentAverageText(player, en), new RectangleF(x + 299, y + 64, 110, 11), 6,
                Color.LightSlateGray);
            var scores = FindScore(_scores, player?.Name ?? member.SummonerName, member.SummonerName, blue ? "ORDER" : "CHAOS");
            DrawText(g, LiveKdaText(scores),
                new RectangleF(x + 422, y + 9, 103, 22), 10, Color.White);
            DrawText(g, scores == null ? "—" : $"{(en ? "CS" : "补刀")} {scores.CreepScore?.ToString() ?? "—"} · {(en ? "VS" : "视野")} {VisionText(scores)}",
                new RectangleF(x + 422, y + 36, 103, 24), 8, Color.LightSlateGray);
            DrawLoadout(g, scores?.Loadout, x + 10, y + 76, en);
            g.Restore(rowState);
        }
    }

    internal static string ChampionRateText(BattleOverlayPlayer? player, bool en) =>
        player?.ChampionWinRate is double rate ? $"{(en ? "Sample" : "样本")} {rate:0.#}%" : "—";

    internal static string RankText(RankedQueue? rank, bool en) => rank == null ? "—" :
        RankedDisplayFormatter.FormatCompact(rank, en) +
        (RankedDisplayRules.HasRank(rank) ? $" {rank.LeaguePoints}LP" : "");

    internal static string RecentRecordText(BattleOverlayPlayer? player, bool en)
    {
        if (player is { HistoryLoaded: false, RetryHistory: not null }) return en ? "History unavailable" : "战绩暂不可用";
        if (player?.HistoryLoaded != true) return en ? "Loading history…" : "战绩读取中…";
        var history = player.History;
        string status = player.HistoryComplete ? "" : en ? " · partial" : " · 待核验";
        if (history.RecentGames == 0) return (en ? "No samples" : "暂无样本") + status;
        if (!player.HistoryComplete) return en ? $"Partial · {history.RecentWins}W {history.RecentLosses}L"
            : $"待核验 · {history.RecentWins}胜{history.RecentLosses}负";
        return (en ? $"{history.RecentWins}W {history.RecentLosses}L · {history.RecentWinRate:0.#}%"
            : $"{history.RecentWins}胜{history.RecentLosses}负 · {history.RecentWinRate:0.#}%");
    }

    internal static string RecentAverageText(BattleOverlayPlayer? player, bool en)
    {
        var history = player?.History;
        if (history?.AverageKills is not double kills) return en ? "Average K/D/A —" : "场均 K/D/A —";
        return $"{(en ? "Avg" : "场均")} {kills:0.#}/{history.AverageDeaths:0.#}/{history.AverageAssists:0.#}";
    }

    internal static string RankRateText(RankedQueue? rank, bool en)
    {
        if (rank is not { TotalGames: > 0, HasWinLossRecord: true }) return "—";
        string queue = rank.QueueType == RankedQueues.Flex5x5 ? (en ? "Flex" : "灵活") : (en ? "Solo" : "单双");
        return $"{queue} {rank.WinRate:0.#}%";
    }

    internal static string RecordCounts(int wins, int losses, bool en) => en
        ? $"{wins}W {losses}L / {wins + losses}G" : $"{wins}胜{losses}负 / {wins + losses}场";

    internal static string LiveKdaText(LiveScoreboardPlayer? scores) =>
        $"{scores?.Kills?.ToString() ?? "—"} / {scores?.Deaths?.ToString() ?? "—"} / {scores?.Assists?.ToString() ?? "—"}";

    internal static string RankSourceText(int queueId, bool en) => queueId switch
    {
        440 => en ? "Flex" : "灵活组排",
        420 => en ? "Solo/Duo" : "单双排",
        _ => en ? "Solo/Duo reference" : "参考单双排"
    };

    private void DrawLoadout(Graphics g, LiveGameLoadout? loadout, float x, float y, bool en)
    {
        if (loadout?.Keystone == null && loadout?.PrimaryRuneTree == null && loadout?.SecondaryRuneTree == null)
        {
            bool noRunes = _session?.QueueId is 2400 or 3270 ||
                _session?.GameMode.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase) == true;
            DrawText(g, noRunes ? (en ? "No standard runes in this mode" : "此模式无常规符文") : (en ? "Runes unavailable" : "天赋未提供"),
                new RectangleF(x, y, 250, 20), 8, Color.LightSlateGray);
        }
        else
        {
            DrawText(g, en ? "Runes" : "天赋", new RectangleF(x, y, 32, 20), 8, Color.LightSlateGray);
            DrawAbility(g, loadout.Keystone, true, x + 33, y, 101);
            DrawAbility(g, loadout.PrimaryRuneTree, true, x + 140, y, 62);
            DrawAbility(g, loadout.SecondaryRuneTree, true, x + 205, y, 62);
        }
        DrawText(g, en ? "Spells" : "技能", new RectangleF(x + 272, y, 34, 20), 8, Color.LightSlateGray);
        DrawAbility(g, loadout?.SpellOne, false, x + 308, y, 91);
        DrawAbility(g, loadout?.SpellTwo, false, x + 406, y, 96);
    }

    private void DrawAbility(Graphics g, LiveGameAbility? ability, bool rune, float x, float y, float width)
    {
        string key = $"{(rune ? "rune" : "spell")}:{ability?.Id ?? 0}";
        if (_loadoutIcons.TryGetValue(key, out var image)) g.DrawImage(image, x, y, 18, 18);
        else
        {
            using var brush = new SolidBrush(Color.FromArgb(43, 57, 78));
            g.FillRectangle(brush, x, y, 18, 18);
        }
        DrawText(g, string.IsNullOrWhiteSpace(ability?.Name) ? "—" : ability.Name,
            new RectangleF(x + 21, y, width - 21, 20), 8, Color.FromArgb(189, 203, 223));
    }

    internal static LiveScoreboardPlayer? FindScore(IReadOnlyList<LiveScoreboardPlayer>? scores, string name, string fallback, string team)
    {
        return BattleScoreboardMatcher.Find(scores, name, fallback, team);
    }

    private static void DrawText(Graphics g, string text, RectangleF bounds, float size, Color color, bool bold = false)
    {
        using var font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, brush, bounds, format);
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        StopTracking();
        IsDisposed = true;
        UiLanguage.Changed -= LanguageChanged;
        _timer.Dispose();
        _frameTimer.Dispose();
        foreach (var image in _icons.Values) image.Dispose(); _icons.Clear();
        foreach (var image in _loadoutIcons.Values) image.Dispose(); _loadoutIcons.Clear();
    }
}
