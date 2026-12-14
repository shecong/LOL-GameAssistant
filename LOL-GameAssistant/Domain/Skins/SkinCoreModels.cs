namespace LOL_GameAssistant.Domain.Skins;

public enum SkinCoreMode
{ Classic, KernelRelay }

public enum SkinEngineMode
{
    Memory = 0,
    File = 1,
    /// <summary>落盘 WAD 补丁：把客户端自带的皮肤定义重键成基础皮肤，游戏退出后还原。</summary>
    Patch = 2,
    None = 3,
    Foreign = 4
}

/// <summary>外服换肤把 DLL 送进游戏的通道。</summary>
public enum SkinInjectionChannel
{
    /// <summary>SetWindowsHookEx 窗口钩子（无需驱动，Vanguard 环境会被拒）。</summary>
    Classic = 0,
    /// <summary>内核中继驱动装载后由驱动持有通道（需已签名驱动）。</summary>
    KernelRelay = 1,
    /// <summary>KernelCallbackTable 劫持（需已签名驱动 + KctLoader.dll）。</summary>
    KernelCallbackTable = 2
}

public enum SkinPickerCategory
{ Hero, Ward, Minion }

public sealed record RankBorderEntry
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed record SkinEntry
{
    public string EntryId { get; init; } = "";
    public int Index { get; init; }
    public int Gear { get; init; } = -1;
    public int SkinNum { get; init; }
    public string Name { get; init; } = "";
    public string Model { get; init; } = "";
    public string? GearName { get; init; }
}

public sealed record SkinCoreReply
{
    public SkinCoreProfileResolution? ProfileResolution { get; init; }
    public int BridgeProtocol { get; init; }
    public bool RankBorderSupported { get; init; }
    public bool RankBorderLoadingReady { get; init; }
    public int RankBorderDisplayCount { get; init; }
    public bool? RankBorderDisplayVerified { get; init; }
    public string RankBorderDisplayState { get; init; } = "";
    public string RankBorderBaselineId { get; init; } = "";
    public bool RankBorderBaselineAvailable { get; init; }
    public string RankBorderProfile { get; init; } = "";
    public string RankBorderId { get; init; } = "";
    public IReadOnlyList<RankBorderEntry> RankBorderEntries { get; init; } = [];
    public bool? RankBorderRestoreVerified { get; init; }
    public string Backend { get; init; } = "";
    public float CameraDistance { get; init; }
    public float CameraDefaultViewDistance { get; init; }
    public float? CameraViewDistance { get; init; }
    public float? CameraViewTarget { get; init; }
    public string CameraViewId { get; init; } = "";
    public string CameraId { get; init; } = "";
    public bool? CameraRestoreVerified { get; init; }
    public bool? VisionFallback { get; init; }
    public bool? TowerRange { get; init; }
    public bool? AttackRange { get; init; }
    public string VisionTarget { get; init; } = "";
    public string TowerTarget { get; init; } = "";
    public string AttackTarget { get; init; } = "";
    public int LaneCount { get; init; }
    public int OwnWardCount { get; init; }
    public int BaselineMinionSkin { get; init; } = -1;
    public int BaselineWardSkin { get; init; } = -1;
    public int ObjectTargetCount { get; init; }
    public int ObjectChangedCount { get; init; }
    public IReadOnlyList<SkinEntry> WardEntries { get; init; } = [];
    public bool Ok { get; init; }
    public bool Independent { get; init; }
    public bool OriginalRequired { get; init; } = true;
    public bool Invoked { get; init; }
    public bool StateVerified { get; init; }
    public bool? TransportHookReleased { get; init; }
    public bool? ModulePinned { get; init; }
    public int Pid { get; init; }
    public bool? GameRunning { get; init; }
    public bool? ModuleLoaded { get; init; }
    public bool? ModuleUnloadVerified { get; init; }
    public bool? HeroRestoreVerified { get; init; }
    public bool? ObjectRestoreVerified { get; init; }
    public string Error { get; init; } = "";
    public string Stage { get; init; } = "";
    public int? Win32 { get; init; }
    public int? Phase { get; init; }
    public uint ThreadId { get; init; }
    public string HostArchitecture { get; init; } = "";
    public bool? HookTraceAvailable { get; init; }
    public SkinCoreWindowDiscovery? WindowDiscovery { get; init; }
    public string MessageRoute { get; init; } = "";
    public int? HookCallbacks { get; init; }
    public int? HookMessages { get; init; }
    public string HookStage { get; init; } = "";
    public int? HookWin32 { get; init; }
    // 目标进程拒绝注入（Vanguard/ACE 内核拦截），宿主经一次远端预留探测确认。
    public bool? TargetProtected { get; init; }
    public long? ElapsedMs { get; init; }
    public string Session { get; init; } = "";
    public string RequestId { get; init; } = "";
    public string ReferenceSha256 { get; init; } = "";
    public string Model { get; init; } = "";
    public string ActiveModel { get; init; } = "";
    public int Skin { get; init; }
    public int? ActiveSkin { get; init; }
    public int Gear { get; init; } = -1;
    public IReadOnlyList<SkinEntry> Entries { get; init; } = [];
}

