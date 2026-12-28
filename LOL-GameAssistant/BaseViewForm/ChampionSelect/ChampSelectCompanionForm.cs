using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Helper;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Button = AntdUI.Button;
using Label = AntdUI.Label;
using Panel = AntdUI.Panel;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>选人阶段的伴随窗，跟随 LeagueClientUx 窗口移动、缩放和最小化。</summary>
internal sealed class ChampSelectCompanionForm : BorderlessAntdWindow, IThemeAware
{
    private readonly IChampionSelectService _selection;
    private readonly ILobbyService _lobby;
    private readonly IClientFeatureService _features;
    private readonly IChampionCatalog _champions;
    private readonly IPlayerProfileService _players;
    private readonly IRankedStatsService _ranked;
    private readonly IMatchHistoryService _matches;
    private readonly IApplicationSettingsStore _settings;
    private readonly Func<Rectangle?> _clientBounds;
    private readonly Func<bool> _clientTopMost;
    private readonly Func<CancellationToken, Task<string>> _openBuildPicker;
    private Task? _buildEntryTask;
    private IntPtr _clientWindow;
    private bool _expandOverClient;
    private readonly Button _fold;
    private readonly Button _edgeTab = new()
    {
        Text = "队友", Name = "companionEdgeTab", BackColor = Color.FromArgb(53, 66, 90),
        ForeColor = Color.White, Visible = false
    };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    private readonly CancellationTokenSource _lifetime = new();

