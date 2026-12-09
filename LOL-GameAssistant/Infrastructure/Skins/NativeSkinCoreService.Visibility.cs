using LOL_GameAssistant.Domain.Skins;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// Optional code-branch fallbacks for camera range and native combat-range overlays.
/// These are separate from the camera data path: enabling a fallback patches a single
/// conditional branch and can be reverted without touching the camera config fields.
/// </summary>
public sealed partial class NativeSkinCoreService
{
    private const string VisibilitySession = "0000000000000000";

    public Task<SkinCoreReply> GetVisibilityAsync(CancellationToken token = default) =>
        RunAsync(async (_, ct) =>
        {
            var state = await transport.InvokeAsync(["visibility-status"], ct).ConfigureAwait(false);
            return ValidateVisibility(state);
        }, token);

    public Task<SkinCoreReply> SetVisionFallbackAsync(bool enabled, CancellationToken token = default) =>
        SetVisibilityAsync("vision-fallback", enabled, token);

    public Task<SkinCoreReply> SetTowerRangeAsync(bool enabled, CancellationToken token = default) =>
        SetVisibilityAsync("tower-range", enabled, token);

    public Task<SkinCoreReply> SetAttackRangeAsync(bool enabled, CancellationToken token = default) =>
        SetVisibilityAsync("attack-range", enabled, token);

    private Task<SkinCoreReply> SetVisibilityAsync(string command, bool enabled, CancellationToken token) =>
        RunAsync(async (_, ct) =>
        {
            var result = await transport.InvokeAsync([command, VisibilitySession, enabled ? "1" : "0"], ct).ConfigureAwait(false);
            if (!result.Ok) throw new SkinCoreException(string.IsNullOrEmpty(result.Error) ? "range_patch_failed" : result.Error);
            if (!result.StateVerified) throw new SkinCoreException("range_patch_not_verified", true);
            return result;
        }, token);

    private static SkinCoreReply ValidateVisibility(SkinCoreReply state)
    {
        if (!state.Ok) throw new SkinCoreException(string.IsNullOrEmpty(state.Error) ? "visibility_status_failed" : state.Error);
        return state;
    }
}
