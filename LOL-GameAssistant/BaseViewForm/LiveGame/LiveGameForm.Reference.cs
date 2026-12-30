using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LiveGameForm
{
    private readonly AntdUI.Label _teamOverview1 = CreateOverviewLabel();
    private readonly AntdUI.Label _teamOverview2 = CreateOverviewLabel();
    private readonly AntdUI.Label _gameSubtitle = CreateOverviewLabel();
    private string _modeDescription = "双方阵容";
    private string? _encounterSelfPuuid;
    private string? _encounterHistoryOwner;
    private IReadOnlyList<MatchHistoryGame>? _ownEncounterHistory;
    private bool _ownEncounterUnavailable;
    private CancellationTokenSource? _encounterRead;
    private IReadOnlyList<MatchHistoryGame>? _lastEncounterInput;
    private string? _lastEncounterOwner;
    private bool _lastEncounterUnavailable;

    private void ResetEncounterHistory()
    {
        _encounterRead?.Cancel();
        _encounterRead?.Dispose();
        _encounterRead = null;
        _encounterHistoryOwner = null;
        _ownEncounterHistory = null;
        _ownEncounterUnavailable = false;
    }

    private void UpdateRecentEncounters() => UpdateRecentEncountersFor(null);

    private void UpdateRecentEncountersFor(HashSet<LivePlayerForm>? dirty)
    {
        if (IsDisposed) return;
        var cards = panelTeam1.Controls.OfType<LivePlayerForm>().Concat(panelTeam2.Controls.OfType<LivePlayerForm>()).ToArray();
        string owner = $"{PlayerHistorySession.Key}:{_encounterSelfPuuid}";
        if (_encounterHistoryOwner != owner)
        {
            ResetEncounterHistory();
            _encounterHistoryOwner = owner;
        }
        var ownCard = cards.FirstOrDefault(card => card.Puuid == _encounterSelfPuuid);
        var ownHistory = ownCard?.RecentEncounterHistory ?? _ownEncounterHistory;
        if (ownHistory == null && (_ownEncounterUnavailable || ownCard?.RecentEncounterUnavailable == true) && !string.IsNullOrWhiteSpace(_encounterSelfPuuid))
        {
            // A shared retry may have succeeded after an earlier failure. Recover from it.
            var snapshot = PlayerHistoryRepository.For(_matchHistoryService).Peek(_encounterSelfPuuid, MatchDataPolicy.LiveSummaryLimit);
            if (snapshot?.Available == true)
            {
                ownHistory = _ownEncounterHistory = LivePlayerForm.SelectEncounterHistory(snapshot.Data!);
                _ownEncounterUnavailable = false;
            }
        }
        // When self is a roster card, its summary request is the sole authority for load/failure state.
        // Otherwise (spectating), await the shared repository independently.
        if (ownCard == null && ownHistory == null && _encounterRead == null && !_ownEncounterUnavailable && !string.IsNullOrWhiteSpace(_encounterSelfPuuid))
            _ = ReadOwnEncounterHistoryAsync(_encounterSelfPuuid, owner);
        // The read may complete synchronously from the shared repository.
        ownHistory ??= _ownEncounterHistory;
        bool ownUnavailable = ownHistory == null && (ownCard?.RecentEncounterUnavailable ?? _ownEncounterUnavailable);
        bool ownChanged = !ReferenceEquals(_lastEncounterInput, ownHistory) ||
            _lastEncounterOwner != owner || _lastEncounterUnavailable != ownUnavailable;
        _lastEncounterInput = ownHistory;
        _lastEncounterOwner = owner;
        _lastEncounterUnavailable = ownUnavailable;
        var ownGames = ownHistory?.ToDictionary(game => game.GameId);
        foreach (var card in cards)
        {
            card.SetClassicSide(_sidesKnown ? card.Parent == panelTeam2 : null, _encounterSelfPuuid);
            if (dirty == null || ownChanged || dirty.Contains(card))
                card.UpdateEncounterArchive(_encounterSelfPuuid, ownGames, ownUnavailable);
        }
        SyncDisplayLayout(ownChanged ? null : dirty);
    }

    private async Task ReadOwnEncounterHistoryAsync(string puuid, string owner)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token);
        _encounterRead = cancellation;
        try
        {
            var snapshot = await PlayerHistoryRepository.For(_matchHistoryService).GetBatchAsync(puuid, cancellation.Token, limit: MatchDataPolicy.LiveSummaryLimit);
            if (IsDisposed || owner != _encounterHistoryOwner || _encounterRead != cancellation) return;
            _ownEncounterHistory = snapshot.Available ? LivePlayerForm.SelectEncounterHistory(snapshot.Data!) : null;
            _ownEncounterUnavailable = !snapshot.Available;
        }
        catch (OperationCanceledException)
        {
            // Only changing context or disposing this view cancels this wait; neither is a data failure.
        }
        catch (Exception error)
        {
            if (!IsDisposed && owner == _encounterHistoryOwner && _encounterRead == cancellation)
                _ownEncounterUnavailable = true;
            RuntimeDiagnostics.Report("遇见检测", "本人战绩暂不可用", error.Message);
        }
        finally
        {
            if (_encounterRead == cancellation)
            {
                _encounterRead = null;
                bool canceled = cancellation.IsCancellationRequested;
                cancellation.Dispose();
                if (!IsDisposed && !canceled) UpdateRecentEncounters();
            }
        }
    }

    private static AntdUI.Label CreateOverviewLabel() => new()
    {
        AutoSize = false,
        BackColor = Color.Transparent,
        Font = new Font(UiMetrics.FontFamily, 9F),
        ForeColor = UiTheme.Palette.TextSecondary
    };

    private void ConfigureReferenceOverview()
    {
        infoBar.Controls.Add(_gameSubtitle);
        _gameSubtitle.Visible = false;
        lblGameInfo.Padding = new Padding(8, 0, 0, 0);
        lblGameInfo.AutoEllipsis = true;
        lblGameInfo.TextMultiLine = false;
        void Configure(GradientPanel header, AntdUI.Label title, AntdUI.Label tag, AntdUI.Label overview, Color color)
        {
            header.Controls.Add(overview);
            overview.AutoEllipsis = true;
            overview.TextMultiLine = false;
            title.AutoEllipsis = tag.AutoEllipsis = true;
            title.TextMultiLine = tag.TextMultiLine = false;
            title.Dock = DockStyle.None;
            var crest = new TeamCrest(color);
            header.Controls.Add(crest);
            void Layout()
            {
                if (header.IsDisposed || header.Disposing) return;
                int Px(int value) => WindowLayout.Px(header, value);
                crest.SetBounds(Px(10), Px(3), Px(22), Px(26));
                LayoutTeamQueueTag(header, title, tag, overview);
            }
            header.Resize += (_, _) => Layout();
            header.DpiChangedAfterParent += (_, _) => Layout();
            tag.TextChanged += (_, _) => Layout();
            tag.VisibleChanged += (_, _) => Layout();
            Layout();
        }
        Configure(headerTeam1, lblTeamTitle1, _teamQueueTag1, _teamOverview1, Color.FromArgb(74, 180, 255));
        Configure(headerTeam2, lblTeamTitle2, _teamQueueTag2, _teamOverview2, Color.FromArgb(255, 149, 162));
        panelTeam1.ControlAdded += (_, _) => { if (!_changingTeams && !Disposing) UpdateTeamOverview(); };
        panelTeam2.ControlAdded += (_, _) => { if (!_changingTeams && !Disposing) UpdateTeamOverview(); };
        panelTeam1.ControlRemoved += (_, _) => { if (!_changingTeams && !Disposing) UpdateTeamOverview(); };
        panelTeam2.ControlRemoved += (_, _) => { if (!_changingTeams && !Disposing) UpdateTeamOverview(); };
        UpdateTeamOverview();
    }

    internal static string DescribeTeam(IEnumerable<LivePlayerForm> players)
    {
        var cards = players.ToArray();
        var levels = cards.Where(c => c.PlayerLevel.HasValue).Select(c => c.PlayerLevel!.Value).ToArray();
        int samples = cards.Sum(c => c.RecentSampleSize);
        string level = levels.Length == 0 ? "—" : $"{levels.Average():0}";
        string rate = samples == 0 ? "—" : $"{100.0 * cards.Sum(c => c.RecentWins) / samples:0}%";
        return $"平均等级  {level}   |   近期胜率  {rate}";
    }

    private void UpdateTeamOverview()
    {
        UpdateOverviewLabels();
        SyncDisplayLayout();
    }

    private void UpdateOverviewLabels()
    {
        _teamOverview1.Text = DescribeTeam(panelTeam1.Controls.OfType<LivePlayerForm>());
        _teamOverview2.Text = DescribeTeam(panelTeam2.Controls.OfType<LivePlayerForm>());
        int count = panelTeam1.Controls.OfType<LivePlayerForm>().Count() + panelTeam2.Controls.OfType<LivePlayerForm>().Count();
        _gameSubtitle.Text = count == 0 ? "等待进入大厅、选人或对局" : $"{_modeDescription}  |  {panelTeam1.Controls.OfType<LivePlayerForm>().Count()}v{panelTeam2.Controls.OfType<LivePlayerForm>().Count()}  |  {count} 名玩家  |  {(_historyFilter == LOL_GameAssistant.Domain.Matches.LiveHistoryFilter.CurrentMode ? "每人当前模式最近 10 场" : "每人最近 10 场战绩")}";
        _teamQueueTip.SetToolTip(lblGameInfo, _gameSubtitle.Text);
        _gameSubtitle.ForeColor = UiTheme.Palette.TextSecondary;
    }

    private sealed class TeamCrest : Control
    {
        private readonly Color _color;

        internal TeamCrest(Color color)
        {
            _color = color;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            BackColor = Color.Transparent;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.ScaleTransform(Width / 44F, Height / 52F);
            using var brush = new SolidBrush(_color);
            e.Graphics.FillPolygon(brush, [new(22, 8), new(29, 22), new(27, 36), new(22, 45), new(17, 36), new(15, 22)]);
            e.Graphics.FillPolygon(brush, [new(2, 10), new(14, 22), new(14, 32), new(6, 25)]);
            e.Graphics.FillPolygon(brush, [new(42, 10), new(30, 22), new(30, 32), new(38, 25)]);
            e.Graphics.FillPolygon(brush, [new(10, 5), new(18, 15), new(14, 19)]);
            e.Graphics.FillPolygon(brush, [new(34, 5), new(26, 15), new(30, 19)]);
        }
    }
}