    private readonly ToolTip _ratingTip = new() { AutoPopDelay = 24000, InitialDelay = 350 };
    private readonly FlowLayoutPanel _cards = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(9)
    };

    private readonly Button _chooseBuild = new()
    {
        Dock = DockStyle.Right,
        Width = 132,
        Text = "一键选择符文装备",
        BackColor = Color.FromArgb(53, 66, 90),
        ForeColor = Color.White
    };

    private readonly Label _buildStatus = new()
    {
        Dock = DockStyle.Bottom,
        Height = 36,
        Visible = false,
        ForeColor = Color.LightGray,
        AutoEllipsis = true,
        Padding = new Padding(7, 3, 7, 0)
    };

    private readonly AntdUI.Label _automation = new() { Dock = DockStyle.Bottom, Height = 44, TextMultiLine = true, ForeColor = Color.LightGray };
    private readonly Panel _mayhemBench = new() { Dock = DockStyle.Bottom, Height = 150, Visible = false, Padding = new Padding(7, 4, 7, 4) };
    private readonly Label _benchStatus = new() { Dock = DockStyle.Top, Height = 38, ForeColor = Color.White };
    private readonly FlowLayoutPanel _benchChoices = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
    private string _lastBench = "<unloaded>";
    private string _benchMessage = "";
    private bool _swapping;
    private bool _tracking;
    private bool _loading;
    private bool _selectionLoading;
    private bool _modeLoading;
    private bool? _isMayhem;
    private bool _isAram;
    private ChampionSelectionSnapshot? _lastSelection;
    private int _analysisQueueId;
    private string _analysisMode = "";
    private CancellationTokenSource? _trackingCancellation;
    private int _trackingGeneration;
    private int _selectionRevision;
    private DateTimeOffset _lastAllyRefresh;
    private DateTimeOffset _nextModeRefresh;
    private string _lastRoster = "";
    private DateTimeOffset _lastRefresh;
    private DateTimeOffset _lastRosterDataAt;
    private int _languageRevision;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool HighPerformance { get; set; }

    /// <summary>初始化 ChampSelectCompanionForm 的实例状态。</summary>
    public ChampSelectCompanionForm() : this(
        AppCompositionRoot.ChampionSelectService, AppCompositionRoot.LobbyService,
        AppCompositionRoot.ClientFeatureService, AppCompositionRoot.ChampionCatalog,
        AppCompositionRoot.PlayerProfileService, AppCompositionRoot.RankedStatsService,
        AppCompositionRoot.MatchHistoryService, AppCompositionRoot.ApplicationSettingsStore)
    { }

    /// <summary>初始化 ChampSelectCompanionForm 的实例状态，并保存传入的依赖或数据。</summary>
    internal ChampSelectCompanionForm(IChampionSelectService selection, ILobbyService lobby,
        IClientFeatureService features, IChampionCatalog champions, IPlayerProfileService players,
        IRankedStatsService ranked, IMatchHistoryService matches, IApplicationSettingsStore settings,
        Func<Rectangle?>? clientBounds = null, Func<bool>? clientTopMost = null,
        Func<CancellationToken, Task<string>>? openBuildPicker = null)
    {
        _selection = selection;
        _lobby = lobby;
        _features = features;
        _champions = champions;
        _players = players;
        _ranked = ranked;
        _matches = matches;
        _settings = settings;
        _clientBounds = clientBounds ?? (() => TryGetClientBounds(out var bounds) ? bounds : null);
        _clientTopMost = clientTopMost ?? (() => IsClientWindowTopMost(_clientWindow));
        _openBuildPicker = openBuildPicker ?? (token => Program.GameMain.coachForm.OpenOpggBuildPickerAsync(token, owner: this));
        Text = "LOL 选人伴随窗";
        AntdWindowChrome.Configure(this, fitWorkingArea: false);
        EnableHitTest = false;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(22, 27, 39);
        ForeColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9);
        Size = new Size(280, 440);
        _mayhemBench.BackColor = Color.FromArgb(31, 39, 56);
        _mayhemBench.Controls.Add(_benchChoices);
        _mayhemBench.Controls.Add(_benchStatus);
        Controls.Add(_cards);
        Controls.Add(_mayhemBench);
        Controls.Add(_automation);
        Controls.Add(_buildStatus);
        var header = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Color.FromArgb(31, 39, 56) };
        header.Controls.Add(new AntdUI.Label
        {
            Text = "队友 · 近 20 场",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font(Font, FontStyle.Bold)
        });
        header.Controls.Add(_chooseBuild);
        var fold = new Button { Text = "‹", Width = 26, Dock = DockStyle.Left, Visible = false,
            AccessibleName = "收起队友面板" };
        fold.Click += (_, _) => { _expandOverClient = false; SyncClientVisibility(); };
        _edgeTab.Click += (_, _) => { _expandOverClient = true; SyncClientVisibility(); };
        header.Controls.Add(fold);
        _fold = fold;
        Controls.Add(header);
        var windowHeader = AntdWindowChrome.AddHeader(this, fitWorkingArea: false);
        Controls.Add(_edgeTab);
        _edgeTab.BringToFront();
        windowHeader.Name = "companionWindowHeader";
        windowHeader.Height = 34;
        windowHeader.Font = new Font("Microsoft YaHei UI", 9F);
        _chooseBuild.Click += async (_, _) => await ChooseBuildAsync();
        _timer.Tick += async (_, _) => await RefreshAsync();
        UiLanguage.Changed += LanguageChanged;
        UiTheme.Apply(this);
        Disposed += (_, _) =>
        {
            _lifetime.Cancel();
            _trackingCancellation?.Cancel();
            _trackingCancellation?.Dispose();
            UiLanguage.Changed -= LanguageChanged;
            _timer.Dispose();
            _ratingTip.Dispose();
            _lifetime.Dispose();
        };
    }

    /// <summary>显示浮窗时不抢占游戏或客户端的输入焦点。</summary>
    protected override bool ShowWithoutActivation => true;

    /// <summary>保留无激活或分层透明等浮窗需要的原生窗口标志。</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            return parameters;
        }
    }

    /// <summary>启动当前对象的持续跟踪流程。</summary>
    public void StartTracking()
    {
        if (IsDisposed || _tracking) return;
        _trackingGeneration++;
        _trackingCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _buildEntryTask = null;
        _chooseBuild.Enabled = true;
        _buildStatus.Visible = false;
        _loading = _selectionLoading = _modeLoading = _swapping = false;
        _isMayhem = null;
        _isAram = false;
        _lastSelection = null;
        _lastRefresh = _lastAllyRefresh = _nextModeRefresh = DateTimeOffset.MinValue;
        _tracking = true;
        RuntimeDiagnostics.Report("选人伴随窗", "跟踪中", "开关已启用，正在定位客户端窗口");
        _timer.Start();
        _ = RefreshSelectionAsync();
        _ = ResolveBenchModeAsync();
        _ = RefreshAsync();
    }

    /// <summary>停止持续跟踪并清理未完成的工作。</summary>
    public void StopTracking()
    {
        if (IsDisposed) return;
        _tracking = false;
        _expandOverClient = false;
        RuntimeDiagnostics.Report("选人伴随窗", "已停止", "未处于选人阶段或设置已关闭");
        _trackingGeneration++;
        _buildEntryTask = null;
        _trackingCancellation?.Cancel();
        _trackingCancellation?.Dispose();
        _trackingCancellation = null;
        _lastSelection = null;
        _timer.Stop();
        _lastRoster = "";
        _lastBench = "<unloaded>";
        _benchMessage = "";
        _mayhemBench.Visible = false;
        ControlLifetime.ClearAndDispose(_benchChoices);
        _buildStatus.Visible = false;
        _lastRosterDataAt = DateTimeOffset.MinValue;
        TopMost = false;
        Hide();
    }

    /// <summary>语言变化后刷新依赖本地化文本的界面。</summary>
    private void LanguageChanged(object? sender, EventArgs args)
    {
        _languageRevision++;
        _lastRoster = "";
        _lastBench = "<unloaded>";
        _benchMessage = "";
        _chooseBuild.Text = UiLanguage.IsEnglish ? "Runes & items" : "一键选择符文装备";
        _buildStatus.Visible = false;
        _lastRefresh = DateTimeOffset.MinValue;
        if (_lastSelection != null) RenderMayhemBench(_lastSelection);
        if (_tracking) _ = RefreshAsync();
    }

    /// <summary>异步刷新当前服务或界面负责的数据。</summary>
    private async Task RefreshAsync()
    {
        if (!SyncClientVisibility()) return;
        if (!_modeLoading && _isMayhem == null && DateTimeOffset.UtcNow >= _nextModeRefresh)
            _ = ResolveBenchModeAsync();
        if (_lastSelection != null) _ = RefreshAlliesAsync(_lastSelection);
        await RefreshSelectionAsync();
    }

    /// <summary>读取最新选人状态并更新选人相关内容。</summary>
    private async Task RefreshSelectionAsync()
    {
        if (!_tracking || IsDisposed) return;
        if (_selectionLoading) return;
        // 定位仍由原计时器驱动。节能模式收到首个选人快照后以推送为主，推送中断才补读。
        int fallbackMs = HighPerformance || _lastSelection == null ? 500 : 2500;
        if (DateTimeOffset.UtcNow - _lastRefresh < TimeSpan.FromMilliseconds(fallbackMs)) return;
        _lastRefresh = DateTimeOffset.UtcNow;
        _selectionLoading = true;
        int generation = _trackingGeneration;
        int revision = _selectionRevision;
        CancellationToken token = _trackingCancellation!.Token;
        try
        {
            ChampionSelectionSnapshot? selection = await _selection.GetSessionAsync(token);
            if (!IsCurrentTracking(generation) || token.IsCancellationRequested || revision != _selectionRevision) return;
            if (selection != null) ObserveChampionSelection(selection);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrentTracking(generation)) RuntimeDiagnostics.Report("备战席英雄", "读取失败", ex.Message);
        }
        finally { if (generation == _trackingGeneration) _selectionLoading = false; }
    }

    /// <summary>检查当前请求是否仍属于有效的跟踪周期。</summary>
    private bool IsCurrentTracking(int generation) => _tracking && !IsDisposed && generation == _trackingGeneration;

    /// <summary>选人推送到达后先更新按钮；队友资料与模式查询都不阻塞备战席。</summary>
    public void ObserveChampionSelection(ChampionSelectionSnapshot selection)
    {
        if (!_tracking || IsDisposed) return;
        _selectionRevision++;
        var previous = _lastSelection;
        _lastSelection = selection;
        if (previous != null && !previous.MyTeam.Select(m => m.ChampionId).SequenceEqual(selection.MyTeam.Select(m => m.ChampionId)))
            RefreshPerformanceRatings();
        if (!HighPerformance) _lastRefresh = DateTimeOffset.UtcNow;
        if (previous == null || !previous.BenchChampionIds.SequenceEqual(selection.BenchChampionIds))
            RenderMayhemBench(selection);
        _ = RefreshAlliesAsync(selection);
    }

    /// <summary>读取队友信息并更新队友卡片。</summary>
    private async Task RefreshAlliesAsync(ChampionSelectionSnapshot selection)
    {
        if (!_tracking || IsDisposed || _loading ||
            DateTimeOffset.UtcNow - _lastAllyRefresh < TimeSpan.FromSeconds(HighPerformance ? 1 : 4)) return;
        _lastAllyRefresh = DateTimeOffset.UtcNow;
        _loading = true;
        int languageRevision = _languageRevision;
        int generation = _trackingGeneration;
        try
        {
            string roster = $"{_analysisQueueId}:{_analysisMode}:{selection.LocalPlayerCellId}:" +
                string.Join("|", selection.MyTeam.Select(member => $"{member.CellId}:{member.Puuid}"));
            if (roster == _lastRoster && _cards.Controls.Count > 0 &&
                DateTimeOffset.UtcNow - _lastRosterDataAt < TimeSpan.FromSeconds(HighPerformance ? 30 : 60)) return;
            _lastRoster = roster;
            var config = _settings.Load();
            _automation.Text = UiLanguage.IsEnglish
                ? $"Auto ban: {(config.AutoBan ? string.Join(", ", config.BanChampions.Take(2)) : "Off")}\n" +
                  $"Auto pick: {(config.AutoPick ? string.Join(", ", config.PickChampions.Take(2)) : "Off")}"
                : $"自动禁用：{(config.AutoBan ? string.Join("、", config.BanChampions.Take(2)) : "关闭")}\n" +
                  $"自动选用：{(config.AutoPick ? string.Join("、", config.PickChampions.Take(2)) : "关闭")}";
            var allies = selection.MyTeam
                .Where(member => member.CellId != selection.LocalPlayerCellId)
                .Take(4).ToArray();
            _cards.SuspendLayout();
            var cards = new List<AntdUI.Label>();
            try
            {
                _ratingTip.RemoveAll();
                ControlLifetime.ClearAndDispose(_cards);
                foreach (var ally in allies)
                {
                    var card = new AntdUI.Label
                    {
                        Text = UiLanguage.T("队友资料加载中…"),
                        Width = Math.Max(200, _cards.ClientSize.Width - 20),
                        Height = 106,
                        Padding = new Padding(8),
                        Margin = new Padding(0, 0, 0, 5),
                        BackColor = UiTheme.Palette.SurfaceRaised,
                        ForeColor = UiTheme.Palette.TextPrimary,
                        TextMultiLine = true,
                        TextAlign = ContentAlignment.TopLeft
                    };
                    cards.Add(card);
                    _cards.Controls.Add(card);
                }
            }
            finally { _cards.ResumeLayout(); }
            await Task.WhenAll(allies.Select((ally, index) => LoadAllyAsync(ally, cards[index], text =>
            {
                if (IsCurrentTracking(generation) && roster == _lastRoster && languageRevision == _languageRevision && !cards[index].IsDisposed)
                    cards[index].Text = text;
            })));
            if (IsCurrentTracking(generation) && roster == _lastRoster) _lastRosterDataAt = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (IsCurrentTracking(generation)) _automation.Text = UiLanguage.T($"队友数据暂不可用：{ex.Message}"); }
        finally { if (generation == _trackingGeneration) _loading = false; }
    }

    /// <summary>确认当前队列是否支持大乱斗备选英雄功能。</summary>
    private async Task ResolveBenchModeAsync()
    {
        _modeLoading = true;
        int generation = _trackingGeneration;
        CancellationToken token = _trackingCancellation!.Token;
        try
        {
            // 并发读取，且每个选人阶段只在模式尚未确定时查询。
            var lobbyTask = _lobby.GetLobbyAsync(token);
            var gameTask = _lobby.GetCurrentSessionAsync(token);
            await Task.WhenAll(lobbyTask, gameTask);
            if (!IsCurrentTracking(generation) || token.IsCancellationRequested) return;
            LobbySnapshot? lobby = await lobbyTask;
            ActiveGameSnapshot? game = await gameTask;
            int queueId = game?.QueueId is > 0 ? game.QueueId : lobby?.QueueId ?? 0;
            string mode = !string.IsNullOrWhiteSpace(game?.GameMode) ? game.GameMode : lobby?.GameMode ?? "";
            if (queueId == 0 && string.IsNullOrWhiteSpace(mode)) return;
            _analysisQueueId = queueId;
            _analysisMode = mode;
            _isMayhem = queueId is 2400 or 3270 || mode.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase);
            _isAram = queueId == 450 || string.Equals(mode, "ARAM", StringComparison.OrdinalIgnoreCase);
            _lastBench = "<unloaded>";
            if (_lastSelection != null) RenderMayhemBench(_lastSelection);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrentTracking(generation)) RuntimeDiagnostics.Report("备战席模式", "等待模式信息", ex.Message);
        }
        finally
        {
            if (generation == _trackingGeneration)
            {
                _modeLoading = false;
                _nextModeRefresh = DateTimeOffset.UtcNow.AddSeconds(2);
            }
        }
    }

    /// <summary>展示海克斯大乱斗备选英雄及交换状态。</summary>
    private void RenderMayhemBench(ChampionSelectionSnapshot selection)
    {
        int[] ids = selection.BenchChampionIds.Where(id => id > 0).Distinct().ToArray();
        // 模式尚在读取时，只要客户端提供了备战英雄就先显示，避免额外的网络等待。
        bool showBench = _isMayhem == true || _isAram || (_isMayhem == null && ids.Length > 0);
        _mayhemBench.Visible = showBench;
        if (!showBench)
        {
            _lastBench = "<unloaded>";
            ControlLifetime.ClearAndDispose(_benchChoices);
            return;
        }
        string signature = string.Join(",", ids);
        if (signature == _lastBench) return;
        _lastBench = signature;
        string title = UiLanguage.IsEnglish
            ? $"{(_isMayhem == true ? "Hex Brawl" : _isAram ? "ARAM" : "Bench")} · available champions ({ids.Length})"
            : $"{(_isMayhem == true ? "海克斯大乱斗" : _isAram ? "极地大乱斗" : "备战席")} · 可交换英雄（{ids.Length}）";
        _benchStatus.Text = string.IsNullOrEmpty(_benchMessage) ? title : $"{title}\n{_benchMessage}";
        _benchChoices.SuspendLayout();
        try
        {
            ControlLifetime.ClearAndDispose(_benchChoices);
            if (ids.Length == 0)
            {
                _benchChoices.Controls.Add(new Label
                {
                    AutoSize = true,
                    ForeColor = UiTheme.Palette.TextSecondary,
                    Text = UiLanguage.IsEnglish ? "No bench champions available" : "当前没有可交换的备战英雄"
                });
            }
            foreach (int id in ids)
            {
                string name = _champions.GetDisplayName(id);
                var button = new Button
                {
                    AutoSize = true,
                    Text = string.IsNullOrWhiteSpace(name) ? id.ToString() : name,
                    Tag = id,
                    Margin = new Padding(2),
                    BackColor = UiTheme.Palette.SurfaceMuted,
                    ForeColor = UiTheme.Palette.TextPrimary
                };
                button.Click += async (_, _) => await SwapBenchChampionAsync(id);
                _benchChoices.Controls.Add(button);
            }
        }
        finally { _benchChoices.ResumeLayout(); }
    }

    /// <summary>请求将指定备选英雄交换为当前英雄。</summary>
    private async Task SwapBenchChampionAsync(int championId)
    {
        if (_swapping || !_tracking || IsDisposed) return;
        _swapping = true;
        int generation = _trackingGeneration;
        CancellationToken token = _trackingCancellation!.Token;
        try
        {
            ChampionSelectionSnapshot? current = await _selection.GetSessionAsync(token);
            if (!IsCurrentTracking(generation) || token.IsCancellationRequested) return;
            if (current == null || !current.BenchChampionIds.Contains(championId))
            {
                _benchMessage = UiLanguage.IsEnglish ? "Bench changed; refreshing…" : "备战席已变化，正在刷新…";
                return;
            }
            ClientFeatureResult result = await _features.SwapAramBenchAsync(championId, token);
            if (!IsCurrentTracking(generation)) return;
            _benchMessage = UiLanguage.T(result.Message);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (IsCurrentTracking(generation)) _benchMessage = UiLanguage.T($"换英雄失败：{ex.Message}"); }
        finally
        {
            if (IsCurrentTracking(generation))
            {
                _swapping = false;
                _lastBench = "<unloaded>";
                _lastRefresh = DateTimeOffset.MinValue;
                if (_lastSelection != null) RenderMayhemBench(_lastSelection);
                _ = RefreshAsync();
            }
        }
    }

    /// <summary>打开当前英雄的推荐方案选择界面。</summary>
    internal Task ChooseBuildAsync()
    {
        if (!_tracking || IsDisposed) return Task.CompletedTask;
        if (_buildEntryTask != null) return _buildEntryTask;
        // 先占用入口，再调用可能同步完成的服务，避免重复点击与旧请求回写。
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _buildEntryTask = completion.Task;
        _ = RunBuildEntryAsync(completion);
        return completion.Task;
    }

    private async Task RunBuildEntryAsync(TaskCompletionSource completion)
    {
        int generation = _trackingGeneration;
        CancellationToken token = _trackingCancellation!.Token;
        try
        {
            _chooseBuild.Enabled = false;
            _buildStatus.Visible = true;
            _buildStatus.Text = UiLanguage.IsEnglish ? "Loading current build options…" : "正在获取当前模式的符文装备方案…";
            TopMost = false;
            Hide();
            RuntimeDiagnostics.Report("选人配置入口", "已打开", $"选人周期 {generation}");
            string result = await _openBuildPicker(token);
            if (IsCurrentTracking(generation) && !token.IsCancellationRequested) _buildStatus.Text = UiLanguage.T(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RuntimeDiagnostics.WriteException(ex);
            if (IsCurrentTracking(generation)) _buildStatus.Text = UiLanguage.T($"OP.GG 方案选择失败：{ex.Message}");
        }
        finally
        {
            if (IsCurrentTracking(generation) && ReferenceEquals(_buildEntryTask, completion.Task))
            {
                _buildEntryTask = null;
                _chooseBuild.Enabled = true;
                SyncClientVisibility();
            }
            RuntimeDiagnostics.Report("选人配置入口", "已结束", $"选人周期 {generation} · 已取消 {token.IsCancellationRequested}");
            completion.TrySetResult();
        }
    }

    internal void RefreshPerformanceRatings()
    {
        if (!_tracking || IsDisposed) return;
        foreach (Control card in _cards.Controls)
            if (!card.IsDisposed && card.Tag is Action refresh) refresh();
    }

    /// <summary>加载单名队友的资料和近期表现信息。</summary>
    private async Task<string> LoadAllyAsync(ChampionSelectionMember member, Label card, Action<string>? update = null)
    {
        if (string.IsNullOrWhiteSpace(member.Puuid)) return UiLanguage.IsEnglish
            ? "Anonymous ally\nWaiting for client data" : "未公开身份的队友\n等待客户端提供资料";
        string name = UiLanguage.IsEnglish ? "Ally" : "队友";
        string rank = UiLanguage.IsEnglish ? "Rank unavailable" : "段位未获取";
        string recent = UiLanguage.IsEnglish ? "Recent matches unavailable" : "近期战绩未获取";
        void Publish() => update?.Invoke($"{name}\n{rank}\n{recent}");
        async Task ProfileAsync()
        {
            try { var profile = await _players.GetByPuuidAsync(member.Puuid); name = profile?.RiotId ?? name; }
            catch { }
            Publish();
        }
        async Task RankAsync()
        {
            try
            {
                RankedOverview? overview = await _ranked.GetAsync(member.Puuid);
                rank = RankedDisplayFormatter.FormatSoloQueue(overview?.GetQueue(RankedQueues.Solo5x5), UiLanguage.IsEnglish);
            }
            catch { }
            Publish();
        }
        async Task HistoryAsync()
        {
            if (_analysisQueueId == 0 && string.IsNullOrWhiteSpace(_analysisMode)) { recent = UiLanguage.T("等待模式信息"); Publish(); return; }
            try
            {
                var session = PlayerHistorySession.Key;
                var snapshot = await PlayerHistoryRepository.For(_matches).GetBatchAsync(member.Puuid,
                    _trackingCancellation?.Token ?? CancellationToken.None, limit: MatchDataPolicy.LiveSummaryLimit);
                if (card.IsDisposed || !snapshot.Available || snapshot.Data is not { } history) return;
                card.Tag = (Action)UpdateRating;
                UpdateRating();
                void UpdateRating()
                {
                    if (card.IsDisposed || IsDisposed || !_tracking || session != PlayerHistorySession.Key) return;
                    int champion = _lastSelection?.MyTeam.FirstOrDefault(m => m.Puuid == member.Puuid)?.ChampionId ?? member.ChampionId;
                    var assessment = PlayerAnalysisCoordinator.Analyze(history, member.Puuid, _analysisQueueId, _analysisMode,
                        LolGameModeNames.GetModeText(_analysisQueueId.ToString(), _analysisMode), champion).Assessment;
                    bool en = UiLanguage.IsEnglish;
                    string rate = assessment.HasWinRate ? $"{assessment.WinRate:0.#}%" : "—";
                    string kda = assessment.SampleSize > 0 ? ChampSelectKdaAnnouncementBuilder.FormatKda(assessment.Kda) : "—";
                    string grade = UiLanguage.T(RecentPerformanceLabelFormatter.GetText(assessment));
                    if (assessment.HasEnoughSample) grade += $" {assessment.Score}";
                    string scope = assessment.UsesAllModes ? (en ? "All modes" : "全模式参考") :
                        (en ? $"{assessment.SampleSize} games" : $"同模式{assessment.SampleSize}场");
                    string tag = assessment.Tags.Count > 0 ? " · " + UiLanguage.T(assessment.Tags[0]) : "";
                    recent = $"KDA {kda} · {(en ? "WR" : "胜率")} {rate}\n{grade} · {scope}{tag}";
                    _ratingTip.SetToolTip(card, en ? assessment.EnglishDetail : assessment.Detail);
                    Publish();
                }
            }
            catch { }
            Publish();
        }
        await Task.WhenAll(ProfileAsync(), RankAsync(), HistoryAsync());
        return $"{name}\n{rank}\n{recent}";
    }

    /// <summary>根据客户端窗口位置调整伴随窗的位置。</summary>
    internal static Rectangle CompanionBounds(Rectangle client, Rectangle work, int dpi)
    {
        int Px(int value) => (int)Math.Round(value * dpi / 96d);
        int w = Math.Min(Math.Clamp(client.Width / 4, Px(260), Px(300)), work.Width);
        int h = Math.Min(Math.Clamp(client.Height * 3 / 4, Px(390), Px(490)), work.Height);
        int left = client.Left - work.Left, right = work.Right - client.Right;
        int above = client.Top - work.Top, below = work.Bottom - client.Bottom;
        int gap = Math.Max(left, right);
        int x, y;
        if (gap < w && Math.Max(above, below) >= h)
        {
            x = client.Left;
            y = above >= h ? client.Top - h : client.Bottom;
        }
        else
        {
            if (gap >= Px(224)) w = Math.Min(w, gap);
            x = left >= w || left >= right ? client.Left - w : client.Right;
            y = client.Top;
        }
        return new Rectangle(Math.Clamp(x, work.Left, work.Right - w),
            Math.Clamp(y, work.Top, work.Bottom - h), w, h);
    }

    private void FollowClient(Rectangle client)
    {
        Rectangle work = Screen.FromRectangle(client).WorkingArea;
        var target = CompanionBounds(client, work, DeviceDpi);
        // A maximised client leaves no docking space: keep an explicit edge entry instead
        // of covering the draft. Preserve the user's expansion until the end of the draft.
        bool overlap = target.IntersectsWith(client);
        _fold.Visible = overlap;
        bool folded = overlap && !_expandOverClient;
        if (folded)
        {
            int w = Math.Min(work.Width, LogicalToDeviceUnits(64));
            int h = Math.Min(work.Height, LogicalToDeviceUnits(48));
            int x = target.Left == work.Left ? work.Left : work.Right - w;
            target = new Rectangle(x, work.Top + (work.Height - h) / 2, w, h);
        }
        _edgeTab.Visible = folded;
        if (Bounds != target) Bounds = target;
        if (folded)
        {
            _edgeTab.Bounds = ClientRectangle;
            _edgeTab.BringToFront();
            return;
        }
        int width = target.Width;
        float fontSize = Math.Clamp(width * 96f / DeviceDpi / 34f, 8f, 10f);
        if (Math.Abs(Font.Size - fontSize) > 0.25f) Font = new Font("Microsoft YaHei UI", fontSize);
        foreach (Control card in _cards.Controls) card.Width = Math.Max(200, _cards.ClientSize.Width - 20);
    }

    /// <summary>根据客户端是否可见决定伴随窗的显示状态。</summary>
    internal bool SyncClientVisibility()
    {
        if (!_tracking || IsDisposed) return false;
        // 方案窗独立接收输入；在入口请求结束前不跟随、显示或置顶伴随窗。
        if (_buildEntryTask != null) return false;
        Rectangle? client = _clientBounds();
        if (client == null)
        {
            RuntimeDiagnostics.Report("选人伴随窗", "等待窗口", "客户端窗口未找到、已隐藏、最小化或不在当前桌面");
            TopMost = false;
            if (Visible) Hide();
            return false;
        }
        FollowClient(client.Value);
        // 前台焦点与系统置顶是不同状态，只同步客户端实际的置顶标志。
        bool topMost = _clientTopMost();
        if (TopMost != topMost) TopMost = topMost;
        if (!Visible) Show();
        RuntimeDiagnostics.Report("选人伴随窗", "已显示", "已定位客户端窗口并显示队友面板");
        return true;
    }

    /// <summary>尝试取得客户端窗口边界，未找到时返回失败。</summary>
    private bool TryGetClientBounds(out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        // 最小化时保持隐藏；隐藏但未销毁的 CEF 旧窗口不能永久阻止重新定位。
        if (_clientWindow != IntPtr.Zero && IsWindow(_clientWindow))
        {
            if (IsIconic(_clientWindow)) return false;
            if (TryGetVisibleClientBounds(_clientWindow, out bounds)) return true;
        }
        _clientWindow = IntPtr.Zero;
        var processIds = new HashSet<int>();
        foreach (Process process in Process.GetProcessesByName("LeagueClientUx"))
        {
            using (process)
            {
                try { processIds.Add(process.Id); }
                catch (InvalidOperationException) { /* 客户端正在退出。 */ }
            }
        }
        return TryFindClientWindow(processIds, GetForegroundWindow(), out _clientWindow, out bounds);
    }

    /// <summary>按进程身份枚举顶层窗口，不依赖语言、标题或 MainWindowHandle 的启发式结果。</summary>
    internal static bool TryFindClientWindow(IReadOnlySet<int> processIds, IntPtr foreground,
        out IntPtr handle, out Rectangle bounds)
    {
        var candidates = new List<(IntPtr Handle, Rectangle Bounds)>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (processIds.Contains((int)processId) && TryGetVisibleClientBounds(window, out var rectangle) &&
                rectangle.Width >= 500 && rectangle.Height >= 300 && rectangle.Width >= rectangle.Height)
                candidates.Add((window, rectangle));
            return true;
        }, IntPtr.Zero);
        var selected = candidates.OrderByDescending(candidate => candidate.Handle == foreground)
            .ThenByDescending(candidate => (long)candidate.Bounds.Width * candidate.Bounds.Height).FirstOrDefault();
        handle = selected.Handle;
        bounds = selected.Bounds;
        return handle != IntPtr.Zero;
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    /// <summary>读取可见客户端窗口的边界，排除不可用窗口。</summary>
    internal static bool TryGetVisibleClientBounds(IntPtr handle, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (handle == IntPtr.Zero || !IsWindow(handle) || IsIconic(handle) || !IsWindowVisible(handle)) return false;
        // 切换虚拟桌面/客户端隐藏时窗口可能仍被 Win32 标记为可见。
        if (DwmGetWindowAttribute(handle, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;
        if (!GetWindowRect(handle, out var rect)) return false;
        var rectangle = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (rectangle.Width <= 0 || rectangle.Height <= 0 ||
            !Screen.AllScreens.Any(screen => screen.Bounds.IntersectsWith(rectangle))) return false;
        bounds = rectangle;
        return true;
    }

    /// <summary>读取客户端实际的系统置顶状态，不因前台焦点变化而置顶。</summary>
    internal static bool IsClientWindowTopMost(IntPtr handle) =>
        handle != IntPtr.Zero && IsWindow(handle) &&
        (GetWindowLong(handle, -20 /* GWL_EXSTYLE */) & 0x00000008 /* WS_EX_TOPMOST */) != 0;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    public void ApplyTheme(ThemePalette palette)
    {
        void Apply(Control control)
        {
            control.BackColor = control.Parent == _cards ? palette.SurfaceRaised
                : control is AntdUI.Panel ? palette.SurfaceMuted : palette.Surface;
            control.ForeColor = palette.TextPrimary;
            if (control is AntdUI.Button button)
            { button.DefaultBack = palette.SurfaceMuted; button.DefaultBorderColor = palette.Border; }
            foreach (Control child in control.Controls) Apply(child);
        }
        Apply(this);
        AntdContentTheme.Apply(this, palette);
    }

    /// <summary>与 Windows 原生矩形布局对应的坐标结构。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    { public int Left, Top, Right, Bottom; }

    /// <summary>调用 Windows API 读取窗口在屏幕上的边界。</summary>
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect bounds);

    /// <summary>调用 Windows API 判断窗口是否处于最小化状态。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    /// <summary>调用 Windows API 判断窗口当前是否可见。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    /// <summary>调用 Windows API 验证窗口句柄是否仍然有效。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>读取 DWM 管理的窗口属性。</summary>
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
