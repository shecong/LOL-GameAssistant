namespace LOL_GameAssistant.Domain.Teams;

/// <summary>同队分组；来源可为本局房间标识或近期同队推断。</summary>
public sealed record PremadeGroup(
    int Index,
    IReadOnlyList<string> Puuids,
    IReadOnlyList<string> Names,
    int TeamIndex,
    bool IsInferred = false)
{
    internal IReadOnlyList<SharedTeamGame> SharedGames { get; init; } = [];

    /// <summary>只解释实际触发本组历史推断的对局。已确认的本局组队不引用历史。</summary>
    public string GetHistoryExplanation(bool english = false)
    {
        if (!IsInferred || SharedGames.Count == 0) return "";
        int wins = SharedGames.Count(game => game.Win == true);
        int losses = SharedGames.Count(game => game.Win == false);
        int unknown = SharedGames.Count - wins - losses;
        string record = english
            ? $"Together in {SharedGames.Count} games · {wins}W {losses}L"
            : $"全组同队 {SharedGames.Count} 场 · {wins} 胜 {losses} 负";
        if (unknown > 0) record += english ? $" · {unknown} unknown" : $" · {unknown} 场胜负未知";
        var lines = new List<string> { record };
        long recent = SharedGames.Max(game => game.CreatedAt);
        if (recent > 0 && recent <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            lines.Add((english ? "Last seen together " : "最近同队 ") +
                DateTimeOffset.FromUnixTimeMilliseconds(recent).ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        lines.Add((english ? "Match IDs " : "对局编号 ") + string.Join(" · ", SharedGames.Take(3).Select(game => game.Id)));
        lines.Add(english
            ? "From up to 20 recent games per player. At least 2 games on the same team suggest a group but cannot confirm a party in this match."
            : "每人最多查看最近 20 场战绩，全组至少 2 场同队才会提示。本局是否组队尚未确认。");
        return string.Join(Environment.NewLine, lines);
    }
}

internal sealed record SharedTeamGame(long Id, long CreatedAt, bool? Win);

/// <summary>开黑检测结果及面向界面的摘要规则。</summary>
public sealed class PremadeDetectionResult
{
    /// <summary>初始化 PremadeDetectionResult 的实例状态，并保存传入的依赖或数据。</summary>
    public PremadeDetectionResult(IReadOnlyList<PremadeGroup> groups)
    {
        Groups = groups;
        GroupByPuuid = groups
            .SelectMany(group => group.Puuids.Select(puuid => (puuid, group)))
            .ToDictionary(pair => pair.Item1, pair => pair.Item2, StringComparer.Ordinal);
    }

    public IReadOnlyList<PremadeGroup> Groups { get; }

    public IReadOnlyDictionary<string, PremadeGroup> GroupByPuuid { get; }

    /// <summary>生成队伍组队情况的简要说明。</summary>
    public string GetTeamSummary(int teamIndex)
    {
        var sizes = Groups.Where(group => group.TeamIndex == teamIndex)
            .Select(group => group.Puuids.Count)
            .OrderByDescending(size => size)
            .ToList();
        return sizes.Count == 0 ? "" : string.Join("+", sizes);
    }

    /// <summary>生成队伍中单排、双排等组队状态文本。</summary>
    public string GetTeamQueueStatus(int teamIndex)
    {
        var sizes = Groups.Where(group => group.TeamIndex == teamIndex)
            .Select(group => group.Puuids.Count)
            .OrderByDescending(size => size)
            .ToList();
        if (sizes.Count == 0) return "单排";
        if (sizes.Count > 1) return $"多排 {string.Join("+", sizes)}";

        return sizes[0] switch
        {
            2 => "双排",
            3 => "三排",
            4 => "四排",
            5 => "五排",
            _ => "多排"
        };
    }

    /// <summary>历史战绩只能推断一起排队的可能性，不能断定当局的房间关系。</summary>
    public string GetInferredTeamStatus(int teamIndex)
    {
        string status = GetTeamQueueStatus(teamIndex);
        return status == "单排" ? "未发现" : $"疑似{status}";
    }
}
