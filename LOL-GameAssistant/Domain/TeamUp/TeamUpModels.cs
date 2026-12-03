using System.Globalization;
using System.Text.Json;

namespace LOL_GameAssistant.Domain.TeamUp;

/// <summary>WeGame 人才市场(TeamUp)房间状态。</summary>
public enum TeamUpRoomState
{
    Unknown = 0,
    Open = 1,
    Full = 2,
    Finished = 3,
    Dissolved = 99,
}

/// <summary>
/// 段位编码：服务端把「段位 + 小段」压进一个 32 位整数。
/// value = (weight &lt;&lt; 20) | ((15 - queue) &lt;&lt; 16)；queue: 0=IV 1=III 2=II 3=I。
/// </summary>
public static class TeamUpRank
{
    private static readonly IReadOnlyDictionary<int, int> Weights = new Dictionary<int, int>
    {
        [100] = 100, [0] = 10, [7] = 9, [6] = 8, [1] = 7,
        [9] = 6, [2] = 5, [3] = 4, [4] = 3, [5] = 2, [8] = 1, [255] = 0,
    };

    private static readonly IReadOnlyDictionary<int, string> TierNames = new Dictionary<int, string>
    {
        [100] = "最强王者", [0] = "黑铁", [1] = "青铜", [2] = "白银", [3] = "黄金",
        [4] = "铂金", [5] = "翡翠", [6] = "钻石", [7] = "大师", [8] = "宗师",
        [9] = "王者", [255] = "未定级",
    };

    private static readonly string[] Queues = ["IV", "III", "II", "I"];

    /// <summary>编码：tier 段位 id，queue 小段（0~3）。</summary>
    public static int Encode(int tier, int queue)
    {
        if (!Weights.TryGetValue(tier, out int weight) || weight == 0) return 0;
        return (weight << 20) + ((15 - Math.Clamp(queue, 0, 3)) << 16);
    }

    /// <summary>解码出段位 id 与小段。</summary>
    public static (int Tier, int Queue) Decode(int value)
    {
        if (value == 0) return (255, 0);   // 0 = 未定级/不限，队列位不参与
        int weight = value >> 20;
        int tier = 255;
        foreach ((int key, int w) in Weights)
        {
            if (w == weight)
            {
                tier = key;
                break;
            }
        }
        return (tier, 15 - ((value & 0xF0000) >> 16));
    }

    /// <summary>段位文案，如「钻石 II」。</summary>
    public static string Text(int tier, int queue)
    {
        if (tier == 255 || !TierNames.TryGetValue(tier, out string? name)) return "未定级";
        return queue is >= 0 and <= 3 ? $"{name} {Queues[queue]}" : name;
    }

    /// <summary>由编码值直接出文案。</summary>
    public static string Text(int value)
    {
        if (value == 0) return "不限";
        (int tier, int queue) = Decode(value);
        return tier == 255 ? "未定级" : Text(tier, queue);
    }

    /// <summary>房间段位区间文案。</summary>
    public static string RangeText(int minValue, int maxValue)
    {
        bool minUnlimited = minValue == 0;
        bool maxUnlimited = maxValue == 0;
        if (minUnlimited && maxUnlimited) return "不限段位";
        if (maxUnlimited) return $"{Text(minValue)} 及以上";
        if (minUnlimited) return $"{Text(maxValue)} 及以下";
        return $"{Text(minValue)} ~ {Text(maxValue)}";
    }
}

/// <summary>队列/模式枚举（来自前端 chunks-Cjh-pUN-.js 的原表）。</summary>
public static class TeamUpMode
{
    private static readonly IReadOnlyDictionary<int, string> Names = new Dictionary<int, string>
    {
        [0] = "自定义",
        [400] = "征召模式",
        [420] = "单双排",
        [430] = "匹配模式",
        [440] = "灵活排位",
        [450] = "极地大乱斗",
        [480] = "快速匹配",
        [490] = "快速选人",
        [1090] = "云顶匹配",
        [1100] = "云顶排位",
        [1700] = "斗魂竞技场",
        [1710] = "斗魂竞技场(普通)",
        [1900] = "无限火力",
        [2400] = "海克斯大乱斗",
        [2450] = "海克斯科技大乱斗",
        [3260] = "翡翠模式",
        [3270] = "自定义海克斯大乱斗",
        [4310] = "翡翠匹配",
    };

    public static string Name(int mode) => Names.TryGetValue(mode, out string? name) ? name : $"模式 {mode}";

    public static IReadOnlyDictionary<int, string> All => Names;
}

