namespace LOL_GameAssistant.Application.ClientFeatures;

/// <summary>
/// Sona 类增强功能的外置实现端口。
/// 所有操作仅面向用户本机已经登录的 LCU；界面层不接触端点、认证或 JSON 结构。
/// </summary>
public interface IClientFeatureService
{
    Task<ClientFeatureResult> HonorEligibleAllyAsync(string strategy, CancellationToken token = default) =>
        strategy == "manual" ? Task.FromResult(ClientFeatureResult.Success("保留手动荣誉投票")) : HonorRandomEligibleAllyAsync(token);

    Task<ClientReplayState> GetReplayStateAsync(long gameId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ClientReplayState(gameId, ReplayAvailability.Unknown, null, "当前服务未提供回放状态"));

    Task<string?> GetReplayDirectoryAsync(CancellationToken token = default) => Task.FromResult<string?>(null);

    Task RescanLocalReplaysAsync(CancellationToken token = default) => Task.CompletedTask;

    Task<ClientFeatureResult> ClaimRewardAsync(string grantId, IReadOnlyList<string> selections, CancellationToken cancellationToken = default) =>
        Task.FromResult(ClientFeatureResult.Failure("当前服务未提供奖励选择"));

    Task<ClientBackupPreview> PreviewBackupAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ClientBackupPreview(name, false, false, [], "当前服务未提供备份预览"));

    Task<ClientFeatureResult> RestoreBackupSelectionAsync(string name, bool gameSettings, bool inputSettings, CancellationToken cancellationToken = default) =>
        RestoreGameSettingsBackupAsync(name, cancellationToken);

    /// <summary>向客户端提交拒绝当前匹配确认的请求。</summary>
    Task<ClientFeatureResult> DeclineReadyCheckAsync(CancellationToken cancellationToken = default);

    /// <summary>向客户端提交退出当前选人阶段的请求。</summary>
    Task<ClientFeatureResult> DodgeChampionSelectAsync(CancellationToken cancellationToken = default);

    /// <summary>请求交换指定的大乱斗备选英雄。</summary>
    Task<ClientFeatureResult> SwapAramBenchAsync(int championId, CancellationToken cancellationToken = default);

    /// <summary>根据指定队列创建快捷大厅。</summary>
    Task<ClientFeatureResult> CreateQuickLobbyAsync(int queueId, CancellationToken cancellationToken = default);

    /// <summary>请求从当前流程返回大厅。</summary>
    Task<ClientFeatureResult> ReturnToLobbyAsync(bool startMatchmaking, CancellationToken cancellationToken = default);

    /// <summary>从可点赞队友中选择目标并提交点赞。</summary>
    Task<ClientFeatureResult> HonorRandomEligibleAllyAsync(CancellationToken cancellationToken = default);

    /// <summary>请求下载指定对局录像。</summary>
    Task<ClientFeatureResult> DownloadReplayAsync(long gameId, CancellationToken cancellationToken = default);

    /// <summary>请求观看指定对局录像。</summary>
    Task<ClientFeatureResult> WatchReplayAsync(long gameId, CancellationToken cancellationToken = default);

    /// <summary>读取待领取奖励列表。</summary>
    Task<IReadOnlyList<ClientRewardGrant>> GetPendingRewardsAsync(CancellationToken cancellationToken = default);

    async Task<ClientRewardScan> ScanRewardsAsync(CancellationToken cancellationToken = default) =>
        new(await GetPendingRewardsAsync(cancellationToken), []);

    Task<PoroShopSnapshot> GetPoroShopAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new PoroShopSnapshot("", 0, 0, [], "当前服务未提供魄罗商店"));

    Task<PoroShopBatchResult> ExchangePoroShopItemsAsync(PoroShopSnapshot preview, IReadOnlyList<PoroShopSelection> selections,
        CancellationToken cancellationToken = default) => Task.FromResult(new PoroShopBatchResult([], "当前服务未提供魄罗商店兑换"));

    /// <summary>逐项领取当前可领取的奖励。</summary>
    Task<ClientFeatureResult> ClaimAllPendingRewardsAsync(CancellationToken cancellationToken = default);

    /// <summary>列出当前账号已有的游戏设置备份。</summary>
    Task<IReadOnlyList<ClientSettingsBackup>> ListGameSettingsBackupsAsync(CancellationToken cancellationToken = default);

    /// <summary>按指定名称保存当前游戏设置备份。</summary>
    Task<ClientFeatureResult> SaveGameSettingsBackupAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>从所选备份恢复游戏设置。</summary>
    Task<ClientFeatureResult> RestoreGameSettingsBackupAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>删除指定的游戏设置备份。</summary>
    Task<ClientFeatureResult> DeleteGameSettingsBackupAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>读取好友在线及游戏活动信息。</summary>
    Task<IReadOnlyList<FriendActivity>> GetFriendActivitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>更新客户端聊天的在线状态。</summary>
    Task<ClientFeatureResult> UpdateChatPresenceAsync(string availability, string statusMessage, CancellationToken cancellationToken = default);

    Task<ClientProfileAppearance> GetCurrentProfileAppearanceAsync(CancellationToken cancellationToken = default);

    /// <summary>读取当前账号客户端库存中的皮肤条目，供可视化背景选择器使用。</summary>
    Task<IReadOnlyList<ClientSkinChoice>> GetProfileBackgroundChoicesAsync(CancellationToken cancellationToken = default);

    /// <summary>从本机客户端的英雄库存读取皮肤名称与缩略图，用于设置页的可视化预览。</summary>
    Task<ClientSkinPreview?> GetProfileSkinPreviewAsync(long skinId, CancellationToken cancellationToken = default);

    /// <summary>更新当前召唤师的生涯背景。</summary>
    Task<ClientFeatureResult> UpdateProfileBackgroundAsync(long skinId, CancellationToken cancellationToken = default);

    /// <summary>更新当前召唤师头像。</summary>
    Task<ClientFeatureResult> SetProfileIconAsync(int profileIconId, CancellationToken cancellationToken = default);

    /// <summary>清除当前生涯展示的挑战徽章。</summary>
    Task<ClientFeatureResult> ClearChallengeBadgesAsync(CancellationToken cancellationToken = default);
}

