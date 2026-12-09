using LOL_GameAssistant.Domain.Skins;

namespace LOL_GameAssistant.Application.Skins;

/// <summary>
/// 外服换肤引擎。与内存换肤共用 <see cref="ISkinCoreService"/> 内核，但强制走内核中继，
/// 独立保存开关、目录与注入方式，便于外服（Vanguard）环境下单独启停。
/// </summary>
public interface IForeignSkinService
{
    event Action? Changed;

    bool Enabled { get; }

    bool Available { get; }

    ForeignSkinAvailability Availability { get; }

    /// <summary>当前解析到的外服游戏目录（未检测到为空）。</summary>
    string GamePath { get; }

    ForeignSkinTarget Target { get; }

    /// <summary>当前选择的注入通道。</summary>
    SkinInjectionChannel Channel { get; }

    /// <summary>Vanguard（vgc/vgk）是否运行中；为真时用户态注入必然被拒。</summary>
    bool VanguardActive { get; }

    /// <summary>面向界面的最近一次状态描述。</summary>
    string Status { get; }

    /// <summary>写入并校验手动指定的安装目录或 Game 目录。</summary>
    bool SetGamePath(string path);

    void SetChannel(SkinInjectionChannel channel);

    Task SetEnabledAsync(bool enabled, CancellationToken token = default);

    Task<SkinCoreReply> GetCatalogAsync(CancellationToken token = default);

    Task<SkinCoreReply> ApplyAsync(string session, string entryId, CancellationToken token = default);

    Task<SkinCoreReply> RestoreAsync(string session, CancellationToken token = default);

    void InvalidateSession();
}
