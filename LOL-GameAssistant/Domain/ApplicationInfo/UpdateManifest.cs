namespace LOL_GameAssistant.Domain.ApplicationInfo;

public record UpdateAsset(string Package, long Size, string Sha256);

public sealed record FrameworkUpdateAsset(string Package, long Size, string Sha256, string MinDesktopRuntime)
    : UpdateAsset(Package, Size, Sha256);

public sealed record OcrUpdateAsset(string Package, long Size, string Sha256, string Version)
    : UpdateAsset(Package, Size, Sha256);

/// <summary>顶层始终是旧客户端可直接安装的完整包。可选更新包仅省略能独立校验的 OCR 资源。</summary>
public sealed record UpdateManifest(int SchemaVersion, string Version, string Runtime,
    string Package, long Size, string Sha256, string EntryExecutable) : UpdateAsset(Package, Size, Sha256)
{
    public UpdateAsset? PortableUpdate { get; init; }
    public FrameworkUpdateAsset? FrameworkDependent { get; init; }
    public OcrUpdateAsset? Ocr { get; init; }
}

public sealed record UpdateDownloadProgress(long Downloaded, long Total, string Stage)
{
    public int Percent => Total <= 0 ? 0 : (int)Math.Min(100, Downloaded * 100 / Total);
}

public sealed record PreparedUpdate(string Directory, string JobPath, string Token, string Version);
