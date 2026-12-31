using Sdcb.SimdPaddleOCR;
using LOL_GameAssistant.Infrastructure.ApplicationInfo;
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
    // 清单和 ZIP 统一使用正斜杠。加载、独立修复及精简更新从同一相对目录解析。
    internal const string Root = "Resources/OCR/";
    internal static string RelativeDirectory(string version) => Root + version;
    internal static string DirectoryPath { get; } = Path.GetFullPath(RelativeDirectory(Version), AppContext.BaseDirectory);
    internal static IReadOnlyList<string> FileNames { get; } = [Detection, Classification, Recognition, Dictionary];

    internal readonly record struct Status(bool IsAvailable, long TotalBytes, string Message, bool HasManifest);

    internal static Status GetStatus(bool verifyManifest = false)
    {
        bool hasManifest;
        try { hasManifest = new FileInfo(Path.Combine(AppContext.BaseDirectory, "update-files.txt")) is { Exists: true, Length: > 0 }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { hasManifest = false; }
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
        // 正常扫描不重复解析整份安装清单。只有显示维护入口或提示缺件时才检查能否修复。
        if (hasManifest && (verifyManifest || unavailable.Count != 0))
            hasManifest = UpdatePackageService.HasOcrManifest(AppContext.BaseDirectory);
        if (unavailable.Count == 0) return new(true, total, "本机 OCR 模型已就绪。", hasManifest);
        string recovery = hasManifest
            ? "请在「下载中心 → 助手更新」点击「下载 OCR 模型」。"
            : "安装清单缺失或无效，请在「下载中心 → 助手更新」下载完整包并完整解压。";
        return new(false, total, $"[OCR-01] 需要下载 OCR 模型。{recovery}缺失或不可用的文件：{string.Join("、", unavailable)}。", hasManifest);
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
