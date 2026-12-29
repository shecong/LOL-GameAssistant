using System.Text.Json.Serialization;

namespace LOL.Companion;

public static class CompanionProtocol
{
    public const string HubPath = "/hubs/companion";
}

public sealed record PairCode(string Code, int ExpiresIn);
public sealed record PairRequest(string RequestId, string VerifyCode, string Name, int ExpiresIn);
// BindingId 标识一次已核准的配对，只有电脑接收。断线后仍可匹配，解绑重配会换新。
public sealed record PeerState(bool Bound, bool Online, string Name, string BindingId = "");

// 只读白名单。这里不能直接引用客户端的原始响应、玩家凭据或可识别账号的字段。
public sealed record CompanionPlayer(bool Ally, bool Self, string Champion, string Position,
    int? Level, int? Kills, int? Deaths, int? Assists, int? Cs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int[]? ItemIds = null);

public sealed record CompanionSnapshot(bool ClientOnline, string Phase, string Mode, string Champion,
    int? GameSeconds, int? AllyKills, int? EnemyKills, int? Kills, int? Deaths, int? Assists, int? Cs,
    int? Level, int? Gold = null, CompanionPlayer[]? Players = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CompanionMayhem? Mayhem = null);

// 海克斯只传可见物品、候选和英雄路线。MatchKey 是本机随机局标识，不能使用游戏或玩家账号 ID。
// 没有读取到物品时 Items 为 null；空数组表示已确认空装备栏。候选卡位从左往右，0 表示未识别。
public sealed record CompanionMayhem(string MatchKey, int ChampionId, CompanionItem[]? Items,
    bool? IsDead, int? RespawnSeconds, CompanionOffer? Offer, CompanionRoute[] Routes,
    CompanionItem[] Shop, int[] AugmentIds);
public sealed record CompanionItem(int Id, string Name, int Count = 1);
public sealed record CompanionRoute(int[] Starter, int[] Core, int[] Optional);
public sealed record CompanionOffer(int[] Cards, int RemainingSeconds)
{
    // 只传一轮中至少两个不同的有效选项。多个未识别的卡位可以同时保留为 0。
    internal static bool ValidCards(int[]? cards)
    {
        if (cards is not { Length: 3 or 4 }) return false;
        int known = 0;
        for (int i = 0; i < cards.Length; i++)
        {
            int id = cards[i];
            if (id == 0) continue;
            if (id is < 1000 or > 10_000_000 || cards.AsSpan(0, i).Contains(id)) return false;
            known++;
        }
        return known >= 2;
    }
}

// 手机只提交已展示的操作 ID 和可选项 ID。显示文本与本地参数由电脑决定。
public sealed record ControlOption(string Id, string Name);
public sealed record ControlAction(string Id, string Label, bool Enabled, string Hint, ControlOption[]? Options = null);
public sealed record SkinStatus(string Mode, string Message, string Level = "info");
public sealed record CompanionControls(string Ticket, bool MatchAllowed, bool SkinAllowed,
    string ActiveSkin, ControlAction[] Actions, SkinStatus[]? SkinStatuses = null, ControlResult? LastResult = null,
    string BindingId = "");
public sealed record ControlCommand(string RequestId, string Ticket, string Action, string Option);
public sealed record ControlResult(string RequestId, bool Success, string Message, string Outcome = "");
