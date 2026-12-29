using Sdcb.SimdPaddleOCR;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>从安装目录按需加载 OCR 模型，供增幅扫描、聊天行宽校准及登录器识别使用。</summary>
internal sealed class AugmentOcrEngine : IDisposable
{
    private readonly Lock _gate = new();
    private PaddleOcrAll? _model;
    private bool _disposed;

    // 增幅识别和局内行宽校准在工作进程串行复用模型，登录器单独管理自己的实例。
    internal PaddleOcrAll GetOrCreate()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _model ??= Create();
        }
    }

    internal bool IsLoaded => Volatile.Read(ref _model) != null;

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _model?.Dispose();
            _model = null;
        }
    }

    internal static PaddleOcrAll Create() => OcrModelFiles.Load(Options());

    // 32 位助手不依赖网吧机器上的 32 位 Vulkan 驱动。64 位保留库的自动选择。
    internal static OcrBackend Backend => RuntimeInformation.ProcessArchitecture == Architecture.X86
        ? OcrBackend.Cpu : OcrBackend.Auto;

    internal static PaddleOcrOptions Options() => new()
    {
        UseDirectionClassification = false, // Game titles are upright.
        LineWorkerCount = 1,
        // 32 位进程限制单次并行工作区，减少网吧机器的内存峰值。
        DetIntraOpThreads = Environment.Is64BitProcess ? 2 : 1,
        PreprocessWorkerCount = Environment.Is64BitProcess ? 0 : 1,
        Detector = new PaddleOcrDetectorOptions { Backend = Backend, MaxPooledSessions = 1 },
        Classifier = new PaddleOcrClassifierOptions { Backend = Backend, MaxPooledSessions = 1 },
        Recognizer = new PaddleOcrRecognizerOptions { Backend = Backend, MaxPooledSessions = 1 }
    };
}