public sealed record SkinCoreFailureDetails
{
    public SkinCoreProfileResolution? ProfileResolution { get; init; }
    public string MessageRoute { get; init; } = "";
    public SkinCoreWindowDiscovery? WindowDiscovery { get; init; }
    public SkinCoreTargetProbe? TargetProbe { get; init; }
    public bool? HookTraceAvailable { get; init; }
    public int? HookCallbacks { get; init; }
    public int? HookMessages { get; init; }
    public string HookStage { get; init; } = "";
    public int? HookWin32 { get; init; }
    public bool? TargetProtected { get; init; }
    public string Stage { get; init; } = "";
    public int? Win32 { get; init; }
    public string RequestId { get; init; } = "";
    public int? Phase { get; init; }
    public int Pid { get; init; }
    public uint ThreadId { get; init; }
    public string HostArchitecture { get; init; } = "";
    public long? NativeElapsedMs { get; init; }
    public long ElapsedMs { get; init; }
    public string Command { get; init; } = "";
    public string Backend { get; init; } = "";
    public string HostPath { get; init; } = "";
    public int? HostPid { get; init; }
    public bool? HostStdoutCompleted { get; init; }
    public bool? HostStderrCompleted { get; init; }
    public int? ExitCode { get; init; }
    public string ProcessArchitecture { get; init; } = "";
    public string OsArchitecture { get; init; } = "";
    public string OsDescription { get; init; } = "";
}

public sealed record SkinCoreProfileResolution
{
    public string Mode { get; init; } = "";
    public string RulesSha256 { get; init; } = "";
    public bool Ready { get; init; }
    public bool CacheHit { get; init; }
    public uint Timestamp { get; init; }
    public uint ImageSize { get; init; }
    public long ElapsedMs { get; init; }
    public string Stage { get; init; } = "";
}

public sealed record SkinCoreWindowDiscovery
{
    public string State { get; init; } = "";
    public int ProcessCount { get; init; }
    public int QueryErrors { get; init; }
    public int Win32 { get; init; }
    public int CandidateCount { get; init; }
    public string SelectedTitle { get; init; } = "";
    public string SelectedClass { get; init; } = "";
    public IReadOnlyList<SkinCoreObservedWindow> Windows { get; init; } = [];
}

public sealed record SkinCoreObservedWindow
{
    public bool? Visible { get; init; }
    public bool? HasOwner { get; init; }
    public int? ClientWidth { get; init; }
    public int? ClientHeight { get; init; }
    public int? RectWin32 { get; init; }
    public string Reason { get; init; } = "";
    public int Pid { get; init; }
    public uint ThreadId { get; init; }
    public bool Eligible { get; init; }
    public string Title { get; init; } = "";
    public string ClassName { get; init; } = "";
}

/// <summary>Read-only observation after host cleanup; missing evidence stays unknown.</summary>
public sealed record SkinCoreTargetProbe
{
    public bool? TargetRunning { get; init; }
    public string TargetArchitecture { get; init; } = "";
    public bool? AssistantElevated { get; init; }
    public bool? TargetElevated { get; init; }
    public bool? WindowHung { get; init; }
    public bool? CoreModuleLoadedAfterCleanup { get; init; }
    public string[] Errors { get; init; } = [];
    public string Assessment { get; init; } = "";
}

public sealed class SkinCoreException(string code, bool outcomeUnknown = false,
    SkinCoreFailureDetails? details = null) : Exception(code)
{
    public string Code { get; } = code;
    public bool OutcomeUnknown { get; } = outcomeUnknown;
    public SkinCoreFailureDetails? Details { get; internal set; } = details;
}