/// <summary>客户端功能操作的成功状态及说明。</summary>
public sealed record ClientFeatureResult(bool Succeeded, string Message)
{
    public LOL_GameAssistant.Application.LeagueClient.LcuFailure? FailureKind { get; init; }
    public System.Net.HttpStatusCode? StatusCode { get; init; }
    /// <summary>构建成功结果，向调用方返回操作状态。</summary>
    public static ClientFeatureResult Success(string message) => new(true, message);
    /// <summary>构建失败结果，向调用方保留可展示的原因。</summary>
    public static ClientFeatureResult Failure(string message) => new(false, message);
}

/// <summary>待领取奖励的业务展示信息。</summary>
public sealed record ClientRewardGrant(
    string GrantId,
    string Title,
    int AvailableChoices,
    IReadOnlyList<string> RewardIds)
{
    public IReadOnlyList<ClientRewardChoice> Choices { get; init; } = [];
    public int MinimumSelections { get; init; } = 1;
    public string Source { get; init; } = "待选奖励";
    public string Description { get; init; } = "";
    public bool RequiresSelection { get; init; } = true;
}

public sealed record ClientRewardSourceStatus(string Source, string Message)
{
    public string? OfficialUrl { get; init; }
}
public sealed record ClientRewardScan(IReadOnlyList<ClientRewardGrant> Rewards, IReadOnlyList<ClientRewardSourceStatus> Sources);

internal sealed class PoroShopClientRequiredException() : InvalidOperationException("当前登录方式不支持在助手内批量兑换");

public enum PoroShopCurrency
{ Silver, Gold }

public sealed record PoroShopItem(string Id, string Name, string Description, long UnitPrice, PoroShopCurrency Currency,
    int Remaining, bool CanExchange, string Availability);
public sealed record PoroShopSnapshot(string AccountKey, long Silver, long Gold, IReadOnlyList<PoroShopItem> Items, string Message);
public sealed record PoroShopSelection(string ItemId, int Quantity);

public enum PoroShopExchangeState
{ Succeeded, Rejected, Unconfirmed, Skipped }

public sealed record PoroShopItemResult(string ItemId, string Name, int Requested, int Succeeded, PoroShopExchangeState State, string Message);
public sealed record PoroShopBatchResult(IReadOnlyList<PoroShopItemResult> Items, string Message);

public sealed record ClientRewardChoice(string Id, string Name, string Description);

public enum ReplayAvailability
{ Unknown, Downloadable, Downloading, Ready, Unavailable }

public sealed record ClientReplayState(long GameId, ReplayAvailability State, double? Progress, string Message);
public sealed record ClientBackupDifference(string Category, string Key, string Current, string Saved);
public sealed record ClientBackupPreview(string Name, bool HasGameSettings, bool HasInputSettings,
    IReadOnlyList<ClientBackupDifference> Differences, string Message);

/// <summary>游戏设置备份的标识及展示信息。</summary>
public sealed record ClientSettingsBackup(string Name, DateTimeOffset CreatedAt);

/// <summary>可用于生涯背景的皮肤条目，不把 LCU 的原始 JSON 暴露给界面。</summary>
public sealed record ClientSkinChoice(long SkinId, string Name, string ChampionName, bool IsOwned);

/// <summary>客户端已识别皮肤的展示信息；图片仍由表现层负责解码。</summary>
public sealed record ClientSkinPreview(long SkinId, string Name, string ChampionName, byte[]? ImageBytes);

public sealed record ClientProfileAppearance(long? BackgroundSkinId, int? ProfileIconId);

/// <summary>好友在线状态和当前游戏活动信息。</summary>
public sealed record FriendActivity(
    string Puuid,
    string DisplayName,
    string Availability,
    string GameStatus,
    int QueueId,
    string QueueName,
    DateTimeOffset? StartedAt)
{
    /// <summary>返回当前操作已经耗费的时间。</summary>
    public TimeSpan? Elapsed => StartedAt is { } started ? DateTimeOffset.UtcNow - started : null;
}