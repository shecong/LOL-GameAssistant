using LOL_GameAssistant.Domain.Builds;

namespace LOL_GameAssistant.Application.Builds;

/// <summary>从 OP.GG 公共英雄数据获取推荐，并写入本机 League Client 的符文页和物品集。</summary>
public interface IOpggBuildApplyService
{
    void ResetClientContext() { }

    Task<OpggBuildApplyResult> RestoreLastConfigurationAsync(CancellationToken token = default) =>
        Task.FromResult(OpggBuildApplyResult.Failure("没有可恢复的配置快照"));

    /// <summary>读取本机客户端现有符文页，供符文库浏览。</summary>
    Task<IReadOnlyList<PersonalRunePreset>> GetLocalRunePagesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PersonalRunePreset>>(Array.Empty<PersonalRunePreset>());

    /// <summary>读取当前符文页和召唤师技能，生成可保存的个人方案。</summary>
    Task<PersonalRunePreset?> CaptureCurrentRunePresetAsync(
        int championId, string mode, string position, CancellationToken cancellationToken = default);

    /// <summary>将保存的个人符文及技能方案写入客户端。</summary>
    Task<OpggBuildApplyResult> ApplyPersonalRunePresetAsync(
        PersonalRunePreset preset, CancellationToken cancellationToken = default,
        bool allowReplaceCurrentRunePage = false);

    /// <summary>读取当前英雄、分路下可供用户选择的 OP.GG 出装路线，不会写入客户端。</summary>
    Task<OpggBuildChoices> GetBuildChoicesAsync(
        int championId,
        string? position,
        CancellationToken cancellationToken = default);

    /// <summary>按当前队列模式读取方案；特殊模式会同时返回可展示的海克斯和对局数据。</summary>
    Task<OpggBuildChoices> GetBuildChoicesAsync(
        int championId,
        string? position,
        OpggBuildRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>将用户明确选择的一条路线写入当前符文页和自定义物品集。</summary>
    Task<OpggBuildApplyResult> ApplyBuildAsync(
        int championId,
        string? position,
        OpggBuildOption option,
        CancellationToken cancellationToken = default,
        bool allowReplaceCurrentRunePage = false,
        bool applySummonerSpells = true,
        bool applyItemSet = true);

    /// <summary>兼容旧调用方：直接应用使用率最高的路线。</summary>
    Task<OpggBuildApplyResult> ApplyForChampionAsync(
        int championId,
        string? position,
        CancellationToken cancellationToken = default);
}

/// <summary>OP.GG 返回的单条核心出装路线及其样本信息。</summary>
public sealed record OpggBuildOption(
    int Order,
    IReadOnlyList<int> StarterItemIds,
    IReadOnlyList<int> CoreItemIds,
    IReadOnlyList<int> SituationalItemIds,
    int PrimaryStyleId,
    int SubStyleId,
    IReadOnlyList<int> RunePerkIds,
    int Matches,
    int Wins,
    IReadOnlyList<int>? SummonerSpellIds = null,
    string Mode = "ranked",
    double? ReportedWinRate = null,
    double? PickRate = null)
{
    /// <summary>根据统计中的胜负数据或比例生成胜率值。</summary>
    public double WinRate => ReportedWinRate ?? (Matches <= 0 ? 0 : Math.Round(Wins * 100D / Matches, 1));
}

/// <summary>弹窗展示所需的 OP.GG 路线集合；失败时 Options 为空且 Message 可直接展示。</summary>
public sealed record OpggBuildChoices(
    bool Succeeded,
    string Message,
    string ChampionName,
    string PositionName,
    IReadOnlyList<OpggBuildOption> Options,
    string Mode = "ranked",
    IReadOnlyList<OpggAugmentRecommendation>? Augments = null,
    IReadOnlyList<OpggMatchup>? Matchups = null,
    int ChampionId = 0)
{
    public DateTimeOffset RetrievedAt { get; init; } = DateTimeOffset.UtcNow;
    public string DataVersion { get; init; } = "";
    /// <summary>构建失败结果，向调用方保留可展示的原因。</summary>
    public static OpggBuildChoices Failure(string message) => new(false, message, "", "", Array.Empty<OpggBuildOption>());
}

/// <summary>OP.GG 查询上下文；GameMode 采用 LCU 原始模式名，如 ARAM、CHERRY、URF。</summary>
public sealed record OpggBuildRequest(
    string? GameMode,
    int QueueId = 0,
    IReadOnlyList<int>? EnemyChampionIds = null,
    int Offset = 0, int Limit = 3);

/// <summary>一个海克斯推荐条目；仅展示推荐，不自动替玩家作出局内选择。</summary>
public sealed record OpggAugmentRecommendation(int Id, int Rarity, int Matches, int Wins)
{
    /// <summary>根据统计中的胜负数据或比例生成胜率值。</summary>
    public double WinRate => Matches <= 0 ? 0 : Math.Round(Wins * 100D / Matches, 1);
}

/// <summary>对位统计条目；胜率为当前英雄对该英雄的公开样本胜率。</summary>
public sealed record OpggMatchup(int ChampionId, int Matches, int Wins)
{
    /// <summary>根据统计中的胜负数据或比例生成胜率值。</summary>
    public double WinRate => Matches <= 0 ? 0 : Math.Round(Wins * 100D / Matches, 1);
}

/// <summary>一次一键配置的可展示结果；不会包含 LCU 凭据或第三方请求内容。</summary>
public sealed record OpggBuildApplyResult(bool Succeeded, string Message)
{
    /// <summary>构建成功结果，向调用方返回操作状态。</summary>
    public static OpggBuildApplyResult Success(string message) => new(true, message);
    /// <summary>构建失败结果，向调用方保留可展示的原因。</summary>
    public static OpggBuildApplyResult Failure(string message) => new(false, message);
}