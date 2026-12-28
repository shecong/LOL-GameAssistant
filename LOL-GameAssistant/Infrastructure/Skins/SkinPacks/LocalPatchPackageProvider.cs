using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.Security.Cryptography;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 本机按需薄补丁：从当前游戏 WAD 的 skin0.bin / skinN.bin 生成只含修改后 skin0.bin 的 raw 形式 .fantome，
/// 由 CslolSkinService 继续走完整 mod-tools import → mkoverlay，避免走危险的英雄 WAD 增量 WadPatcher 路径。
/// 仅处理直接路径 skinN.bin + skin0.bin 且两个入口键（角色键/特效 link 键）都齐全的条目；
/// 其余（别名英雄、形态、缺资源、复杂特效）返回 null，自动回退到 v2/在线/传统完整包。
/// </summary>
internal sealed class LocalPatchPackageProvider : IFileSkinPackageProvider
{
    private readonly string _cacheDirectory;

    public LocalPatchPackageProvider(string cacheDirectory) { _cacheDirectory = cacheDirectory; }

    public string Id => "local-patch";
    public FileSkinResourceSource Source => FileSkinResourceSource.LocalPatch;
    public bool IsManifestArtifact => false;

    public async Task<string?> TryResolveAsync(CslolSkinEntry entry, string? gamePath = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || entry.LocalDefinitionSlot is not int slot || slot is <= 0 or >= 1000) return null;
        string champion = entry.ChampionKey;
        if (champion.Length is 0 or > 64 || !champion.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        string wadPath = Path.Combine(gamePath, "DATA", "FINAL", "Champions", champion + ".wad.client");
        if (!File.Exists(wadPath)) return null;
        try
        {
            string fingerprint = CslolGameIndexMirror.IndexFingerprint(wadPath, cancellationToken);
            byte[] cacheKey = SHA256.HashData(Encoding.UTF8.GetBytes($"{entry.Sha256}|{slot}|{fingerprint}"));
            string cacheDir = Path.Combine(_cacheDirectory, Convert.ToHexString(cacheKey)[..32].ToLowerInvariant());
            string cached = Path.Combine(cacheDir, "local-patch.fantome");
            if (File.Exists(cached) && new FileInfo(cached).Length > 256) return cached;
            byte[] zip = await Task.Run(() => BuildPatch(wadPath, champion, slot, cancellationToken), cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(cacheDir);
            string temp = Path.Combine(cacheDir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllBytesAsync(temp, zip, cancellationToken).ConfigureAwait(false);
                File.Move(temp, cached, true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return File.Exists(cached) ? cached : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or ArgumentException)
        { return null; }
    }

    private static byte[] BuildPatch(string wadPath, string champion, int slot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var wad = GameWad.OpenRead(wadPath);
        string basePath = $"DATA/Characters/{champion}/Skins/skin0.bin";
        string sourcePath = $"DATA/Characters/{champion}/Skins/skin{slot}.bin";
        if (!wad.TryFind(basePath, out var baseEntry) || !wad.TryFind(sourcePath, out var sourceEntry) ||
            !baseEntry.IsSupported || !sourceEntry.IsSupported) throw new InvalidDataException("缺少可直接重定向的皮肤定义");
        byte[] baseBin = wad.ReadDecompressed(baseEntry);
        byte[] sourceBin = wad.ReadDecompressed(sourceEntry);
        string directory = champion.ToLowerInvariant();
        uint oldKey1 = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(directory, slot));
        uint newKey1 = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path(directory, 0));
        uint? oldKey2 = SkinPackKeys.FindLinkKey(sourceBin);
        uint? newKey2 = SkinPackKeys.FindLinkKey(baseBin);
        if (oldKey2 is null || newKey2 is null) throw new InvalidDataException("皮肤定义没有可用特效 link 键");
        byte[] patched = SkinPackKeys.SwapKeys(sourceBin, oldKey1, newKey1, oldKey2.Value, newKey2.Value, out int hits1, out _);
        if (hits1 == 0) throw new InvalidDataException("皮肤定义入口键不匹配");
        byte[] info = Encoding.UTF8.GetBytes("{\"Name\":\"Local shell patch\",\"Author\":\"local\",\"Version\":\"1.0\"}");
        var entries = new List<(string Name, byte[] Data)>
        {
            ("META/info.json", info),
            ($"raw/data/characters/{directory}/skins/skin0.bin", patched)
        };
        return PlskinV2PackageStore.BuildZip(entries);
    }
}
