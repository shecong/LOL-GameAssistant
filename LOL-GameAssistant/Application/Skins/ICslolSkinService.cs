namespace LOL_GameAssistant.Application.Skins;

/// <summary>
/// 文件层换肤引擎（CSLOL 路线）。与 ISkinCoreService 的内存层并列，互斥使用。
/// </summary>
public interface ICslolSkinService
{
    /// <summary>mod-tools.exe / cslol-dll.dll / hashes / 皮肤包 是否齐备。</summary>
    bool IsAvailable { get; }

    /// <summary>runoverlay 常驻进程是否在跑。</summary>
    bool IsRunning { get; }

    /// <summary>已加载的皮肤目录（来自 manifest，不读加密包）。</summary>
    IReadOnlyList<CslolSkinEntry> Catalog { get; }

    string CatalogPatch => "";

    /// <summary>最近一次环境检测结果与模式计划（仅游戏外换肤实现提供）。</summary>
    FileSkinEnvironmentSnapshot? LastEnvironment => null;
    FileSkinModePlan? ModePlan => null;
    /// <summary>最近一次实际加载轨迹（来源、缓存复用、槽位、失败尝试）。</summary>
    FileSkinLoadReport? LastLoadReport => null;
    /// <summary>最近一次应用结果，用于展示失败阶段与调试详情。</summary>
    CslolApplyResult? LastApplyResult => null;
    Task<FileSkinEnvironmentSnapshot?> RefreshEnvironmentAsync(string gamePath, CancellationToken cancellationToken = default) =>
        Task.FromResult<FileSkinEnvironmentSnapshot?>(null);

    /// <summary>进度文案（"正在导入皮肤资源..."）。</summary>
    event Action<string>? StatusChanged;

    Task<IReadOnlyList<CslolSkinEntry>> LoadCatalogAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// import → mkoverlay → runoverlay。游戏进程必须在启动前调用。
    /// </summary>
    Task<CslolApplyResult> ApplyAsync(
        string gamePath,
        IReadOnlyList<CslolSkinEntry> entries,
        bool ignoreConflict = false,
        CancellationToken cancellationToken = default);

    /// <summary>按手动确认的客户端皮肤槽构建单英雄完整覆盖层。</summary>
    Task<CslolApplyResult> ApplyForSlotAsync(string gamePath, CslolSkinEntry target, int sourceSlot,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new CslolApplyResult { Stage = "slot", Message = "当前文件换肤服务不支持指定覆盖位置" });

    /// <summary>选人页自动意图；由应用服务协调，避免覆盖显式指定的槽位。</summary>
    Task<CslolApplyResult> ApplyFromIntentAsync(string gamePath, CslolSkinEntry target,
        CancellationToken cancellationToken = default, int sourceSlot = 0) => sourceSlot == 0
        ? ApplyAsync(gamePath, [target], cancellationToken: cancellationToken)
        : ApplyForSlotAsync(gamePath, target, sourceSlot, cancellationToken);

    /// <summary>撤销自动意图启动的覆盖层，不停止手动应用。</summary>
    Task ReleaseIntentOverlayAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>停止 runoverlay 并清理 mod-tools 进程。</summary>
    Task<CslolApplyResult> StopAsync();

    /// <summary>覆盖层缓存占用（条目数、字节数、目录）。</summary>
    (int Count, long Bytes, string Path) GetOverlayCacheInfo() => (0, 0, "");

    /// <summary>清理覆盖层缓存；下一次应用会重新生成。</summary>
    void ClearOverlayCache() { }

    /// <summary>选人阶段后台预热：提前把覆盖层生成好，点击时只需启动注入。</summary>
    Task<bool> PrewarmAsync(string gamePath, IReadOnlyList<CslolSkinEntry> entries, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    /// <summary>
    /// 按英雄基座换肤：首次为该英雄建一份完整覆盖层，之后换皮肤只追加改动的 chunk。
    /// 返回 null 表示当前实现不走这条路径，调用方按 <see cref="ApplyAsync"/> 处理。
    /// </summary>
    Task<CslolApplyResult?> ApplyChampionBaseAsync(string gamePath, CslolSkinEntry entry, CancellationToken cancellationToken = default) =>
        Task.FromResult<CslolApplyResult?>(null);

    /// <summary>选人阶段预热：只把基座建好，不启动注入进程。返回 null 表示实现不支持。</summary>
    Task<CslolApplyResult?> EnsureBaseAsync(string gamePath, CslolSkinEntry entry, CancellationToken cancellationToken = default) =>
        Task.FromResult<CslolApplyResult?>(null);
}

/// <summary>一条皮肤（对应加密包里的一个 fantome）。</summary>
public sealed record CslolSkinEntry
{
    public string ChampionKey { get; init; } = "";
    public int ChampionId { get; init; }
    public string SkinName { get; init; } = "";
    public int SkinId { get; init; }
    public int SkinNum { get; init; }
    public string? ChromaId { get; init; }
    public string? ChromaName { get; init; }
    public string FileName { get; init; } = "";
    public long Size { get; init; }
    public string Sha256 { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public int? LocalDefinitionSlot
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ChromaId)) return SkinNum is >= 0 and < 1000 ? SkinNum : null;
            int championId = ChampionId > 0 ? ChampionId : SkinId / 1000;
            return championId > 0 && int.TryParse(ChromaId, out int chroma) && chroma / 1000 == championId && chroma % 1000 > 0
                ? chroma % 1000 : null;
        }
    }

    public bool CanApplyForSlot(int sourceSlot) =>
        sourceSlot is > 0 and < 1000 && LocalDefinitionSlot is int targetSlot && targetSlot != sourceSlot;

    /// <summary>显示名：有炫彩时带炫彩名。</summary>
    public string DisplayName => ChromaId is null ? SkinName : $"{SkinName} {ChromaName}";

    /// <summary>同一英雄只能注入一个，用这个做冲突判定。</summary>
    public string ConflictKey => ChampionKey;
}

public sealed record CslolApplyResult
{
    public SlotResourceReview? ResourceReview { get; init; }
    public bool Ok { get; init; }
    public string Stage { get; init; } = "";
    public string Message { get; init; } = "";
    public int ImportedMods { get; init; }
    public string OverlayPath { get; init; } = "";
    public int? RunoverlayPid { get; init; }
}

/// <summary>Differences in the champion WAD, not proof of an in-game effect.</summary>
public sealed record SlotResourceReview(int Slot, bool? DefinitionChanged, bool? AnimationChanged,
    int OtherChanged, int Unconfirmed, int Removed)
{
    public string? EffectNote { get; init; }
    public string Summary => EffectNote == null ? Changes : $"{Changes}；{EffectNote}";
    private string Changes => DefinitionChanged switch
    {
        null => "无法核对主定义，特效未验证",
        false => "主定义未变化，未确认覆盖生效",
        _ when Removed > 0 => $"覆盖层缺少 {Removed} 项原始资源，特效未验证",
        _ when Unconfirmed > 0 || AnimationChanged is null => "资源差异未完全核实，特效未验证",
        _ when AnimationChanged == false && OtherChanged == 0 => "仅主定义变化，动画未单独替换，特效可能不完整",
        _ => $"主定义已变化，动画{(AnimationChanged.Value ? "已变化" : "未单独替换")}，其他变化 {OtherChanged} 项，特效待实测"
    };
}
