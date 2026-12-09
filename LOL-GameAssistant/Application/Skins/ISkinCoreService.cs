using LOL_GameAssistant.Domain.Skins;

namespace LOL_GameAssistant.Application.Skins;

public interface ISkinCoreService
{
    bool Enabled { get; }

    void SetEnabled(bool enabled);

    void InvalidateSession();

    Task SuspendAsync(CancellationToken cancellationToken = default) { SetEnabled(false); return Task.CompletedTask; }

    Task<SkinCoreReply> GetCatalogAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 探询内核中继驱动状态。仅在切换到 <c>SkinCoreMode.KernelRelay</c> 时有意义；
    /// 内核不支持或驱动未签名安装时抛出对应错误码，调用方据此回退用户态后端。
    /// </summary>
    Task<SkinCoreReply> GetDriverStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<SkinCoreReply>(new SkinCoreException("driver_status_not_supported"));

    Task<SkinCoreReply> ApplyAsync(string session, string entryId, CancellationToken cancellationToken = default);

    Task<SkinCoreReply> RestoreAsync(string session, CancellationToken cancellationToken = default);

    Task<SkinCoreReply> StopAsync(string session, CancellationToken cancellationToken = default);

    Task<SkinCoreReply> GetRankBorderAsync(CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("rank_border_not_supported"));

    Task<SkinCoreReply> ApplyRankBorderForLoadingAsync(string profile, string id, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("rank_border_not_supported"));

    Task<SkinCoreReply> ApplyRankBorderAsync(string session, string profile, string id, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("rank_border_not_supported"));

    Task<SkinCoreReply> RestoreRankBorderAsync(string session, string profile, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("rank_border_not_supported"));

    Task<SkinCoreReply> GetObjectCatalogAsync(CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("objects_not_supported"));

    Task<SkinCoreReply> ApplyObjectsAsync(string session, int minionIndex, int wardSkin, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("objects_not_supported"));

    Task<SkinCoreReply> RestoreObjectsAsync(string session, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("objects_not_supported"));

    Task<SkinCoreReply> GetCameraAsync(CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("camera_not_supported"));

    Task<SkinCoreReply> BeginCameraAsync(CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("camera_not_supported"));

    Task<SkinCoreReply> EndCameraAsync(string session, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("camera_not_supported"));

    Task<SkinCoreReply> SetCameraAsync(string session, float distance, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("camera_not_supported"));

    Task<SkinCoreReply> RestoreCameraAsync(string session, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("camera_not_supported"));

    Task<SkinCoreReply> MoveCameraAsync(string session, float distance, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("camera_view_not_supported"));

    Task<SkinCoreReply> GetVisibilityAsync(CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("range_not_supported"));

    Task<SkinCoreReply> SetVisionFallbackAsync(bool enabled, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("range_not_supported"));

    Task<SkinCoreReply> SetTowerRangeAsync(bool enabled, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("range_not_supported"));

    Task<SkinCoreReply> SetAttackRangeAsync(bool enabled, CancellationToken token = default) => Task.FromException<SkinCoreReply>(new SkinCoreException("range_not_supported"));
}

public interface ISkinCoreTransport
{
    Task<SkinCoreReply> InvokeAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

public interface ISkinCoreModeSelector
{
    SkinCoreMode Mode { get; }

    void SetMode(SkinCoreMode mode);
}