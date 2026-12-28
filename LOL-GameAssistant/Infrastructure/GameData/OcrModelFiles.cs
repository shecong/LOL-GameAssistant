using Sdcb.SimdPaddleOCR;
using System.Reflection;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>安装包与更新器负责校验和部署，识别时只读取当前版本的本机模型。</summary>
internal static class OcrModelFiles
{
    private const string Detection = "det.onnx";
    private const string Classification = "cls.onnx";
    private const string Recognition = "rec.onnx";
    private const string Dictionary = "dict.txt";

    internal static string Version { get; } = typeof(AugmentOcrEngine).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "OcrModelsVersion").Value!;
    internal static string DirectoryPath { get; } = Path.Combine(AppContext.BaseDirectory, "Resources", "OCR", Version);
    internal static IReadOnlyList<string> FileNames { get; } = [Detection, Classification, Recognition, Dictionary];

    internal static (bool IsAvailable, long TotalBytes, string Message) GetStatus()
    {
        long total = 0;
        List<string> unavailable = [];
        foreach (string name in FileNames)
        {
            try
            {
                var file = new FileInfo(Path.Combine(DirectoryPath, name));
                if (file.Exists && file.Length > 0) total += file.Length;
                else unavailable.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unavailable.Add(name);
            }
        }
        if (unavailable.Count == 0) return (true, total, "本机 OCR 模型已就绪。");
        string recovery = File.Exists(Path.Combine(AppContext.BaseDirectory, "update-files.txt"))
            ? "请在下载中心 → 助手更新中点「校验并修复」。"
            : $"请完整解压便携包，保留 Resources/OCR/{Version} 目录。";
        return (false, total, $"[OCR-01] 模型缺失或不可用（{string.Join("、", unavailable)}）。{recovery}");
    }

    internal static PaddleOcrAll Load(PaddleOcrOptions options)
    {
        var status = GetStatus();
        if (!status.IsAvailable) throw new InvalidDataException(status.Message);
        return PaddleOcrAll.Load(
            detectionPath: Path.Combine(DirectoryPath, Detection),
            classificationPath: Path.Combine(DirectoryPath, Classification),
            recognitionPath: Path.Combine(DirectoryPath, Recognition),
            dictionaryPath: Path.Combine(DirectoryPath, Dictionary),
            options: options);
    }
}
