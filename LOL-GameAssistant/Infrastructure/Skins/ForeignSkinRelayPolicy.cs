namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 内核中继不可用时的回退判定。
/// 驱动未签名/未安装、设备打不开、宿主缺失或超时都只说明「中继这条通道不可用」，
/// 不代表用户态后端也不能用，因此统一回退到经典后端而不是让整个外服模块失败。
/// </summary>
internal static class ForeignSkinRelayPolicy
{
    private static readonly HashSet<string> FallbackCodes = new(StringComparer.Ordinal)
    {
        "kernel_driver_unavailable",
        "driver_status_not_supported",
        "hybrid_files_missing",
        "core_files_missing",
        "host_start_failed",
        "host_response_timeout",
        "invalid_bridge_reply",
        "bridge_version_mismatch",
        "invalid_kernel_reply"
    };

    internal static bool ShouldFallBack(string? errorCode) =>
        !string.IsNullOrEmpty(errorCode) && FallbackCodes.Contains(errorCode);
}
