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
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Button = AntdUI.Button;
using Label = AntdUI.Label;
using Panel = AntdUI.Panel;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>选人时按需展示我方战绩；Pengu 不可用时保留原来的选人伴随窗。</summary>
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
    private readonly IGameAssetService? _assets;
    private MatchRowImages? _portraits;
    private readonly Func<Rectangle?> _clientBounds;
    private readonly Func<bool> _clientTopMost;
    private readonly Func<CancellationToken, Task<string>> _openBuildPicker;
    private Task? _buildEntryTask;
    private IntPtr _clientWindow;
    private (bool Active, bool Pinned) _panelZOrder, _benchZOrder;
    private readonly AntdUI.PageHeader _windowHeader;
    private readonly Panel _toolbar = new() { Dock = DockStyle.Top, Height = 38, Padding = new Padding(10, 0, 5, 0) };
    private readonly TableLayoutPanel _automation = new()
    {
        Dock = DockStyle.Bottom, Height = 32, ColumnCount = 2, RowCount = 1,
        Padding = new Padding(6, 0, 6, 0)
    };
    private bool _hoverOnly;
    private bool _teamHoverEnabled = true;
    private bool _companionDismissed;
    private bool NeedsRoster => _hoverOnly ? _teamHoverEnabled : !_companionDismissed;
    private int? _hoveredCell;
    private Point _hoverOrigin;
    private long _hideAfter;
    private const int HoverGraceMs = 350;
    private bool _expandOverClient;
    private readonly Button _fold;
    private readonly Button _edgeTab = new()
    {
        Name = "companionEdgeTab", Type = AntdUI.TTypeMini.Primary, Visible = false
    };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    private readonly CancellationTokenSource _lifetime = new();

    private readonly ToolTip _ratingTip = new() { AutoPopDelay = 24000, InitialDelay = 350, ShowAlways = true };
    private readonly Label _teamTitle = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private bool _sizingCards;
    private readonly FlowLayoutPanel _cards = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(8, 4, 8, 4)
    };

    private readonly Button _chooseBuild = new()
    {
        Dock = DockStyle.Right,
        Width = 104,
        IconSvg = "ThunderboltOutlined",
        Type = AntdUI.TTypeMini.Primary
    };

    private readonly Label _buildStatus = new()
    {
        Dock = DockStyle.Bottom,
        Height = 26,
        Visible = false,
        ForeColor = Color.LightGray,
        AutoEllipsis = true,
        Padding = new Padding(7, 3, 7, 0)
    };

    private readonly Label _autoBan = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly Label _autoPick = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly Panel _mayhemBench = new() { Dock = DockStyle.Bottom, Visible = false, Padding = new Padding(8, 2, 8, 4) };
    private readonly Label _benchStatus = new() { Dock = DockStyle.Top, Height = 24, AutoEllipsis = true };
    private readonly FlowLayoutPanel _benchChoices = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
    private BenchQuickSwitchForm? _benchWindow;
    private string _benchEdge = BenchDock.Embedded;
    private int _benchOffset = BenchDock.Center;
    private bool DetachedBench => BenchDock.IsDetached(_benchEdge);
    private bool NeedsSelection => NeedsRoster || (DetachedBench && (_isMayhem != false || _isAram));
    private string _lastBench = "<unloaded>";
    private string _benchMessage = "";
    private bool _swapping;
    private bool _tracking;
    private CancellationTokenSource? _rosterRequest;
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
        AppCompositionRoot.MatchHistoryService, AppCompositionRoot.ApplicationSettingsStore,
        assets: AppCompositionRoot.GameAssetService)
    { }

    /// <summary>初始化 ChampSelectCompanionForm 的实例状态，并保存传入的依赖或数据。</summary>
    internal ChampSelectCompanionForm(IChampionSelectService selection, ILobbyService lobby,
        IClientFeatureService features, IChampionCatalog champions, IPlayerProfileService players,
        IRankedStatsService ranked, IMatchHistoryService matches, IApplicationSettingsStore settings,
        Func<Rectangle?>? clientBounds = null, Func<bool>? clientTopMost = null,
        Func<CancellationToken, Task<string>>? openBuildPicker = null, IGameAssetService? assets = null)
    {
        _selection = selection;
        _lobby = lobby;
        _features = features;
        _champions = champions;
        _players = players;
        _ranked = ranked;
        _matches = matches;
        _settings = settings;
        _assets = assets;
        _clientBounds = clientBounds ?? (() => TryGetClientBounds(out var bounds) ? bounds : null);
        _clientTopMost = clientTopMost ?? (() => IsClientWindowTopMost(_clientWindow));
        _openBuildPicker = openBuildPicker ?? (token => Program.GameMain.coachForm.OpenOpggBuildPickerAsync(token, owner: this));
        AntdWindowChrome.Configure(this, fitWorkingArea: false);
        EnableHitTest = false;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = false;
        StartPosition = FormStartPosition.Manual;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font(UiMetrics.FontFamily, 9);
        Size = new Size(280, 440);
        _mayhemBench.Controls.Add(_benchChoices);
        _mayhemBench.Controls.Add(_benchStatus);
        _mayhemBench.SizeChanged += (_, _) => FitBench();
        _mayhemBench.VisibleChanged += (_, _) => FitBench();
        _cards.ClientSizeChanged += (_, _) => FitCards();
        _automation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _automation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _automation.Controls.Add(_autoBan, 0, 0);
        _automation.Controls.Add(_autoPick, 1, 0);
        Controls.Add(_cards);
        Controls.Add(_mayhemBench);
        Controls.Add(_automation);
        Controls.Add(_buildStatus);
        _teamTitle.Font = new Font(Font, FontStyle.Bold);
        _toolbar.Controls.Add(_teamTitle);
        _toolbar.Controls.Add(_chooseBuild);
        var fold = new Button { Text = "", Width = 26, Dock = DockStyle.Left, Visible = false, Ghost = true };
        fold.Click += (_, _) => { _expandOverClient = false; SyncClientVisibility(); };
        _edgeTab.Click += (_, _) => { _expandOverClient = true; SyncClientVisibility(); };
        _toolbar.Controls.Add(fold);
        _fold = fold;
        Controls.Add(_toolbar);
        _windowHeader = AntdWindowChrome.AddHeader(this, fitWorkingArea: false);
        Controls.Add(_edgeTab);
        _edgeTab.BringToFront();
        _windowHeader.Name = "companionWindowHeader";
        _windowHeader.Height = 34;
        _windowHeader.ShowIcon = true;
        _windowHeader.UseTitleFont = false;
        _windowHeader.UseTextBold = true;
        _windowHeader.DragMove = false;
        UpdateCaptions();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            // 只关闭这局的常驻入口，之后 Pengu 恢复仍可查看战绩、打开符文方案。
            if (!_hoverOnly) _companionDismissed = true;
            HideCompanion();
            if (!_hoverOnly) RefreshPanelMode();
        };
        _buildStatus.TextChanged += (_, _) => _ratingTip.SetToolTip(_buildStatus, _buildStatus.Text);
        _chooseBuild.Click += async (_, _) => await ChooseBuildAsync();
        _timer.Tick += async (_, _) => await RefreshAsync();
        UiLanguage.Changed += LanguageChanged;
        UiTheme.Apply(this);
        ResumeLayout(true);
        Disposed += (_, _) =>
        {
            _lifetime.Cancel();
            _trackingCancellation?.Cancel();
            _trackingCancellation?.Dispose();
            UiLanguage.Changed -= LanguageChanged;
            _timer.Dispose();
            _benchWindow?.Dispose();
            _portraits?.Dispose();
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
    public void StartTracking() => StartTracking(hoverOnly: false);

    internal void StartTracking(bool hoverOnly)
    {
        if (IsDisposed || _tracking) return;
        _trackingGeneration++;
        _trackingCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _companionDismissed = false;
        ConfigureMode(hoverOnly);
        _buildEntryTask = null;
        _chooseBuild.Enabled = true;
        _buildStatus.Visible = false;
        _selectionLoading = _modeLoading = _swapping = false;
        _isMayhem = null;
        _isAram = false;
        _analysisQueueId = 0;
        _analysisMode = "";
        if (_assets != null) _portraits = new MatchRowImages(_assets, () => _cards.Invalidate(true));
        ShowRosterStatus();
        _lastSelection = null;
        _lastRefresh = _lastAllyRefresh = _nextModeRefresh = DateTimeOffset.MinValue;
        _tracking = true;
        RuntimeDiagnostics.Report("选人伴随窗", "跟踪中", "开关已启用，正在定位客户端窗口");
        _timer.Start();
        if (NeedsSelection)
        {
            _ = RefreshSelectionAsync();
            _ = ResolveBenchModeAsync();
        }
        _ = RefreshAsync();
    }

    private void ConfigureMode(bool hoverOnly)
    {
        _hoverOnly = hoverOnly;
        _windowHeader.ShowButton = !hoverOnly;
        _toolbar.Visible = _automation.Visible = !hoverOnly;
        _edgeTab.Visible = _fold.Visible = _mayhemBench.Visible = _buildStatus.Visible = false;
        if (!DetachedBench) _lastBench = "<unloaded>";
        if (hoverOnly) ControlLifetime.ClearAndDispose(_benchChoices);
        UpdateCaptions();
    }

    internal void SetBenchDock(string edge, int offset)
    {
        edge = BenchDock.Normalize(edge);
        offset = BenchDock.NormalizeOffset(offset);
        if (IsDisposed || (_benchEdge == edge && _benchOffset == offset)) return;
        bool changeHost = DetachedBench != BenchDock.IsDetached(edge);
        _benchEdge = edge;
        _benchOffset = offset;
        if (!_tracking) return;
        if (changeHost)
        {
            ClearBench();
            if (_lastSelection != null) RenderMayhemBench(_lastSelection);
            _ = RefreshAsync();
        }
        else SyncClientVisibility();
    }

    private void SaveBenchDock(string edge, int offset)
    {
        if (!_tracking || IsDisposed || !DetachedBench) return;
        AssistantSettings latest;
        try
        {
            latest = _settings.Update(settings =>
            {
                settings.ChampSelectBenchDock = edge;
                settings.ChampSelectBenchDockOffset = offset;
            });
        }
        catch (Exception ex)
        {
            RuntimeDiagnostics.WriteException(ex);
            _benchWindow?.UpdateChoices(UiLanguage.IsEnglish ? "Could not save position" : "位置保存失败");
            SyncClientVisibility();
            return;
        }
        SetBenchDock(latest.ChampSelectBenchDock, latest.ChampSelectBenchDockOffset);
        Program.GameMain?.ApplyWindowSettings(latest);
    }

    private void ClearBench()
    {
        _lastBench = "<unloaded>";
        _mayhemBench.Visible = false;
        ControlLifetime.ClearAndDispose(_benchChoices);
        _benchWindow?.Dispose();
        _benchWindow = null;
        _benchZOrder = default;
    }

    /// <summary>仅启用客户端符文或备战席时，不在后台额外加载整队资料。</summary>
    internal void SetTeamHoverEnabled(bool enabled)
    {
        if (IsDisposed || _teamHoverEnabled == enabled) return;
        _teamHoverEnabled = enabled;
        if (!_tracking || !_hoverOnly) return;
        HideCompanion();
        RefreshPanelMode();
    }

    /// <summary>同一局内切换 Pengu 和兼容入口，保留选人快照及已打开的方案窗。</summary>
    internal void SetHoverMode(bool hoverOnly)
    {
        if (!_tracking || IsDisposed || _hoverOnly == hoverOnly) return;
        HideCompanion();
        ConfigureMode(hoverOnly);
        RefreshPanelMode();
    }

    private void RefreshPanelMode()
    {
        if (!NeedsRoster)
        {
            _lastRoster = "";
            _rosterRequest?.Cancel();
            ControlLifetime.ClearAndDispose(_cards);
            return;
        }
        UpdatePinStatus();
        _lastAllyRefresh = DateTimeOffset.MinValue;
        if (_lastSelection != null)
        {
            RenderMayhemBench(_lastSelection);
            _ = RefreshAlliesAsync(_lastSelection);
        }
        else if (_cards.Controls.Count == 0) ShowRosterStatus();
        SyncClientVisibility();
    }

    /// <summary>Pengu 已在头像上计时。-1 代表确认在我方区域但无法确定成员，null 代表移出。</summary>
    internal void SetHoveredCell(int? cellId)
    {
        if (!_tracking || IsDisposed || !_hoverOnly || !_teamHoverEnabled || _buildEntryTask != null) return;
        if (!cellId.HasValue)
        {
            if (_hoveredCell.HasValue && _hideAfter == 0)
            {
                _hideAfter = Environment.TickCount64 + HoverGraceMs;
                _timer.Interval = 50;
            }
            return;
        }
        if (!_hoveredCell.HasValue) _hoverOrigin = Cursor.Position;
        _hoveredCell = cellId;
        _hideAfter = 0;
        _timer.Interval = 150;
        if (SyncClientVisibility()) HighlightHoveredMember();
    }

    private void HighlightHoveredMember()
    {
        foreach (var card in _cards.Controls.OfType<CompanionAllyCard>())
        {
            bool selected = _hoveredCell is >= 0 && card.CellId == _hoveredCell;
            card.SetHighlighted(selected);
            if (selected && Visible) _cards.ScrollControlIntoView(card);
        }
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
        _rosterRequest = null;
        _lastSelection = null;
        _timer.Stop();
        _lastRoster = "";
        ClearBench();
        _benchMessage = "";
        _autoBan.Text = _autoPick.Text = "";
        _autoBan.Prefix = _autoPick.Prefix = "";
        ControlLifetime.ClearAndDispose(_cards);
        _portraits?.Dispose();
        _portraits = null;
        _buildStatus.Visible = false;
        _lastRosterDataAt = DateTimeOffset.MinValue;
        HideCompanion();
        _clientWindow = IntPtr.Zero;
    }

    /// <summary>语言变化后刷新依赖本地化文本的界面。</summary>
    private void LanguageChanged(object? sender, EventArgs args)
    {
        _languageRevision++;
        _lastRoster = "";
        _lastBench = "<unloaded>";
        _benchMessage = "";
        UpdateCaptions();
        _buildStatus.Visible = false;
        _lastAllyRefresh = _lastRefresh = DateTimeOffset.MinValue;
        if (_tracking && _lastSelection == null) ShowRosterStatus();
        if (_lastSelection != null) RenderMayhemBench(_lastSelection);
        if (_tracking) _ = RefreshAsync();
    }

    private void UpdateCaptions()
    {
        bool en = UiLanguage.IsEnglish;
        Text = _hoverOnly ? (en ? "Team stats" : UiLanguage.T("我方战绩"))
            : (en ? "Draft" : UiLanguage.T("选人助手"));
        UpdatePinStatus();
        _teamTitle.Text = en ? "Team" : UiLanguage.T("队友近况");
        _chooseBuild.Text = en ? "Builds" : UiLanguage.T("符文装备");
        _chooseBuild.AccessibleName = en ? "Choose runes and items" : UiLanguage.T("一键选择符文装备");
        _ratingTip.SetToolTip(_chooseBuild, _chooseBuild.AccessibleName);
        _fold.AccessibleName = en ? "Collapse team panel" : UiLanguage.T("收起队友面板");
        _edgeTab.Text = en ? "Team" : UiLanguage.T("队友");
        _edgeTab.AccessibleName = en ? "Expand team panel" : UiLanguage.T("展开队友面板");
    }

    private void ShowRosterStatus(string? message = null)
    {
        ControlLifetime.ClearAndDispose(_cards);
        _cards.Controls.Add(new Label
        {
            Text = message ?? (UiLanguage.IsEnglish ? "Waiting for teammates…" : UiLanguage.T("等待客户端提供队友信息…")),
            TextAlign = ContentAlignment.MiddleCenter, ForeColor = UiTheme.Palette.TextSecondary,
            AutoEllipsis = true
        });
        FitCards();
    }

    private void FitCards()
    {
        int count = _cards.Controls.Count;
        if (_sizingCards || count == 0 || _cards.ClientSize.Width < LogicalToDeviceUnits(140)) return;
        _sizingCards = true;
        _cards.SuspendLayout();
        try
        {
            int gap = LogicalToDeviceUnits(4);
            int available = _cards.Height - _cards.Padding.Vertical - (count - 1) * gap;
            int height = Math.Clamp(available / count, LogicalToDeviceUnits(62), LogicalToDeviceUnits(90));
            // 滚动条显示时 ClientSize 会再次变化，按外宽一次算好可用区域。
            int width = _cards.Width - _cards.Padding.Horizontal;
            if (height * count > available) width -= SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);
            for (int i = 0; i < count; i++)
            {
                var card = _cards.Controls[i];
                card.Margin = new Padding(0, 0, 0, i < count - 1 ? gap : 0);
                card.Size = new Size(width, height);
            }
        }
        finally { _cards.ResumeLayout(); _sizingCards = false; }
    }

    private void UpdateAutomation()
    {
        var config = _settings.Load();
        bool en = UiLanguage.IsEnglish;
        void ShowSetting(Label label, string title, bool enabled, List<string> champions)
        {
            string value = !enabled ? (en ? "Off" : UiLanguage.T("关闭"))
                : champions.Count == 0 ? (en ? "Unset" : UiLanguage.T("未设置"))
                : string.Join(en ? ", " : "、", champions);
            label.Prefix = title + "  ";
            label.Text = value;
            label.Tag = enabled;
            label.ForeColor = enabled ? UiTheme.Palette.Accent : UiTheme.Palette.TextSecondary;
            _ratingTip.SetToolTip(label, label.Prefix + value);
        }
        ShowSetting(_autoBan, en ? "Auto ban" : UiLanguage.T("自动禁用"), config.AutoBan, config.BanChampions);
        ShowSetting(_autoPick, en ? "Auto pick" : UiLanguage.T("自动选用"), config.AutoPick, config.PickChampions);
    }

    /// <summary>异步刷新当前服务或界面负责的数据。</summary>
    private async Task RefreshAsync()
    {
        // 悬浮模式不打开窗口也预取本局资料，头像悬停后即可显示。
        if (!_tracking || IsDisposed || !NeedsSelection || _buildEntryTask != null) return;
        if (!SyncClientVisibility() && !_hoverOnly && !DetachedBench) return;
        if (!_modeLoading && _isMayhem == null && DateTimeOffset.UtcNow >= _nextModeRefresh)
            _ = ResolveBenchModeAsync();
        if (NeedsRoster && _lastSelection != null) _ = RefreshAlliesAsync(_lastSelection);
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
        if (!NeedsSelection) return;
        if (!HighPerformance) _lastRefresh = DateTimeOffset.UtcNow;
        if (previous == null || !previous.BenchChampionIds.SequenceEqual(selection.BenchChampionIds))
            RenderMayhemBench(selection);
        if (!NeedsRoster) return;
        if (previous == null || previous.LocalPlayerCellId != selection.LocalPlayerCellId ||
            !previous.MyTeam.Select(m => (m.CellId, m.Puuid)).SequenceEqual(selection.MyTeam.Select(m => (m.CellId, m.Puuid))))
            _lastAllyRefresh = DateTimeOffset.MinValue;
        if (_hoverOnly && previous?.MyTeam.Count != selection.MyTeam.Count) UpdatePinStatus();
        foreach (var card in _cards.Controls.OfType<CompanionAllyCard>())
        {
            var member = selection.MyTeam.FirstOrDefault(m => m.CellId == card.CellId && m.Puuid == card.Puuid);
            if (member == null) continue;
            int champion = card.ChampionId;
            card.UpdatePick(member, _champions);
            if (card.ChampionId != champion && card.Tag is Action refresh) refresh();
        }
        _ = RefreshAlliesAsync(selection);
    }

    /// <summary>读取队友信息并更新队友卡片。</summary>
    private async Task RefreshAlliesAsync(ChampionSelectionSnapshot selection)
    {
        if (!_tracking || IsDisposed || !NeedsRoster ||
            DateTimeOffset.UtcNow - _lastAllyRefresh < TimeSpan.FromSeconds(HighPerformance ? 1 : 4)) return;
        _lastAllyRefresh = DateTimeOffset.UtcNow;
        int languageRevision = _languageRevision;
        int generation = _trackingGeneration;
        CancellationTokenSource? request = null;
        try
        {
            string roster = $"{_hoverOnly}:{_analysisQueueId}:{_analysisMode}:{selection.LocalPlayerCellId}:" +
                string.Join("|", selection.MyTeam.Select(member => $"{member.CellId}:{member.Puuid}"));
            if (roster == _lastRoster && _cards.Controls.Count > 0 &&
                (_rosterRequest != null || DateTimeOffset.UtcNow - _lastRosterDataAt < TimeSpan.FromSeconds(HighPerformance ? 30 : 60))) return;
            // 切换模式时不能被上一批网络请求阻塞，也不能让上一批结果覆盖新的卡片。
            _lastRoster = roster;
            _rosterRequest?.Cancel();
            _rosterRequest = request = CancellationTokenSource.CreateLinkedTokenSource(_trackingCancellation!.Token);
            var token = request.Token;
            if (!_hoverOnly) UpdateAutomation();
            var allies = _hoverOnly ? selection.MyTeam.ToArray() :
                selection.MyTeam.Where(member => member.CellId != selection.LocalPlayerCellId).Take(4).ToArray();
            if (allies.Length == 0)
            {
                ShowRosterStatus();
                _lastRosterDataAt = DateTimeOffset.UtcNow;
                return;
            }
            _cards.SuspendLayout();
            var cards = new List<CompanionAllyCard>();
            try
            {
                ControlLifetime.ClearAndDispose(_cards);
                foreach (var ally in allies)
                {
                    var card = new CompanionAllyCard(ally, cards.Count + 1, _ratingTip, _portraits,
                        isSelf: ally.CellId == selection.LocalPlayerCellId);
                    card.UpdatePick(ally, _champions);
                    cards.Add(card);
                    _cards.Controls.Add(card);
                }
                FitCards();
            }
            finally { _cards.ResumeLayout(); }
            if (_hoverOnly) HighlightHoveredMember();
            await Task.WhenAll(cards.Select(card => LoadAllyAsync(card, token,
                () => !token.IsCancellationRequested && IsCurrentTracking(generation) &&
                    roster == _lastRoster && languageRevision == _languageRevision && !card.IsDisposed)));
            if (IsCurrentTracking(generation) && !token.IsCancellationRequested && roster == _lastRoster)
                _lastRosterDataAt = DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            if (!IsCurrentTracking(generation) || request?.IsCancellationRequested == true) return;
            RuntimeDiagnostics.WriteException(ex);
            ShowRosterStatus(UiLanguage.IsEnglish ? "Team data unavailable" : UiLanguage.T("队友数据暂不可用"));
        }
        finally
        {
            if (ReferenceEquals(request, _rosterRequest)) _rosterRequest = null;
            request?.Dispose();
        }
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
            if (_lastSelection != null)
            {
                RenderMayhemBench(_lastSelection);
                _lastAllyRefresh = DateTimeOffset.MinValue;
                _ = RefreshAlliesAsync(_lastSelection);
            }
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

    /// <summary>普通与海克斯大乱斗共用备战席快照和交换入口。</summary>
    private void RenderMayhemBench(ChampionSelectionSnapshot selection)
    {
        if (_hoverOnly && !DetachedBench) return;
        int[] ids = selection.BenchChampionIds.Where(id => id > 0).Distinct().ToArray();
        // 模式尚在读取时，只要客户端提供了备战英雄就先显示，避免额外的网络等待。
        bool showBench = _isMayhem == true || _isAram || (_isMayhem == null && ids.Length > 0);
        if (!showBench)
        {
            ClearBench();
            return;
        }
        _mayhemBench.Visible = !DetachedBench;
        string signature = string.Join(",", ids);
        if (signature == _lastBench) return;
        _lastBench = signature;
        bool en = UiLanguage.IsEnglish;
        string title = ids.Length == 0
            ? (en ? "Bench · No champions available" : UiLanguage.T("备战席 · 暂无可交换英雄"))
            : (en ? $"Bench · {ids.Length} available" : UiLanguage.T($"备战席 · {ids.Length} 位可交换"));
        _benchStatus.Text = string.IsNullOrEmpty(_benchMessage) ? title : _benchMessage;
        _ratingTip.SetToolTip(_benchStatus, string.IsNullOrEmpty(_benchMessage) ? title : $"{title}\n{_benchMessage}");
        Control choices = DetachedBench
            ? (_benchWindow ??= new BenchQuickSwitchForm(SaveBenchDock)).Choices
            : _benchChoices;
        choices.SuspendLayout();
        try
        {
            ControlLifetime.ClearAndDispose(choices);
            foreach (int id in ids)
            {
                string name = _champions.GetDisplayName(id);
                var button = new Button
                {
                    AutoSize = !DetachedBench,
                    AutoEllipsis = DetachedBench,
                    Text = string.IsNullOrWhiteSpace(name) ? id.ToString() : name,
                    Tag = id,
                    Margin = new Padding(LogicalToDeviceUnits(1)),
                    Radius = 6,
                    BackColor = UiTheme.Palette.SurfaceMuted,
                    DefaultBack = UiTheme.Palette.SurfaceMuted,
                    DefaultBorderColor = UiTheme.Palette.Border,
                    ForeColor = UiTheme.Palette.TextPrimary
                };
                button.Click += async (_, _) => await SwapBenchChampionAsync(id);
                choices.Controls.Add(button);
            }
        }
        finally { choices.ResumeLayout(); }
        if (_benchWindow != null)
        {
            _benchWindow.UpdateChoices(_benchMessage);
            SyncClientVisibility();
        }
        else FitBench();
    }

    private void FitBench()
    {
        if (DetachedBench || _lastBench == "<unloaded>") return;
        int width = _mayhemBench.ClientSize.Width - _mayhemBench.Padding.Horizontal;
        if (width <= 0) return;
        int choicesHeight = _benchChoices.Controls.Count == 0 ? 0 :
            Math.Min(_benchChoices.GetPreferredSize(new Size(width, 0)).Height, LogicalToDeviceUnits(72));
        _mayhemBench.Height = _mayhemBench.Padding.Vertical + _benchStatus.Height + choicesHeight;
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
            _buildStatus.Visible = !_hoverOnly;
            _buildStatus.Text = UiLanguage.IsEnglish ? "Loading current build options…" : "正在获取当前模式的符文装备方案…";
            HideCompanion();
            HideBenchWindow();
            RuntimeDiagnostics.Report("选人配置入口", "已打开", $"选人周期 {generation}");
            string result = await _openBuildPicker(token);
            if (IsCurrentTracking(generation) && !token.IsCancellationRequested)
            {
                _buildStatus.Text = UiLanguage.T(result);
                if (_hoverOnly) RuntimeDiagnostics.Report("选人配置入口", "方案结果", _buildStatus.Text);
            }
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
    private async Task LoadAllyAsync(CompanionAllyCard card, CancellationToken token, Func<bool> current)
    {
        string puuid = card.Puuid;
        if (!card.HasPuuid)
        {
            // 匿名队友只展示公开的选人信息；仅本人的空槽位可用登录账户补齐。
            if (!card.IsSelf) return;
            try
            {
                var self = await _players.GetCurrentAsync(token);
                if (!current()) return;
                puuid = self?.Puuid ?? "";
                card.SetName(self?.RiotId);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception) { puuid = ""; }
            if (!current()) return;
            if (string.IsNullOrWhiteSpace(puuid))
            {
                card.SetStatus(UiLanguage.IsEnglish ? "Your stats are unavailable" : UiLanguage.T("个人战绩暂不可用"));
                return;
            }
        }
        async Task ProfileAsync()
        {
            if (!card.HasPuuid) return;
            try
            {
                var profile = await _players.GetByPuuidAsync(puuid, token);
                if (current()) card.SetName(profile?.RiotId);
            }
            catch (Exception) { /* 资料不可用时仍保留楼层、英雄和独立加载的战绩。 */ }
        }
        async Task RankAsync()
        {
            RankedOverview? overview = null;
            try { overview = await _ranked.GetAsync(puuid, isCurrentUser: card.IsSelf, cancellationToken: token); }
            catch (Exception) { /* 无段位信息时使用占位文案。 */ }
            if (current()) card.SetRank(overview?.GetQueue(RankedQueues.Solo5x5));
        }
        async Task HistoryAsync()
        {
            if (_analysisQueueId == 0 && string.IsNullOrWhiteSpace(_analysisMode))
            {
                if (current()) card.SetStatus(UiLanguage.IsEnglish ? "Waiting for game mode" : UiLanguage.T("等待模式信息"));
                return;
            }
            try
            {
                var session = PlayerHistorySession.Key;
                var snapshot = await PlayerHistoryRepository.For(_matches).GetBatchAsync(puuid,
                    token, limit: MatchDataPolicy.LiveSummaryLimit);
                if (!current()) return;
                if (snapshot.Available && snapshot.Data is { } history)
                {
                    void UpdateRating()
                    {
                        if (!current() || session != PlayerHistorySession.Key) return;
                        var assessment = PlayerAnalysisCoordinator.Analyze(history, puuid, _analysisQueueId, _analysisMode,
                            LolGameModeNames.GetModeText(_analysisQueueId.ToString(), _analysisMode), card.ChampionId).Assessment;
                        card.SetRating(assessment);
                    }
                    UpdateRating();
                    card.Tag = (Action)UpdateRating;
                    return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception) { /* 保留已加载的身份与段位。 */ }
            if (current()) card.SetStatus(UiLanguage.IsEnglish ? "Recent matches unavailable" : UiLanguage.T("近期战绩未获取"));
        }
        await Task.WhenAll(ProfileAsync(), RankAsync(), HistoryAsync());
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

    /// <summary>优先靠近我方头像一侧，横向没有空间时避开触发点，始终保留可读面板。</summary>
    internal static Rectangle HoverBounds(Rectangle client, Rectangle work, int dpi, int members, Point origin)
    {
        int Px(int value) => (int)Math.Round(value * dpi / 96d);
        int width = Math.Min(Px(300), work.Width);
        int height = Math.Min(Px(38 + 84 * Math.Clamp(members, 1, 6)), work.Height);
        int left = client.Left - work.Left, right = work.Right - client.Right;
        int x, y = client.Top + (client.Height - height) / 2;
        if (Math.Max(left, right) >= Px(224))
        {
            bool onLeft = left >= Px(224) && (right < Px(224) || origin.X <= client.Left + client.Width / 2);
            width = Math.Min(width, onLeft ? left : right);
            x = onLeft ? client.Left - width : client.Right;
        }
        else if (client.Top - work.Top >= height || work.Bottom - client.Bottom >= height)
        {
            x = client.Left;
            y = client.Top - work.Top >= height ? client.Top - height : client.Bottom;
        }
        else
        {
            // 满屏时不折叠成按钮，也不跟随光标移动，便于从头像移入卡片查看详情。
            int anchor = client.Contains(origin) ? origin.X : client.Left;
            x = anchor < work.Left + work.Width / 2
                ? Math.Max(client.Left + client.Width / 5, anchor + Px(48))
                : Math.Min(client.Right - client.Width / 5, anchor - Px(48)) - width;
        }
        return new Rectangle(Math.Clamp(x, work.Left, work.Right - width),
            Math.Clamp(y, work.Top, work.Bottom - height), width, height);
    }

    private void FollowClient(Rectangle client)
    {
        Rectangle work = Screen.FromRectangle(client).WorkingArea;
        Rectangle PanelBounds(Rectangle area) => _hoverOnly
            ? HoverBounds(client, area, DeviceDpi, _lastSelection?.MyTeam.Count ?? 1, _hoverOrigin)
            : CompanionBounds(client, area, DeviceDpi);
        var target = PanelBounds(work);
        // 先保留用户选择的换人条位置，再给战绩面板寻找另一侧的空间。
        if (_benchWindow is { Visible: true } bar && bar.Bounds.IntersectsWith(target))
        {
            work = bar.AvailableArea(work);
            target = PanelBounds(work);
        }
        if (_hoverOnly)
        {
            if (Bounds != target) Bounds = target;
            return;
        }
        // A maximised client leaves no docking space: keep an explicit edge entry instead
        // of covering the draft. Preserve the user's expansion until the end of the draft.
        bool overlap = target.IntersectsWith(client);
        _fold.Visible = overlap;
        if (overlap)
        {
            string icon = target.Left == work.Left ? "LeftOutlined" : "RightOutlined";
            if (_fold.IconSvg != icon) _fold.IconSvg = icon;
        }
        bool folded = overlap && !_expandOverClient;
        if (folded)
        {
            int w = Math.Min(work.Width, LogicalToDeviceUnits(64));
            int h = Math.Min(work.Height, LogicalToDeviceUnits(48));
            int x = target.Left == work.Left ? work.Left : work.Right - w;
            target = new Rectangle(x, work.Top + (work.Height - h) / 2, w, h);
            if (_benchWindow is { Visible: true } strip && strip.Bounds.IntersectsWith(target))
                target.X = x == work.Left ? work.Right - w : work.Left;
        }
        _edgeTab.Visible = folded;
        if (Bounds != target) Bounds = target;
        if (folded && _edgeTab.Bounds != ClientRectangle) _edgeTab.Bounds = ClientRectangle;
    }

    /// <summary>根据客户端是否可见决定伴随窗的显示状态。</summary>
    internal bool SyncClientVisibility()
    {
        if (!_tracking || IsDisposed) return false;
        // 方案窗独立接收输入；在入口请求结束前不跟随、显示或置顶伴随窗。
        if (_buildEntryTask != null) return false;
        bool showPanel = _hoverOnly ? _hoveredCell.HasValue : !_companionDismissed;
        if (!showPanel && _benchWindow == null) return false;
        Rectangle? client = _clientBounds();
        if (client == null)
        {
            RuntimeDiagnostics.Report("选人伴随窗", "等待窗口", "客户端窗口未找到、已隐藏、最小化或不在当前桌面");
            HideBenchWindow();
            HideCompanion();
            return false;
        }
        var foreground = GetForegroundWindow();
        bool active = _clientWindow != IntPtr.Zero &&
            (foreground == _clientWindow || GetAncestor(foreground, 3 /* GA_ROOTOWNER */) == _clientWindow);
        bool pinned = _clientTopMost();
        if (_benchWindow is { IsDisposed: false } bar)
        {
            bar.Follow(client.Value, _benchEdge, _benchOffset);
            bool opening = !bar.Visible;
            if (opening) bar.Show();
            SyncClientZOrder(bar, opening, active, pinned, ref _benchZOrder);
        }
        if (!showPanel) return false;
        if (_hoverOnly && _hideAfter != 0)
        {
            // 跨越客户端和桌面窗口时，浏览器提前发出移出事件。鼠标在卡片内时保留当前高亮。
            long now = Environment.TickCount64;
            if (Visible && Bounds.Contains(Cursor.Position)) _hideAfter = now + HoverGraceMs;
            else if (now >= _hideAfter)
            {
                HideCompanion();
                return false;
            }
        }
        if (_hoverOnly && _clientWindow != IntPtr.Zero && !active)
        {
            HideCompanion();
            return false;
        }
        FollowClient(client.Value);
        bool showing = !Visible;
        if (showing) Show();
        SyncClientZOrder(this, showing, active, pinned, ref _panelZOrder);
        RuntimeDiagnostics.Report("选人伴随窗", "已显示", "已定位客户端窗口并显示队友面板");
        return true;
    }

    private void HideBenchWindow()
    {
        _benchZOrder = default;
        if (_benchWindow is not { IsDisposed: false } bar) return;
        if (bar.Visible) bar.Hide();
        if (bar.TopMost) bar.TopMost = false;
    }

    private void HideCompanion()
    {
        _hoveredCell = null;
        _hideAfter = 0;
        _timer.Interval = 150;
        _panelZOrder = default;
        if (Visible) Hide();
        if (TopMost)
        {
            TopMost = false;
            UpdatePinStatus();
        }
    }

    private void SyncClientZOrder(Form window, bool showing, bool active, bool pinned,
        ref (bool Active, bool Pinned) previousState)
    {
        // 切回客户端通常只会激活它，并不会设置 WS_EX_TOPMOST。
        bool onTop = active || pinned;
        bool changed = window.TopMost != onTop;
        if (changed) window.TopMost = onTop;

        // 同为置顶窗口时，客户端重新激活也可能遮住展开面板或边缘入口。
        // 仅在层级变化时提升自己的窗口，保留客户端的键盘焦点。
        const uint flags = 0x0001 | 0x0002 | 0x0010 | 0x0200; // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER
        const uint previous = 3; // GW_HWNDPREV
        bool raised = (active && !previousState.Active) || (pinned && !previousState.Pinned);
        if (onTop && (!IsClientWindowTopMost(window.Handle) || (raised && !changed) ||
            (pinned && _clientWindow != IntPtr.Zero && GetWindow(window.Handle, previous) == _clientWindow)))
        {
            SetWindowPos(window.Handle, new IntPtr(-1), 0, 0, 0, 0, flags);
        }
        else if (!onTop && (changed || showing) && _clientWindow != IntPtr.Zero)
        {
            // 取消置顶会把窗口放到普通窗口最前面。切出时将其还原到客户端上方，避免挡住新应用。
            var aboveClient = GetWindow(_clientWindow, previous);
            if (aboveClient != IntPtr.Zero && aboveClient != window.Handle && !IsClientWindowTopMost(aboveClient))
                SetWindowPos(window.Handle, aboveClient, 0, 0, 0, 0, flags);
        }
        previousState = (active, pinned);
        if (changed && window == this) UpdatePinStatus();
    }

    private void UpdatePinStatus()
    {
        if (_hoverOnly)
        {
            int count = _lastSelection?.MyTeam.Count ?? 0;
            _windowHeader.SubText = count == 0 ? "" : UiLanguage.IsEnglish ? $"{count} players" : $"{count} 人";
        }
        else _windowHeader.SubText = TopMost ? (UiLanguage.IsEnglish ? "On top" : UiLanguage.T("已置顶")) : "";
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
            control.BackColor = control is AntdUI.PageHeader or TableLayoutPanel || control == _autoBan || control == _autoPick
                ? palette.SurfaceRaised : palette.Surface;
            control.ForeColor = palette.TextPrimary;
            if (control is AntdUI.Button button)
            {
                if (button.Type == AntdUI.TTypeMini.Primary)
                {
                    button.BackColor = palette.IsDark ? Color.FromArgb(24, 103, 184) : palette.Accent;
                    button.ForeColor = Color.White;
                }
                else
                {
                    button.DefaultBack = palette.SurfaceMuted;
                    button.DefaultBorderColor = palette.Border;
                }
            }
            foreach (Control child in control.Controls) Apply(child);
        }
        Apply(this);
        _autoBan.PrefixColor = _autoPick.PrefixColor = palette.TextSecondary;
        _autoBan.ForeColor = _autoBan.Tag is true ? palette.Accent : palette.TextSecondary;
        _autoPick.ForeColor = _autoPick.Tag is true ? palette.Accent : palette.TextSecondary;
        _buildStatus.ForeColor = palette.Accent;
        _benchStatus.ForeColor = palette.TextSecondary;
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

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>读取 DWM 管理的窗口属性。</summary>
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
