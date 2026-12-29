using LOL_GameAssistant.Application.Builds;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.BaseViewForm;
using System.Reflection;
using System.Runtime.InteropServices;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class MayhemFullscreenTests
{
    [Fact]
    public void TrackingPublishesIntoGameWithoutShowingDesktopWindowEvenDuringScan() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var bridge = new RecordingBridge();
                using var window = new MayhemOverlayController(new EmptyScanner(), bridge);
                SetField(window, "_tracking", true);
                SetField(window, "_mayhemActive", true);
                nint foreground = GetForegroundWindow();
                for (int i = 0; i < 3; i++) window.MaintainOverlayVisibility();
                Assert.Equal(3, bridge.Frames.Count);
                Assert.Equal(foreground, GetForegroundWindow());
                SetField(window, "_scanning", true);
                window.MaintainOverlayVisibility();
                Assert.True(bridge.Frames[^1].Scanning);
                window.StopTracking();
                window.MaintainOverlayVisibility();
                Assert.False(bridge.Enabled);
                Assert.Equal(4, bridge.Frames.Count);
            });

    [Fact]
    public void OnlyMayhemPublishesAndNativeCommandsChangeRarityAndCollapse() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var bridge = new RecordingBridge();
                using var window = new MayhemOverlayController(new EmptyScanner(), bridge);
                SetField(window, "_tracking", true);
                window.MaintainOverlayVisibility();
                Assert.Empty(bridge.Frames);
                SetField(window, "_mayhemActive", true);
                bridge.Command = 12;
                window.MaintainOverlayVisibility();
                window.MaintainOverlayVisibility();
                Assert.Equal(2, bridge.Frames[^1].Rarity);
                bridge.Command = 2;
                window.MaintainOverlayVisibility(); window.MaintainOverlayVisibility();
                Assert.True(bridge.Frames[^1].Collapsed);
                bridge.Command = 2;
                window.MaintainOverlayVisibility(); window.MaintainOverlayVisibility();
                Assert.False(bridge.Frames[^1].Collapsed);
                SetField(window, "_mayhemActive", false);
                window.MaintainOverlayVisibility();
                Assert.False(bridge.Enabled);
            });

    [Fact]
    public void NativeScanCommandRunsOnceAndKeepsDesktopHidden() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var bridge = new RecordingBridge();
                var scanner = new PendingScanner();
                using var window = new MayhemOverlayController(scanner, bridge) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
                SetField(window, "_tracking", true); SetField(window, "_mayhemActive", true);
                bridge.Command = 1;
                window.MaintainOverlayVisibility();
                bridge.Command = 1;
                window.MaintainOverlayVisibility();
                Assert.Equal(1, scanner.Calls);
                Assert.True(bridge.Frames[^1].Scanning);
                scanner.Completion.SetResult(new AugmentScanResult([], "测试识别结果"));
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    System.Windows.Forms.Application.DoEvents();
                    window.MaintainOverlayVisibility();
                    return !bridge.Frames[^1].Scanning;
                }, TimeSpan.FromSeconds(5)));
                Assert.Contains("测试识别结果", bridge.Frames[^1].Offered);
            });

    [Fact]
    public void ManualScanShowsFailureStageInsteadOfRawInnerException() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var bridge = new RecordingBridge { Command = 1 };
        var scanner = new PendingScanner();
        using var window = new MayhemOverlayController(scanner, bridge) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
        SetField(window, "_tracking", true);
        SetField(window, "_mayhemActive", true);
        scanner.Completion.SetException(new AugmentScanException("[OCR-03] 模型加载失败", new IOException("inner detail")));
        window.MaintainOverlayVisibility();
        window.MaintainOverlayVisibility();
        Assert.False(bridge.Frames[^1].Scanning);
        Assert.Contains("[OCR-03]", bridge.Frames[^1].Offered);
        Assert.DoesNotContain("inner detail", bridge.Frames[^1].Offered);
    });

    [Fact]
    public void MissingModelsGiveDownloadInstructionsAndAllowManualRetry() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var bridge = new RecordingBridge { Command = 1 };
        int calls = 0;
        var scanner = SecondPhaseRegressionTests.Service<IAugmentScanner>((_, _) =>
            Task.FromResult(++calls == 1
                ? new AugmentScanResult([], "[OCR-01] det.onnx") { ModelRecovery = OcrModelRecovery.DownloadModels }
                : new AugmentScanResult([], "扫描完成") { Cards = [new(0, null, "", [])] }));
        using var window = new MayhemOverlayController(scanner, bridge) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
        SetField(window, "_tracking", true);
        SetField(window, "_mayhemActive", true);
        window.MaintainOverlayVisibility();
        RunAutomaticScan(window);
        window.MaintainOverlayVisibility();
        Assert.Equal(1, calls);
        Assert.Contains("请先下载 OCR 模型", bridge.Frames[^1].Offered);
        Assert.Contains("下载中心 → 助手更新", bridge.Frames[^1].Offered);
        Assert.DoesNotContain("det.onnx", bridge.Frames[^1].Offered);
        Assert.False(bridge.Frames[^1].Scanning);
        bridge.Command = 1;
        window.MaintainOverlayVisibility();
        window.MaintainOverlayVisibility();
        Assert.Contains("扫描完成", bridge.Frames[^1].Offered);
        RunAutomaticScan(window);
        Assert.Equal(3, calls);
    });

    [Fact]
    public void OverlayNotReadyShowsTheFailureAndAllowsAutomaticRetry() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var bridge = new RecordingBridge();
        int calls = 0;
        var scanner = SecondPhaseRegressionTests.Service<IAugmentScanner>((_, _) =>
        {
            calls++;
            return Task.FromException<AugmentScanResult>(new AugmentScanException("[OCR-02] 未就绪", pauseAutomatic: false));
        });
        using var window = new MayhemOverlayController(scanner, bridge) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
        SetField(window, "_tracking", true);
        SetField(window, "_mayhemActive", true);
        RunAutomaticScan(window);
        RunAutomaticScan(window);
        window.MaintainOverlayVisibility();
        Assert.Equal(2, calls);
        Assert.Contains("[OCR-02]", bridge.Frames[^1].Offered);
        Assert.False(bridge.Frames[^1].Scanning);
    });

    [Fact]
    public void FailedWorkerPausesAutomaticRequestsUntilAManualScanSucceeds() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var bridge = new RecordingBridge();
        int calls = 0;
        var scanner = SecondPhaseRegressionTests.Service<IAugmentScanner>((_, _) => ++calls == 1
            ? Task.FromException<AugmentScanResult>(new AugmentScanException("[OCR-06] 进程中断", new EndOfStreamException()))
            : Task.FromResult(new AugmentScanResult([1001], "已识别")));
        IReadOnlyList<AugmentInfo> catalog = [new(1001, "增幅一", null, Rarity: 1)];
        var augments = SecondPhaseRegressionTests.Service<IAugmentInfoService>((_, _) => Task.FromResult(catalog));
        using var window = new MayhemOverlayController(scanner, bridge, augments) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
        SetField(window, "_tracking", true);
        SetField(window, "_mayhemActive", true);
        RunAutomaticScan(window);
        RunAutomaticScan(window);
        window.MaintainOverlayVisibility();
        Assert.Equal(1, calls);
        Assert.False(bridge.Frames[^1].Scanning);
        Assert.Contains("[OCR-06]", bridge.Frames[^1].Offered);
        bridge.Command = 1;
        window.MaintainOverlayVisibility();
        window.MaintainOverlayVisibility();
        Assert.Contains("增幅一", bridge.Frames[^1].Offered);
        RunAutomaticScan(window);
        Assert.Equal(3, calls);
    });

    [Fact]
    public void ScannedOffersKeepStatsAndDescriptionsWithoutRarityPrefixes() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var bridge = new RecordingBridge();
        var scanner = new PendingScanner();
        IReadOnlyList<AugmentInfo> catalog =
        [
            new(1001, "增幅一", null, Rarity: 1) { Description = "效果一" },
            new(1002, "增幅二", null, Rarity: 2) { Description = "效果二" }
        ];
        var augments = SecondPhaseRegressionTests.Service<IAugmentInfoService>((_, _) => Task.FromResult(catalog));
        using var window = new MayhemOverlayController(scanner, bridge, augments) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
        SetField(window, "_tracking", true);
        SetField(window, "_mayhemActive", true);
        SetField(window, "_choices", new OpggBuildChoices(true, "", "测试英雄", "", [], Augments:
            [new(1001, 1, 10, 1), new(1001, 1, 200, 100), new(1002, 2, 100, 60)]));
        bridge.Command = 1;
        window.MaintainOverlayVisibility();
        scanner.Completion.SetResult(new AugmentScanResult([1002, 1001], "已识别"));

        SecondPhaseRegressionTests.PumpUntil(() =>
        {
            window.MaintainOverlayVisibility();
            return !bridge.Frames[^1].Scanning;
        });
        string offered = bridge.Frames[^1].Offered;
        Assert.Contains("1. 增幅一  ", offered);
        Assert.Contains("2. 增幅二  ", offered);
        Assert.Contains($"{50d:0.0}% · {200:N0}", offered);
        Assert.Contains("\t效果一", offered);
        Assert.Contains("\t效果二", offered);
    });

    [Theory]
    [InlineData(0, 0, -1, 0)]
    [InlineData(1, 1, -1, 1)]
    [InlineData(2, 2, 1, 2)]
    [InlineData(1, 2, -1, -1)]
    [InlineData(-1, -1, -1, -1)]
    public void ScannedOffersSelectTheCorrespondingRecommendationTab(int first, int second, int third, int expected) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            using var bridge = new RecordingBridge();
            var scanner = new PendingScanner();
            IReadOnlyList<AugmentInfo> catalog = [new(1001, "增幅一", null, Rarity: first),
                new(1002, "增幅二", null, Rarity: second), new(1003, "增幅三", null, Rarity: third)];
            var augments = SecondPhaseRegressionTests.Service<IAugmentInfoService>((_, _) => Task.FromResult(catalog));
            using var window = new MayhemOverlayController(scanner, bridge, augments) { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
            SetField(window, "_tracking", true);
            SetField(window, "_mayhemActive", true);
            int initial = expected == 0 ? 2 : 0;
            SetField(window, "_rarity", initial);
            SetField(window, "_namedAugments", catalog.ToDictionary(item => item.Id));
            SetField(window, "_choices", new OpggBuildChoices(true, "", "测试英雄", "", [], Augments:
                [new(1001, -1, 200, 100), new(1002, -1, 120, 60), new(1003, -1, 100, 60)]));
            scanner.Completion.SetResult(new AugmentScanResult([1001, 1002, 1003], "已识别"));

            RunAutomaticScan(window);
            window.MaintainOverlayVisibility();
            Assert.Equal(expected >= 0 ? expected : initial, bridge.Frames[^1].Rarity);
            if (expected >= 0) Assert.Contains("增幅一", bridge.Frames[^1].Recommendations);

            bridge.Command = initial + 10; // Manual tab choice survives a repeat of the same offers.
            window.MaintainOverlayVisibility();
            RunAutomaticScan(window);
            window.MaintainOverlayVisibility();
            Assert.Equal(initial, bridge.Frames[^1].Rarity);

            if (expected < 0) return;
            bridge.Command = 1; // An explicit rescan follows the cards again.
            window.MaintainOverlayVisibility();
            SecondPhaseRegressionTests.PumpUntil(() =>
            {
                window.MaintainOverlayVisibility();
                return !bridge.Frames[^1].Scanning;
            });
            Assert.Equal(expected, bridge.Frames[^1].Rarity);
        });

    [Theory]
    [InlineData(420, false)]
    [InlineData(2400, true)]
    public void ModeGatesTimersAndScanningIsOptIn(int queue, bool mayhem) => MatchListScrollingTests.OnUiThread(() =>
    {
        var context = SecondPhaseRegressionTests.Service<Application.Coaching.IAiCoachingService>((_, _) =>
            Task.FromResult(new Domain.Coaching.AiGameContext { Phase = "InProgress", QueueId = queue }));
        var scanner = new PendingScanner();
        scanner.Completion.SetResult(new AugmentScanResult([], ""));
        using var bridge = new RecordingBridge();
        using var window = new MayhemOverlayController(scanner, bridge, context: context)
            { GameBounds = () => new Rectangle(0, 0, 1280, 720) };
        bool Running(string field) => ((System.Windows.Forms.Timer)typeof(MayhemOverlayController)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Enabled;
        window.StartTracking();
        window.PollAsync().GetAwaiter().GetResult();
        Assert.Equal(mayhem, Running("_timer"));
        Assert.Equal(mayhem, Running("_visibilityTimer"));
        Assert.Equal(0, scanner.Calls);
        if (!mayhem) return;
        window.StartTracking(automatic: true);
        window.PollAsync().GetAwaiter().GetResult();
        Assert.Equal(1, scanner.Calls);
        bridge.Command = 2;
        window.MaintainOverlayVisibility();
        Assert.False(Running("_timer"));
        RunAutomaticScan(window);
        Assert.Equal(1, scanner.Calls);
        bridge.Command = 2;
        window.MaintainOverlayVisibility();
        Assert.True(Running("_timer"));
    });

    private static void RunAutomaticScan(MayhemOverlayController window)
    {
        var method = typeof(MayhemOverlayController).GetMethod("ScanOffersAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var scan = (Task)method.Invoke(window, [true])!;
        SecondPhaseRegressionTests.PumpUntil(() => scan.IsCompleted);
        scan.GetAwaiter().GetResult();
    }

    private static void SetField(MayhemOverlayController window, string name, object value) =>
        typeof(MayhemOverlayController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

    private sealed class RecordingBridge : IGameOverlayBridge
    {
        public List<GameOverlayFrame> Frames { get; } = [];
        public bool Enabled { get; private set; }
        public int Command { get; set; }

        public int Publish(GameOverlayFrame frame)
        {
            Enabled = true; Frames.Add(frame);
            int command = Command; Command = 0; return command;
        }

        public void Disable() => Enabled = false;

        public void Dispose() => Disable();

        public Task<GameOverlayCapture?> CaptureAsync(CancellationToken cancellationToken = default) => Task.FromResult<GameOverlayCapture?>(null);
    }

    private sealed class EmptyScanner : IAugmentScanner
    {
        public Task<AugmentScanResult> ScanAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AugmentScanResult([], "未识别"));
    }

    private sealed class PendingScanner : IAugmentScanner
    {
        public int Calls { get; private set; }
        public TaskCompletionSource<AugmentScanResult> Completion { get; } = new();

        public Task<AugmentScanResult> ScanAsync(CancellationToken cancellationToken = default)
        { Calls++; return Completion.Task; }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
