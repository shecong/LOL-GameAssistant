using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>从程序集内嵌模型加载 CPU OCR，支持单文件发布。</summary>
internal sealed class AugmentOcrEngine : IDisposable
{
    private readonly Lock _gate = new();
    private PaddleOcrAll? _model;
    private bool _disposed;

    // The scanner owns this session. Chat calibration and login still create
    // independent pipelines and can dispose them without affecting a scan.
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

    internal static PaddleOcrAll Create() => PaddleOcrAll.Load(ChineseV6SmallModels.Default, Options());

    internal static PaddleOcrOptions Options() => new()
    {
        UseDirectionClassification = false, // Game titles are upright.
        LineWorkerCount = 1,
        DetIntraOpThreads = 2,
        Detector = new PaddleOcrDetectorOptions { MaxPooledSessions = 1 },
        Recognizer = new PaddleOcrRecognizerOptions { MaxPooledSessions = 1 }
    };
}
