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
        UiTheme.Changed += ThemeChanged;
    }

    private readonly IGameOverlayBridge? _overlay;
    internal Size ClientSize { get; set; } = new(DesignWidth, DesignHeight);
    public bool IsDisposed { get; private set; }

    internal void DrawToBitmap(Bitmap bitmap, Rectangle bounds)
    {
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        using var args = new PaintEventArgs(graphics, bounds);
        OnPaint(args);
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

    private void ThemeChanged(object? sender, EventArgs args) => InvalidateFrame();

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
        InvalidateFrame();
    }

    private void InvalidateFrame()
    {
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
        var original = g.Save();
        try
        {
            g.ScaleTransform(ClientSize.Width / (float)DesignWidth, ClientSize.Height / (float)DesignHeight);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var c = new BoardCanvas(g);
            c.Backdrop(DesignWidth, DesignHeight);
            c.Banner(Local("对局详情", "Match details"), ModeLabel(_session), _hotkeyText, DesignWidth, 54);

            bool en = UiLanguage.IsEnglish;
            var blue = _session?.TeamOne ?? [];
            var red = _session?.TeamTwo ?? [];
            var roster = blue.Concat(red);
            // 账号唯一匹配时才给本人卡片描金边，经典版继续沿用客户端的行序。
            string? self = !string.IsNullOrWhiteSpace(_account) && roster.Count(m => m.Puuid == _account) == 1
                ? _account : null;
            const int margin = 20, gap = 12, teamWidth = (DesignWidth - margin * 2 - gap) / 2;
            int rows = Math.Max(5, Math.Max(blue.Count, red.Count));
            DrawTeam(c, blue, margin, teamWidth, rows, true, self, en);
            DrawTeam(c, red, DesignWidth - margin - teamWidth, teamWidth, rows, false, self, en);
            if (blue.Count + red.Count == 0)
                c.Text(Local("正在等待本局阵容，进入对局后自动加载…", "Waiting for the game roster…"),
                    0, DesignHeight / 2 - 18, DesignWidth, 36, 18, c.Soft, true, StringAlignment.Center);

            string queue = RankSourceText(_session?.QueueId ?? 0, en);
            c.Fill(26, 622, DesignWidth - 52, 1, c.Rule);
            c.Text(en ? $"Rank / season: {queue} · Last 50 KDA / champion rate: same mode first, all modes if unavailable, excluding custom · Up to {MatchDataPolicy.LiveSummaryLimit} summaries"
                : $"段位 / 赛季战绩：{queue}  ·  近50场KDA / 英雄胜率：同模式优先，无样本转全模式（排除自定义） · 最多{MatchDataPolicy.LiveSummaryLimit}条摘要",
                26, 625, DesignWidth - 52, 19, 12, c.Soft);
            int ready = _players.Values.Count(player => !player.Member.IsBot &&
                !string.IsNullOrWhiteSpace(player.Member.Puuid) && player.HistoryLoaded && player.HistoryComplete);
            int total = roster.Count(member => !member.IsBot && !string.IsNullOrWhiteSpace(member.Puuid));
            int cached = _players.Values.Count(player => player.HistoryFromCache);
            var latest = _players.Values.Select(player => player.HistoryAcquiredAt).Max();
            string timestamp = latest?.ToLocalTime().ToString("HH:mm") ?? "—";
            c.Text(en ? $"Summaries: {ready}/{total} · Cached: {cached} · Latest: {timestamp} · Limited sample · Aggregate KDA · Missing: —"
                : $"摘要已就绪 {ready}/{total} 人 · 缓存 {cached} 人 · 最近获取 {timestamp} · 有限样本 · KDA按总击杀助攻 / 总死亡计算 · 缺失显示 —",
                26, 644, DesignWidth - 52, 19, 11.5f, c.Muted);
        }
        finally { g.Restore(original); }
    }

    private void DrawTeam(BoardCanvas c, IReadOnlyList<GameTeamMember> members, int x, int width, int rows,
        bool blue, string? self, bool en)
    {
        Color accent = blue ? c.Blue : c.Red;
        c.TeamHeader(x, 54, width, 32, accent);
        string title = blue ? Local("蓝方", "Blue team") : Local("红方", "Red team");
        if (self != null)
            title += members.Any(m => m.Puuid == self) ? Local(" · 我方", " · My team") : Local(" · 敌方", " · Enemy");
        c.Text(title, x + 21, 54, width - 33, 32, 15, accent, true);
        const int rankX = 187, recentX = 303, liveX = 424;
        c.Text(Local("玩家 / 英雄", "Player / Champion"), x + 10, 86, 170, 24, 11.5f, c.Soft);
        c.Text(Local("段位 / 赛季", "Rank / Season"), x + rankX, 86, 111, 24, 11.5f, c.Soft);
        c.Text(Local("近10场 / 近50场KDA", "Recent / Last 50 KDA"), x + recentX, 86, 118, 24, 11.5f, c.Soft);
        c.Text(Local("本局 / 视野", "Live / Vision"), x + liveX, 86, 102, 24, 11.5f, c.Soft);

        // 两侧共用行高，超过五人时只压缩纵向间距和内容，不截断玩家或技能栏。
        const float top = 110, stride = 102, cardHeight = 97;
        float scale = 5f / rows;
        var g = c.Graphics;
        for (int index = 0; index < members.Count; index++)
        {
            GameTeamMember member = members[index];
            bool mine = self != null && !member.IsBot && member.Puuid == self;
            _players.TryGetValue(MemberKey(member), out var player);
            float y = top + index * stride * scale;
            c.PlayerCard(x, y, width, cardHeight * scale, accent, mine);
            var rowState = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(1, scale);
            g.SetClip(new RectangleF(0, 0, width, cardHeight), CombineMode.Intersect);

            c.Portrait(_icons.GetValueOrDefault(member.ChampionId), 10, 10, 42, mine ? c.Mine : accent);
            c.Text(player?.Name ?? member.SummonerName, 60, 4, 122, 20, 14, mine ? c.Mine : c.Ink, true);
            c.Text(member.ChampionId > 0 ? _champions.GetDisplayName(member.ChampionId) : Local("英雄待获取", "Unknown champion"),
                60, 24, 122, 17, 12, accent);
            c.Text(ChampionRateText(player, en), 60, 41, 122, 14, 10.5f, c.Soft);
            c.Text(player is { ChampionGames: > 0 } ? RecordCounts(player.ChampionWins, player.ChampionLosses, en) : "—",
                60, 55, 122, 14, 10.5f, c.Muted);

            string rankName = member.IsBot ? Local("机器人", "Bot") : RankText(player?.Rank, en);
            c.Text(rankName, rankX, 4, 111, 21, c.Measure(rankName, 13) <= 111 ? 13 : 11, c.Soft);
            c.Text(RankRateText(player?.Rank, en), rankX, 26, 111, 18, 11.5f, c.Soft);
            c.Text(player?.Rank is { TotalGames: > 0, HasWinLossRecord: true } rank ? RecordCounts(rank.Wins, rank.Losses, en) : "—",
                rankX, 44, 111, 18, 10.5f, c.Muted);

            if (player?.RecentResults is { Count: > 0 } results)
            {
                float step = Math.Min(11, 112f / results.Count);
                for (int i = 0; i < results.Count; i++)
                    c.Pill(recentX + i * step, results[i] ? 9 : 14, step * .72f, results[i] ? 12 : 7, results[i] ? c.Teal : c.Red);
            }
            else c.Text("—", recentX, 4, 115, 20, 13, c.Muted);
            var rating = player?.History.Assessment;
            string kdaScope = rating?.UsesAllModes == true ? (en ? "All KDA" : "全模式KDA") : (en ? "KDA" : "近50场 KDA");
            c.Text(player?.RecentKda is double kda ? $"{kdaScope} {kda:0.00}" : $"{kdaScope} —",
                recentX, 24, 117, 17, 12, c.Ink);
            c.Text(RecentRecordText(player, en), recentX, 41, 117, 14, 10.5f,
                player is { HistoryLoaded: true, HistoryComplete: false } ? c.Mine : c.Soft);
            c.Text(RecentAverageText(player, en), recentX, 55, 117, 14, 10, c.Muted);

            var scores = FindScore(_scores, player?.Name ?? member.SummonerName, member.SummonerName, blue ? "ORDER" : "CHAOS");
            c.Text(LiveKdaText(scores), liveX, 4, 102, 21, 14, c.Ink, true);
            c.Text(scores == null ? "—" : $"{(en ? "CS" : "补刀")} {scores.CreepScore?.ToString() ?? "—"} · {(en ? "VS" : "视野")} {VisionText(scores)}",
                liveX, 26, 102, 18, 10.5f, c.Soft);
            if (rating is { HasEnoughSample: true })
            {
                string grade = en ? $"{(rating.IsComposite ? "Form" : "KDA")} {rating.Score}" :
                    $"{RecentPerformanceLabelFormatter.GetText(rating)} {rating.Score}分";
                var color = rating.Label == RecentPerformanceLabel.Upper ? c.Teal : c.Soft;
                float badgeWidth = Math.Min(102, c.Measure(grade, 11, true) + 14);
                c.Pill(liveX, 47, badgeWidth, 18, Color.FromArgb(24, color));
                c.Text(grade, liveX, 47, badgeWidth, 18, 11, color, true, StringAlignment.Center);
            }

            c.Fill(10, 71, width - 20, 1, c.Rule);
            DrawLoadout(c, scores?.Loadout, 10, 74);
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

    private void DrawLoadout(BoardCanvas c, LiveGameLoadout? loadout, float x, float y)
    {
        if (loadout?.Keystone == null && loadout?.PrimaryRuneTree == null && loadout?.SecondaryRuneTree == null)
        {
            bool noRunes = _session?.QueueId is 2400 or 3270 ||
                _session?.GameMode.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase) == true;
            c.Text(noRunes ? Local("此模式无常规符文", "No standard runes in this mode") : Local("天赋未提供", "Runes unavailable"),
                x, y, 276, 19, 10.5f, c.Muted);
        }
        else
        {
            c.Text(Local("天赋", "Runes"), x, y, 34, 19, 10.5f, c.Muted);
            DrawAbility(c, loadout.Keystone, true, x + 36, y, 98);
            DrawAbility(c, loadout.PrimaryRuneTree, true, x + 137, y, 70);
            DrawAbility(c, loadout.SecondaryRuneTree, true, x + 210, y, 70);
        }
        c.Text(Local("技能", "Spells"), x + 284, y, 34, 19, 10.5f, c.Muted);
        DrawAbility(c, loadout?.SpellOne, false, x + 320, y, 94);
        DrawAbility(c, loadout?.SpellTwo, false, x + 418, y, 96);
    }

    private void DrawAbility(BoardCanvas c, LiveGameAbility? ability, bool rune, float x, float y, float width)
    {
        string key = $"{(rune ? "rune" : "spell")}:{ability?.Id ?? 0}";
        var image = _loadoutIcons.GetValueOrDefault(key);
        if (image == null) c.Pill(x + 1, y + 3, 13, 13, c.Rule);
        else if (rune) c.Graphics.DrawImage(image, x, y + 1, 17, 17);
        else c.Portrait(image, x, y + 1, 17, c.Muted);
        string name = string.IsNullOrWhiteSpace(ability?.Name) ? "—" : ability.Name;
        c.Text(name, x + 20, y, width - 20, 19, c.Measure(name, 10.5f) <= width - 20 ? 10.5f : 9.5f, c.Soft);
    }

    internal static LiveScoreboardPlayer? FindScore(IReadOnlyList<LiveScoreboardPlayer>? scores, string name, string fallback, string team)
    {
        return BattleScoreboardMatcher.Find(scores, name, fallback, team);
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        StopTracking();
        IsDisposed = true;
        UiLanguage.Changed -= LanguageChanged;
        UiTheme.Changed -= ThemeChanged;
        _timer.Dispose();
        _frameTimer.Dispose();
        foreach (var image in _icons.Values) image.Dispose(); _icons.Clear();
        foreach (var image in _loadoutIcons.Values) image.Dispose(); _loadoutIcons.Clear();
    }
}
