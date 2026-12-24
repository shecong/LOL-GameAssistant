using LOL_GameAssistant.Application.ClientFeatures;

namespace LOL_GameAssistant.Application.Skins;

/// <summary>外服选人目录：当前选人阶段的英雄与客户端自带皮肤。</summary>
public sealed record ForeignSkinCatalog(int ChampionId, string ChampionKey, string ChampionName,
    IReadOnlyList<ForeignSkinCatalogEntry> Entries);

public sealed record ForeignSkinCatalogEntry(int SkinId, int SkinNumber, string Name, bool IsBase,
    bool IsChroma = false, int ParentSkinId = 0, bool Owned = false);

/// <summary>区分外服开关和仍需还原的文件，关闭开关不能丢失恢复状态。</summary>
internal interface IForeignSkinState
{
    bool NeedsRestore { get; }
    bool RecoveryPending { get; }
    bool CanConfirmRepair { get; }
    Task<ClientFeatureResult> ConfirmRepairAsync(CancellationToken token);
    bool IsCurrent(ForeignSkinCatalog catalog);
}

/// <summary>
/// 外服换肤：与国服共用落盘 WAD 补丁引擎，只把游戏目录换成外服安装。
/// 不再走内存内核或内核中继，因此也不需要注入通道。
/// </summary>
public interface IForeignSkinService
{
    event Action? Changed;

    /// <summary>已保存的模式是外服换肤且开关打开。</summary>
    bool Enabled { get; }

    bool Available { get; }

    ForeignSkinAvailability Availability { get; }

    string GamePath { get; }

    ForeignSkinTarget Target { get; }

    string Status { get; }

    string? LastError { get; }

    bool SetGamePath(string path);

    Task SetEnabledAsync(bool enabled, CancellationToken token = default);

    /// <summary>读取当前选人阶段的英雄与客户端自带皮肤；不在选人阶段返回 null。</summary>
    Task<ForeignSkinCatalog?> ReadCatalogAsync(CancellationToken token = default);

    Task<ClientFeatureResult> ApplyAsync(int championId, int skinId, int chromaId,
        CancellationToken token = default, bool allowWhileRunning = false);

    ClientFeatureResult Restore(string reason);
}
