using LOL_GameAssistant.Application.Builds;
using LOL_GameAssistant.Application.Coaching;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Only owns data/timers; the C++ renderer owns every visible game panel.</summary>
internal sealed class MayhemOverlayController : IDisposable
{
    internal Func<Rectangle?> GameBounds = () => WindowHoldController.TryGetForegroundGameBounds(out var bounds) ? bounds : null;
    private readonly IAiCoachingService _context;
    private readonly IOpggBuildApplyService _builds = AppCompositionRoot.OpggBuildApplyService;
    private readonly IAugmentScanner _scanner;
    private readonly IGameOverlayBridge _overlay;
    private readonly IAugmentInfoService _augments;
    private readonly IGameAssetService _assets = AppCompositionRoot.GameAssetService;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 6000 };
    private readonly System.Windows.Forms.Timer _visibilityTimer = new() { Interval = 100 };
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyDictionary<int, AugmentInfo> _namedAugments = new Dictionary<int, AugmentInfo>();
    private string _coreRecommendation = "", _status = "", _recommendations = "", _offered = "";
    private int _rarity;
    private OpggBuildChoices? _choices;
    private DateTimeOffset _loadedAt, _lastAutoScanAt;
    private int _championId, _autoScanMisses;
    private bool _autoScan, _automaticScanRunning, _autoScanPaused;
    private int _epoch, _modeMisses;
    private CancellationTokenSource? _scan;
    private Domain.Coaching.AiGameContext? _match;
    private bool _tracking, _mayhemActive, _busy, _scanning, _collapsed;
    private string _lastRarityOfferKey = "";
    private GameOverlayFrame? _lastFrame;
    internal bool HighPerformance { get; set; }
    public bool IsDisposed { get; private set; }

    public MayhemOverlayController() : this(AppCompositionRoot.AugmentScanner)
    {
    }

    internal MayhemOverlayController(IAugmentScanner scanner, IGameOverlayBridge? overlay = null,
        IAugmentInfoService? augments = null, IAiCoachingService? context = null)
    {
        _context = context ?? AppCompositionRoot.AiCoachingService;
        _scanner = scanner; _overlay = overlay ?? AppCompositionRoot.GameOverlay;
        _augments = augments ?? AppCompositionRoot.AugmentInfoService;
        _timer.Tick += async (_, _) =>
        {
            try { await PollAsync(); }
            catch (Exception error) { Report("增幅推荐", "定时刷新失败", error.Message, error); }
        };
        _visibilityTimer.Tick += (_, _) => MaintainOverlayVisibility();
        UiLanguage.Changed += LanguageChanged;
    }

    private static void Report(string component, string status, string detail, Exception? error = null)
    {
        try
        {
            RuntimeDiagnostics.Report(component, status, detail);
            if (error != null) RuntimeDiagnostics.WriteException(error);
        }
        catch { /* 诊断订阅者异常不影响扫描和界面回调。 */ }
    }

    private static string ErrorText(string message)
    {
        try { return UiLanguage.T(message); }
        catch { return message; }
    }

    private static void CancelSafely(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (Exception error) { Report("增幅 OCR", "取消回调失败", error.Message, error); }
    }

    private async void LanguageChanged(object? sender, EventArgs args)
    {
        if (IsDisposed) return;
        _offered = "";
        if (_choices != null) try { await RenderRecommendationsAsync(); }
            catch (Exception ex) { if (!IsDisposed) _status = ErrorText($"数据暂不可用：{ex.Message}"); }
    }

    public void StartTracking(bool automatic = false)
    {
        if (IsDisposed) return;
        if (_autoScan && !automatic && _automaticScanRunning) CancelSafely(_scan);
        if (!_autoScan && automatic && _mayhemActive && !_collapsed) _timer.Interval = 6000;
        _autoScan = automatic;
        if (_tracking) return;
        _tracking = true; _status = UiLanguage.T("正在读取当前对局与海克斯数据…");
        _timer.Interval = 2000;
        _timer.Start();
    }

    public void StopTracking()
    {
        if (IsDisposed) return;
        _tracking = _mayhemActive = false; _timer.Stop(); _visibilityTimer.Stop();
        try { _overlay.Disable(); }
        catch (Exception error) { Report("游戏覆盖层", "关闭侧边栏失败", error.Message, error); }
        _epoch++; _modeMisses = 0;
        CancelSafely(_scan);
        _match = null; _choices = null; _autoScanMisses = 0; _autoScanPaused = false;
        _lastFrame = null;
        _collapsed = false; _lastAutoScanAt = default;
        _lastRarityOfferKey = _offered = _recommendations = _coreRecommendation = "";
    }

    internal void MaintainOverlayVisibility()
    {
        try { UpdateOverlayVisibility(); }
        catch (Exception error) { Report("游戏覆盖层", "刷新侧边栏失败", error.Message, error); }
    }

    private void UpdateOverlayVisibility()
    {
        if (IsDisposed) return;
        if (!_tracking || !_mayhemActive) { _overlay.Disable(); return; }
        // Keep command polling alive for the native panel, but back off while
        // neither the foreground game nor its interactive panel is active.
        int interval = VisibilityPollInterval(GameBounds() != null, _collapsed, HighPerformance);
        if (_visibilityTimer.Interval != interval) _visibilityTimer.Interval = interval;
        // Publish 同时接收点击指令。内容相同时复用原帧，让桥接层跳过重复绘制，仍能响应操作。
        string title = UiLanguage.T("海克斯大乱斗 · 增幅侧边栏");
        if (_lastFrame == null || _lastFrame.Title != title || _lastFrame.Status != _status ||
            _lastFrame.Recommendations != _recommendations || _lastFrame.Offered != _offered ||
            _lastFrame.Rarity != _rarity || _lastFrame.Collapsed != _collapsed || _lastFrame.Scanning != _scanning)
            _lastFrame = new(title, _status, _recommendations, _offered, _rarity, _collapsed, _scanning);
        int command = _overlay.Publish(_lastFrame);
        if (command == 1 && !_collapsed && !_scanning) _ = ScanAsync();
        else if (command == 2) { if (_collapsed) Expand(); else Collapse(); }
        else if (command is >= 10 and <= 12) { _rarity = command - 10; RenderSelectedRarity(); }
    }

    internal static int VisibilityPollInterval(bool foreground, bool collapsed, bool highPerformance = false)
    {
        if (!foreground) return 500;
        if (collapsed) return 200;
        return highPerformance ? 66 : 100;
    }

    private void Collapse()
    {
        _collapsed = true;
        _visibilityTimer.Interval = 200;
        _timer.Stop();
        if (_scanning) _offered = "";
        CancelSafely(_scan);
    }

    private void Expand()
    {
        _collapsed = false;
        _visibilityTimer.Interval = VisibilityPollInterval(true, false, HighPerformance);
        _timer.Interval = 1000;
        _timer.Start();
    }

    /// <summary>定期读取游戏上下文和推荐数据。</summary>
    internal async Task PollAsync()
    {
        if (!_tracking || _busy || _collapsed || IsDisposed) return;
        int epoch = _epoch;
        _busy = true;
        try
        {
            _timer.Interval = 6000;
            var context = _match ?? await _context.CollectContextAsync(_lifetime.Token);
            if (!_tracking || _collapsed || IsDisposed || epoch != _epoch) return;
            if (context.Phase != "InProgress")
            {
                _timer.Interval = 15000;
                return;
            }
            bool mayhem = context.QueueId is 2400 or 3270 ||
                context.GameMode.StartsWith("KIWI", StringComparison.OrdinalIgnoreCase);
            if (!mayhem)
            {
                // An empty snapshot is common during loading. Only stop on a confirmed queue.
                if (context.QueueId > 0) _timer.Stop();
                else _timer.Interval = Math.Min(60000, 6000 << Math.Min(3, ++_modeMisses));
                return;
            }
            if (context.MyChampionId > 0) _match = context;
            if (!_mayhemActive)
            {
                _mayhemActive = true;
                if (HighPerformance && _autoScan)
                {
                    try { (_scanner as IAugmentScannerWarmup)?.WarmUp(); }
                    catch (Exception error) { HandleScanFailure(error, automatic: true); }
                }
                _visibilityTimer.Interval = 100;
                _visibilityTimer.Start();
                MaintainOverlayVisibility();
            }
            if (_collapsed) return;
            if (_autoScan && !_autoScanPaused && !_scanning && GameBounds() != null &&
                DateTimeOffset.UtcNow - _lastAutoScanAt >= TimeSpan.FromSeconds(_autoScanMisses >= 2 ? 60 : 18))
            {
                _lastAutoScanAt = DateTimeOffset.UtcNow;
                await ScanOffersAsync(automatic: true);
                if (epoch != _epoch || _collapsed) return;
            }
            if (context.MyChampionId <= 0)
            { _status = UiLanguage.T("正在等待当前英雄数据…"); return; }
            int refreshMinutes = _choices is { Succeeded: true } ? 20 : 1;
            if (_choices == null || _championId != context.MyChampionId ||
                DateTimeOffset.UtcNow - _loadedAt >= TimeSpan.FromMinutes(refreshMinutes))
            {
                _status = UiLanguage.T("正在获取本版本海克斯出装与增幅数据…");
                var choices = await _builds.GetBuildChoicesAsync(context.MyChampionId, context.MyRole,
                    new OpggBuildRequest(context.GameMode, context.QueueId), _lifetime.Token);
                if (!_tracking || IsDisposed || epoch != _epoch || _collapsed) return;
                _choices = choices;
                _championId = context.MyChampionId;
                _loadedAt = DateTimeOffset.UtcNow;
                await RenderRecommendationsAsync();
            }
            if (epoch == _epoch && !_collapsed && !_autoScan && _match != null)
            {
                var remaining = TimeSpan.FromMinutes(_choices is { Succeeded: true } ? 20 : 1) -
                    (DateTimeOffset.UtcNow - _loadedAt);
                _timer.Interval = (int)Math.Clamp(remaining.TotalMilliseconds, 1000, 1200000);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_tracking || epoch != _epoch || _collapsed) return;
            _timer.Interval = 30000;
            Report("增幅推荐", "失败", $"{ex.GetType().Name}: {ex.Message}", ex);
            if (!IsDisposed)
                _status = ErrorText($"数据暂不可用：{ex.Message}") +
                    (UiLanguage.IsEnglish ? "; OCR scanning is still available" : "；仍可扫描增幅卡片");
        }
        finally { _busy = false; }
    }

    /// <summary>将当前英雄的增幅推荐转换为展示内容。</summary>
    private async Task RenderRecommendationsAsync()
    {
        if (_choices is not { Succeeded: true })
        {
            _coreRecommendation = _recommendations = "";
            _namedAugments = new Dictionary<int, AugmentInfo>();
            _status = UiLanguage.T(_choices?.Message ?? "专属数据暂不可用") +
                (UiLanguage.IsEnglish ? "; OCR scanning is still available" : "；仍可扫描增幅卡片");
            return;
        }
        _status = _choices.Options.Count == 0 ? UiLanguage.T(_choices.Message) : UiLanguage.IsEnglish
            ? $"{_choices.ChampionName} · Mayhem augments and build · scan the offers in game"
            : $"{_choices.ChampionName} · 专属增幅与出装；游戏内可点击扫描";
        var choices = _choices;
        var all = choices.Augments ?? Array.Empty<OpggAugmentRecommendation>();
        var named = (await _augments.ResolveAsync(all.Select(item => item.Id))).DistinctBy(item => item.Id).ToDictionary(item => item.Id);
        if (IsDisposed || _lifetime.IsCancellationRequested) return;
        string coreRecommendation = "";
        var core = choices.Options.FirstOrDefault()?.CoreItemIds ?? Array.Empty<int>();
        if (core.Count > 0)
        {
            var itemNames = await Task.WhenAll(core.Select(async id => await _assets.GetItemNameAsync(id) ?? $"#{id}"));
            if (IsDisposed || _lifetime.IsCancellationRequested) return;
            coreRecommendation = (UiLanguage.IsEnglish ? "Core items: " : "专属核心出装：") + string.Join(" → ", itemNames);
        }
        if (!ReferenceEquals(choices, _choices)) return;
        _namedAugments = named;
        _coreRecommendation = coreRecommendation;
        RenderSelectedRarity();
    }

    /// <summary>取得指定稀有度的显示名称。</summary>
    private static string RarityName(int rarity) => rarity switch
    {
        0 => UiLanguage.IsEnglish ? "Silver" : "白银",
        1 => UiLanguage.IsEnglish ? "Gold" : "黄金",
        2 => UiLanguage.IsEnglish ? "Prismatic" : "棱彩",
        _ => UiLanguage.IsEnglish ? "Unknown type" : "类型未知"
    };

    /// <summary>展示当前选中稀有度下的强化推荐。</summary>
    private void RenderSelectedRarity()
    {
        if (IsDisposed || _choices is not { Succeeded: true }) return;
        int rarity = Math.Clamp(_rarity, 0, 2);
        var top = AugmentRecommendationGroups.Select(_choices.Augments ?? [], _namedAugments, rarity);
        var lines = new List<string>
        {
            UiLanguage.IsEnglish ? $"{RarityName(rarity)} augments · matches ↓, win rate ↓"
                : $"{RarityName(rarity)}增幅推荐（场数↓，同场数按胜率↓）"
        };
        foreach (var augment in top)
            lines.Add(AugmentOverlayText.Format(
                $"{DisplayName(_namedAugments.GetValueOrDefault(augment.Id))}  {augment.WinRate:0.0}%  · {augment.Matches:N0} " +
                (UiLanguage.IsEnglish ? "matches" : "场"), _namedAugments.GetValueOrDefault(augment.Id)?.Description));
        if (top.Count == 0)
            lines.Add(UiLanguage.IsEnglish ? "No champion samples for this type yet" : "暂无该类型的英雄推荐样本");
        if (!string.IsNullOrEmpty(_coreRecommendation))
        {
            lines.Add("");
            lines.Add(_coreRecommendation);
        }
        _recommendations = string.Join(Environment.NewLine, lines);
    }

    /// <summary>执行本机强化选项识别。</summary>
    private async Task ScanAsync()
    {
        try { await ScanOffersAsync(automatic: false); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { HandleScanFailure(error, automatic: false); }
    }

    private void HandleScanFailure(Exception error, bool automatic, bool readingRecommendations = false)
    {
        if (IsDisposed || !_tracking) return;
        Exception cause = error.GetBaseException();
        string message = readingRecommendations
            ? "[OCR-05] 卡片已识别，推荐数据处理失败，请重试。"
            : error is AugmentScanException ? error.Message : $"OCR 扫描失败：{cause.Message}";
        if (error is AugmentScanException { PauseAutomatic: true } && (automatic || _autoScan))
        {
            _autoScanPaused = true;
            _offered = ErrorText(message) + (UiLanguage.IsEnglish
                ? " Auto-scan paused. Scan manually to resume."
                : " 自动扫描已暂停，手动识别成功后恢复。");
        }
        else if (!automatic || error is AugmentScanException) _offered = ErrorText(message);
        Report("增幅 OCR", "失败", $"{message} · {cause.GetType().Name} 0x{cause.HResult:X8} · {cause.Message}", cause);
    }

    /// <summary>识别当前屏幕中的强化选项并更新推荐结果。</summary>
    private async Task ScanOffersAsync(bool automatic)
    {
        if (IsDisposed || !_tracking || _collapsed || _scanning || (automatic && _autoScanPaused)) return;
        if (GameBounds() == null)
        {
            if (!automatic) _offered = ErrorText("[OCR-02] 请将游戏切回前台后重试识别。");
            return;
        }
        if (!automatic) _lastAutoScanAt = DateTimeOffset.UtcNow;
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scan = scan;
        _automaticScanRunning = automatic;
        _scanning = true;
        bool readingRecommendations = false;
        try
        {
            if (!automatic) _offered = UiLanguage.T("正在识别屏幕中央的增幅卡片…");
            Report("增幅 OCR", automatic ? "自动识别开始" : "手动识别开始", $"助手 PID {Environment.ProcessId}");
            // The game capture runs before the overlay is drawn, so we don't
            // need to move or hide the sidebar while scanning the cards.
            AugmentScanResult result = await _scanner.ScanAsync(scan.Token);
            if (IsDisposed || scan.IsCancellationRequested || !_tracking) return;
            if (result.ModelRecovery != OcrModelRecovery.None)
            {
                // 模型未安装时保留下载提示，不能被后续自动扫描按“未命中”清空。
                _autoScanPaused = true;
                _autoScanMisses = 0;
                _lastRarityOfferKey = "";
                _offered = result.ModelRecovery == OcrModelRecovery.DownloadModels
                    ? ErrorText("请先下载 OCR 模型\n下载中心 → 助手更新\n点击「下载 OCR 模型」")
                    : ErrorText("请先下载 OCR 模型\n下载中心 → 助手更新\n下载完整包并解压");
                Report("增幅 OCR", "需要下载模型", result.Message);
                return;
            }
            if (!automatic && _autoScanPaused && (result.AugmentIds.Count > 0 || result.Cards.Count > 0))
            {
                _autoScanPaused = false;
                _lastAutoScanAt = DateTimeOffset.UtcNow;
            }
            if (result.AugmentIds.Count == 0)
            {
                Report("增幅 OCR", "未识别", result.Message);
                if (!automatic) _offered = UiLanguage.T(result.Message);
                else
                {
                    if (++_autoScanMisses >= 2) _offered = _lastRarityOfferKey = "";
                }
                return;
            }
            _autoScanMisses = 0;
            Report("增幅 OCR", "已识别", result.Message);
            readingRecommendations = true;
            string offerKey = string.Join(",", result.AugmentIds.Order());
            var named = (await _augments.ResolveAsync(result.AugmentIds)).DistinctBy(item => item.Id).ToDictionary(item => item.Id);
            if (IsDisposed || scan.IsCancellationRequested || !_tracking) return;
            var stats = (_choices?.Augments ?? Array.Empty<OpggAugmentRecommendation>())
                .OrderByDescending(item => item.Matches).DistinctBy(item => item.Id).ToDictionary(item => item.Id);
            if (DetectOfferRarity(result.AugmentIds, named, stats) is int rarity)
            {
                // Do not undo a manual tab change on each automatic scan of the same cards.
                if ((!automatic || offerKey != _lastRarityOfferKey) && _rarity != rarity)
                {
                    _rarity = rarity;
                    RenderSelectedRarity();
                }
                _lastRarityOfferKey = offerKey;
            }
            var scored = result.AugmentIds.Select(id => (Id: id, Stats: stats.GetValueOrDefault(id)))
                .OrderByDescending(item => item.Stats?.Matches ?? -1)
                .ThenByDescending(item => item.Stats?.WinRate ?? -1).ToArray();
            _offered = (UiLanguage.IsEnglish ? "Detected offers · recommended order" : "本次识别 · 建议顺序") + Environment.NewLine +
                string.Join(Environment.NewLine, scored.Select((item, index) =>
                    AugmentOverlayText.Format($"{index + 1}. {DisplayName(named.GetValueOrDefault(item.Id))}  " +
                    (item.Stats == null ? (UiLanguage.IsEnglish ? "No champion sample" : "暂无该英雄样本") :
                        $"{item.Stats.WinRate:0.0}% · {item.Stats.Matches:N0} " + (UiLanguage.IsEnglish ? "matches" : "场")),
                        named.GetValueOrDefault(item.Id)?.Description)));
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!scan.IsCancellationRequested) HandleScanFailure(ex, automatic, readingRecommendations);
        }
        finally
        {
            _scan = null; _scanning = _automaticScanRunning = false;
        }
    }

    private static int? DetectOfferRarity(IReadOnlyList<int> ids, IReadOnlyDictionary<int, AugmentInfo> named,
        IReadOnlyDictionary<int, OpggAugmentRecommendation> stats)
    {
        Span<int> counts = [0, 0, 0];
        int known = 0;
        foreach (int id in ids.Distinct())
        {
            int? rarity = named.GetValueOrDefault(id)?.Rarity;
            if (rarity is not (>= 0 and <= 2)) rarity = stats.GetValueOrDefault(id)?.Rarity;
            if (rarity is not (>= 0 and <= 2)) continue;
            counts[rarity.Value]++;
            known++;
        }
        // A conflicting scan without a clear majority should not move the current tab.
        for (int rarity = 0; rarity < counts.Length; rarity++)
            if (counts[rarity] > known / 2) return rarity;
        return null;
    }

    private static string DisplayName(AugmentInfo? item) => item == null ? "未知增幅" :
        UiLanguage.IsEnglish && !string.IsNullOrWhiteSpace(item.EnglishName) ? item.EnglishName : item.Name;

    public void Dispose()
    {
        if (IsDisposed) return;
        StopTracking(); IsDisposed = true; CancelSafely(_lifetime); UiLanguage.Changed -= LanguageChanged;
        _timer.Dispose(); _visibilityTimer.Dispose(); _lifetime.Dispose();
    }
}
