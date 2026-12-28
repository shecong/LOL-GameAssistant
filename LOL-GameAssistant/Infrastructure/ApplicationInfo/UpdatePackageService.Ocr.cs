using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Infrastructure.GameData;
using System.Security.Cryptography;

namespace LOL_GameAssistant.Infrastructure.ApplicationInfo;

internal sealed partial class UpdatePackageService
{
    private static HashSet<string> ModelPaths(string version) =>
        OcrModelFiles.FileNames.Select(name => $"Resources/OCR/{version}/{name}").ToHashSet(StringComparer.Ordinal);

    private static List<string> InvalidModels(string root, HashSet<string> paths, Dictionary<string, string> hashes,
        CancellationToken ct)
    {
        var invalid = new List<string>();
        foreach (string relative in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (!hashes.TryGetValue(relative, out var hash)) throw new InvalidDataException($"清单缺少 OCR 模型：{relative}");
            string path = Path.Combine(root, relative);
            RejectReparsePoints(path);
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                if (stream.Length > 0 && CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(hash)))
                    continue;
            }
            invalid.Add(relative);
        }
        return invalid;
    }

    private async Task CompleteOcrStageAsync(OcrUpdateAsset ocr, UpdateRelease release, bool useServer,
        string stage, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        var paths = ModelPaths(ocr.Version);
        var hashes = ReadFileList(stage, ct);
        progress?.Report(new(0, 0, "正在核对本地 OCR 模型"));
        // 新版清单是唯一依据。同版本但内容损坏也必须重新下载，不能仅按目录名复用。
        if (InvalidModels(_installDirectory, paths, hashes, ct).Count == 0)
        {
            foreach (string relative in paths)
            {
                ct.ThrowIfCancellationRequested();
                string target = Path.Combine(stage, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(_installDirectory, relative), target);
            }
            return;
        }
        await DownloadModelsAsync(ocr, release, useServer, stage, paths, progress, ct).ConfigureAwait(false);
        // 调用方会对合并后的完整目录执行 VerifyStage，然后才生成更新任务。
    }

    private async Task DownloadModelsAsync(OcrUpdateAsset ocr, UpdateRelease release, bool useServer,
        string stage, HashSet<string> paths, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        string zip = Path.Combine(Path.GetDirectoryName(stage)!, "ocr.zip");
        await DownloadAsync(AssetUrl(release, ocr.Package, useServer), zip, ocr, progress, ct, "正在下载 OCR 模型").ConfigureAwait(false);
        await Task.Run(() => Extract(zip, stage, ct, paths), ct).ConfigureAwait(false);
        File.Delete(zip);
    }

    /// <summary>只修复当前版本清单内的模型文件。校验通过时不访问网络，也不重装应用。</summary>
    internal async Task<bool> RepairOcrModelsAsync(IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        using var operation = BeginOperation();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_prepareTimeout);
        var ct = deadline.Token;
        string root = Path.Combine(_installDirectory, ".update");
        RejectReparsePoints(root);
        if (File.Exists(Path.Combine(root, "active-job.txt"))) throw new IOException("请先完成助手更新或恢复。");
        if (!File.Exists(Path.Combine(_installDirectory, ManifestFile)))
            throw new InvalidDataException("当前目录缺少安装文件清单，请从完整包恢复。");
        var paths = ModelPaths(OcrModelFiles.Version);
        var hashes = ReadFileList(_installDirectory, ct);
        var invalid = await Task.Run(() => InvalidModels(_installDirectory, paths, hashes, ct), ct).ConfigureAwait(false);
        if (invalid.Count == 0) return false;

        string temp = Path.Combine(root, "ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var release = await ServerUpdateReleaseService.InstalledReleaseAsync(_installDirectory, ct).ConfigureAwait(false);
            string stage = Path.Combine(temp, "stage");
            async Task FetchAsync(UpdateRelease source, bool server)
            {
                var manifest = await ReadManifestAsync(source, server, ct, requireNewer: false).ConfigureAwait(false);
                if (!server && UpdatePlatform.MatchesPublicFile(manifest.Package, installer: false))
                {
                    // 四包发行没有单独的模型附件。仅提取当前版本需要的模型，仍以安装目录清单逐个校验。
                    string zip = Path.Combine(temp, "ocr.zip");
                    await DownloadAsync(AssetUrl(source, manifest.Package), zip, manifest, progress, ct,
                        "正在下载同版本便携包以修复 OCR").ConfigureAwait(false);
                    await Task.Run(() => Extract(zip, stage, ct, paths, modelsFromFullPackage: true), ct).ConfigureAwait(false);
                    return;
                }
                if (manifest.Ocr is not { } ocr || ocr.Version != OcrModelFiles.Version)
                    throw new InvalidDataException("当前版本未提供匹配的 OCR 模型，请用同版本安装程序或完整便携包恢复。");
                await DownloadModelsAsync(ocr, source, server, stage, paths, progress, ct).ConfigureAwait(false);
            }

            if (release.ServerManifestUrl != null)
            {
                try { await FetchAsync(release, true).ConfigureAwait(false); }
                catch (HttpRequestException) when (!ct.IsCancellationRequested)
                {
                    File.Delete(Path.Combine(temp, "ocr.zip"));
                }
            }
            if (!Directory.Exists(stage))
            {
                try { await FetchAsync(release, false).ConfigureAwait(false); }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // 历史 GitHub 发行允许不带 v 前缀的数字标签。
                    await FetchAsync(release with { TagName = release.Version.ToString(3) }, false).ConfigureAwait(false);
                }
            }
            // 以本地安装时记录的哈希约束修复内容。校验全部成功之前不触碰安装中的模型。
            if (InvalidModels(stage, paths, hashes, ct).Count > 0)
                throw new InvalidDataException("下载的 OCR 模型与已安装版本不一致。");
            ct.ThrowIfCancellationRequested();
            foreach (string relative in invalid)
            {
                string target = Path.Combine(_installDirectory, relative);
                RejectReparsePoints(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Path.Combine(stage, relative), target, overwrite: true);
            }
            return true;
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
