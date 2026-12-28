namespace LOL_GameAssistant.Application.Skins;

/// <summary>游戏外换肤的客户端/资源环境状态（只读探测结果）。</summary>
public enum FileSkinClientState
{
    MissingGame,
    Incomplete,
    VersionMismatch,
    ToolsMismatch,
    Complete
}

/// <summary>游戏外换肤可用的资源来源。LocalPatch 表示本机已验证/生成的本地包。</summary>
public enum FileSkinResourceSource
{
    LocalPatch,
    CompactV2,
    OnlineFantome,
    LegacyV1
}

public enum FileSkinModePreference
{
    Auto,
    LocalPatchFirst,
    OnlineFirst,
    LegacyFirst
}

/// <summary>一次环境探测的不可变快照，用于生成模式计划与 UI 状态展示。</summary>
public sealed record FileSkinEnvironmentSnapshot(
    string GameDirectory,
    bool GameFound,
    bool ExeFound,
    string ExeVersion,
    string ExpectedPatch,
    bool VersionMatches,
    FileSkinClientState State,
    int RequiredChampions,
    int PresentChampions,
    IReadOnlyList<string> MissingChampions,
    bool ToolsAvailable,
    bool HashesAvailable,
    bool VerifiedPacksActive,
    bool CompactV2Available,
    bool SkinLibraryAvailable,
    bool LegacyPackageAvailable,
    bool OnlineSourceAvailable,
    bool GameRunning,
    long FreeDiskBytes,
    string ResourceVersion)
{
    public string StateText => State switch
    {
        FileSkinClientState.Complete => "客户端完整且版本匹配",
        FileSkinClientState.MissingGame => "未找到游戏目录",
        FileSkinClientState.VersionMismatch => $"游戏版本 {ExeVersion} 与资源版本 {ExpectedPatch} 不一致",
        FileSkinClientState.ToolsMismatch => "换肤工具或哈希文件不完整",
        FileSkinClientState.Incomplete => $"客户端不完整（缺少 {MissingChampions.Count} 个英雄 WAD）",
        _ => "环境未知"
    };
}

public sealed record FileSkinModePlan(
    FileSkinClientState State,
    FileSkinModePreference Preference,
    IReadOnlyList<FileSkinResourceSource> Sources,
    string Summary);

/// <summary>按需包来源：返回已校验或待 CslolSkinService 统一校验的 .fantome / 本地包路径。</summary>
public interface IFileSkinPackageProvider
{
    string Id { get; }
    FileSkinResourceSource Source { get; }
    /// <summary>返回的产物是否必须与 manifest 条目的 size/sha256 完全一致；本机薄补丁为 false。</summary>
    bool IsManifestArtifact => true;
    Task<string?> TryResolveAsync(CslolSkinEntry entry, string? gamePath = null, CancellationToken cancellationToken = default);
}

/// <summary>一次包来源尝试（用于客户端加载链路展示与调试）。</summary>
public sealed record FileSkinLoadAttempt(string ProviderId, string Label, bool Ok, string Detail);

/// <summary>加载链路中的一个步骤卡片。</summary>
public sealed record FileSkinLoadStep(string Title, string Value, string Detail = "", bool Ok = true);

/// <summary>最近一次实际换肤加载轨迹（不是计划，而是真正采用/尝试过的路径）。</summary>
public sealed record FileSkinLoadReport(
    string Route,
    IReadOnlyList<FileSkinLoadStep> Steps,
    string Summary,
    string DebugDetail,
    DateTime At,
    long Sequence);
