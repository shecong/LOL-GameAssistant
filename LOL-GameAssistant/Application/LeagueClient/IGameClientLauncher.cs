using LOL_GameAssistant.Domain.LeagueClient;

namespace LOL_GameAssistant.Application.LeagueClient;

/// <summary>启动本地 LOL 客户端的应用端口。</summary>
public interface IGameClientLauncher
{
    /// <summary>仅探测本机安装根目录，不启动客户端。没有可靠结果时返回空。</summary>
    string? DetectInstallDirectory() => null;

    /// <summary>启动当前服务或组件的运行流程。</summary>
    GameClientLaunchResult Start(string? configuredDirectory);

    /// <summary>启动客户端并等待 LCU；启动器仍在登录或更新时返回等待状态。</summary>
    Task<GameClientLaunchResult> StartAndVerifyAsync(
        string? configuredDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>将旧版保存的 exe 路径规范为设置页可保存的安装目录。</summary>
    string NormalizeConfiguredDirectory(string? configuredDirectory);
}
