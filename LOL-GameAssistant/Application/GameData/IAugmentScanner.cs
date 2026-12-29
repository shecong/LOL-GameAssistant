namespace LOL_GameAssistant.Application.GameData;

/// <summary>在本机识别当前强化选项的扫描接口。</summary>
public interface IAugmentScanner
{
    /// <summary>执行本机强化选项识别。</summary>
    Task<AugmentScanResult> ScanAsync(CancellationToken cancellationToken = default);
}

internal interface IAugmentScannerWarmup
{
    void WarmUp();
}

/// <summary>面板显示简短的故障阶段和处理方式，原始异常留给本机诊断。</summary>
internal sealed class AugmentScanException(string message, Exception? inner = null, bool pauseAutomatic = true)
    : Exception(message, inner)
{
    internal bool PauseAutomatic { get; } = pauseAutomatic;
}

internal enum OcrModelRecovery { None, DownloadModels, FullPackage }

/// <summary>强化扫描识别出的标识、状态说明和原始识别文本。</summary>
public sealed record AugmentScanResult(IReadOnlyList<int> AugmentIds, string Message, string? RecognizedText = null)
{
    internal OcrModelRecovery ModelRecovery { get; init; }
    public DateTimeOffset ScannedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<AugmentCardScan> Cards { get; init; } = [];
}
public sealed record AugmentScanCandidate(int Id, double MatchScore);
public sealed record AugmentCardScan(int Position, int? Id, string Text, IReadOnlyList<AugmentScanCandidate> Candidates, bool Corrected = false);
public sealed record AugmentCatalogChoice(int Id, string Name, string? Description = null);

public interface IAugmentReviewService
{
    AugmentScanResult? LastScan { get; }
    IReadOnlyList<AugmentCatalogChoice> Choices { get; }

    Task<AugmentScanResult> CorrectAsync(int position, int id, CancellationToken token = default);
}