/// <summary>房间里的成员。RoleId 就是解密用的 host_id（房主那个）。</summary>
public sealed record TeamUpMember(
    string OpenId,
    long RoleId,
    long TgpId,
    string Name,
    string Icon,
    string Position,
    int Tier,
    int Queue,
    int Total,
    int Win,
    int Gender)
{
    public string RankText => TeamUpRank.Text(Tier, Queue);

    public double? WinRate => Total > 0 ? (double)Win / Total : null;

    public string PositionText => Position switch
    {
        "top" => "上单",
        "jungle" => "打野",
        "mid" => "中单",
        "adc" or "bottom" => "ADC",
        "support" => "辅助",
        _ => "不限",
    };
}

/// <summary>一个招募房间。</summary>
public sealed record TeamUpRoom(
    string RoomId,
    string Title,
    int Mode,
    int MinRank,
    int MaxRank,
    int Privacy,
    int State,
    long OwnerTgid,
    string OwnerName,
    int Area,
    string CreateTime,
    string UpdateTime,
    IReadOnlyList<TeamUpMember> Members)
{
    /// <summary>房主的 64 位 role id：解密 room_id 的 key 由它派生。</summary>
    public long HostRoleId
    {
        get
        {
            foreach (TeamUpMember m in Members)
            {
                if (m.TgpId == OwnerTgid && m.RoleId != 0) return m.RoleId;
            }
            return Members.Count > 0 ? Members[0].RoleId : 0;
        }
    }

    public bool IsJoinable => State == (int)TeamUpRoomState.Open;

    public bool IsPrivate => Privacy == 1;

    public string ModeName => TeamUpMode.Name(Mode);

    public string RankRange => TeamUpRank.RangeText(MinRank, MaxRank);

    public string StateName => State switch
    {
        (int)TeamUpRoomState.Open => "可加入",
        (int)TeamUpRoomState.Full => "已满员",
        (int)TeamUpRoomState.Finished => "已结束",
        (int)TeamUpRoomState.Dissolved => "已解散",
        _ => "未知",
    };

    public string MemberSummary => $"{Members.Count} 人";
}

/// <summary>列表筛选条件。</summary>
public sealed record TeamUpFilter(string Key, string Value, string Operator = "=");

/// <summary>解析 GetRoomList / SearchRoom / GetSelfRoom 返回的房间 JSON。</summary>
public static class TeamUpRoomParser
{
    public static TeamUpRoom? Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        JsonElement info = element.TryGetProperty("room_info", out JsonElement ri) &&
                           ri.ValueKind == JsonValueKind.Object
            ? ri
            : element;

        string roomId = Str(info, "room_id");
        if (string.IsNullOrEmpty(roomId)) roomId = Str(element, "room_id");
        if (string.IsNullOrEmpty(roomId)) return null;

        List<TeamUpMember> members = [];
        if (element.TryGetProperty("members", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement m in arr.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                long roleId = Long(m, "roleid");
                if (roleId == 0) roleId = Long(m, "role_id");
                members.Add(new TeamUpMember(
                    OpenId: Str(m, "openid"),
                    RoleId: roleId,
                    TgpId: Long(m, "tgpid"),
                    Name: Str(m, "name"),
                    Icon: Str(m, "icon"),
                    Position: Str(m, "position"),
                    Tier: Int(m, "tier", 255),
                    Queue: Int(m, "queue"),
                    Total: Int(m, "total"),
                    Win: Int(m, "win"),
                    Gender: Int(m, "gender", -1)));
            }
        }

        return new TeamUpRoom(
            RoomId: roomId,
            Title: Str(info, "room_name"),
            Mode: Int(info, "mode"),
            MinRank: Int(info, "min_val"),
            MaxRank: Int(info, "max_val"),
            Privacy: Int(info, "privacy"),
            State: Int(info, "state", (int)TeamUpRoomState.Unknown),
            OwnerTgid: Long(info, "owner"),
            OwnerName: Str(info, "owner_name"),
            Area: Int(info, "area"),
            CreateTime: Str(info, "create_time"),
            UpdateTime: Str(info, "update_time"),
            Members: members);
    }

    public static List<TeamUpRoom> ParseList(JsonElement root, string property = "rooms")
    {
        List<TeamUpRoom> rooms = [];
        if (root.ValueKind != JsonValueKind.Object) return rooms;
        if (!root.TryGetProperty(property, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return rooms;
        foreach (JsonElement e in arr.EnumerateArray())
        {
            TeamUpRoom? room = Parse(e);
            if (room != null) rooms.Add(room);
        }
        return rooms;
    }

    internal static string Str(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }

    internal static int Int(JsonElement obj, string name, int fallback = 0)
    {
        if (!obj.TryGetProperty(name, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)) return n;
        if (v.ValueKind == JsonValueKind.String &&
            int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) return s;
        return fallback;
    }

    internal static long Long(JsonElement obj, string name, long fallback = 0)
    {
        if (!obj.TryGetProperty(name, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
        if (v.ValueKind == JsonValueKind.String &&
            long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long s)) return s;
        return fallback;
    }
}
