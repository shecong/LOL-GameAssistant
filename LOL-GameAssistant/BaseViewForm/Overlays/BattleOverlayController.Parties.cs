using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed partial class BattleOverlayController
{
    private static Color PartyColor(BoardCanvas c, BattleParty party) => party.Label switch
    {
        "A" => c.Teal, "B" => c.Peach, "C" => c.Violet,
        "D" => c.Blue, "E" => c.Pink, _ => c.Soft
    };

    internal static string PartyText(BattleParty party, bool member)
    {
        string size = party.Puuids.Length switch
        {
            2 => Local("双排", "duo"), 3 => Local("三排", "trio"), 5 => Local("五排", "five"),
            _ => Local($"{party.Puuids.Length} 人组队", $"party of {party.Puuids.Length}")
        };
        string state = party.IsInferred ? Local("疑似", "Likely") : Local("已确认", "Confirmed");
        if (member) return party.IsInferred ? $"{party.Label} · {state}" : $"{party.Label} · {size}";
        return UiLanguage.IsEnglish ? $"{party.Label}  {state} {size}" : $"{party.Label}  {state}{size}";
    }

    // 组别和证据在汇总条、玩家行使用同一份快照。玩家行通过字母和“疑似”区分，避免仅靠颜色。
    private void DrawParties(BoardCanvas c, BattleBrief brief, BattleBoardTeam team, bool blue,
        int x, int y, int width, int height)
    {
        var groups = brief.Parties.Groups.Where(g => g.TeamIndex == (blue ? 0 : 1)).ToArray();
        if (groups.Length == 0)
        {
            bool pending = team.Rows.Any(r => CanReadHistory(r) && r.Player?.HistoryLoaded != true &&
                r.Player?.RetryHistory == null);
            string state = brief.Board.SeparateSquads ? Local("小队模式 · 不推断开黑", "Squad mode · no party inference")
                : pending ? Local("正在核对组队信息…", "Checking party evidence…")
                : Local("暂无可靠组队信息", "No reliable party data");
            c.Text(state, x + 10, y, width - 20, height, 11.5f, c.Muted);
            return;
        }

        float slot = (width - 10f) / groups.Length;
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var accent = PartyColor(c, group);
            float start = x + 10 + i * slot;
            string title = PartyText(group, false);
            string together = group.IsInferred ? Local($"同队 {group.Together}/{group.SampleSize}",
                $"Together {group.Together}/{group.SampleSize}") : "";
            float proofSize = slot < 180 ? 10 : 11;
            float proofWidth = together.Length > 0 ? c.Measure(together, proofSize) + 3 : 0;
            float labelSpan = DrawBadge(c, title, start, y + (height - 18) / 2f, accent, slot - proofWidth - 14);
            var members = team.Rows.Where(r => group.Puuids.Contains(r.Member.Puuid)).ToArray();
            // 同英雄时使用玩家名作区分。狭窄位置优先保留判定与同队分母。
            var heroes = members.Select(HeroName).ToArray();
            string names = heroes.Distinct().Count() == heroes.Length && !heroes.Contains("—")
                ? string.Join(" + ", heroes) : string.Join(" + ", members.Select(PlayerName));
            float nameWidth = slot - labelSpan - proofWidth - 10;
            if (nameWidth > 22)
                c.Text(names, start + labelSpan, y, nameWidth, height, 11.5f, c.Ink);
            if (proofWidth > 0)
                c.Text(together, start + slot - proofWidth - 10, y, proofWidth, height, proofSize, accent, align: StringAlignment.Far);
        }
    }

    private static float DrawBadge(BoardCanvas c, string text, float x, float y, Color color, float limit)
    {
        if (limit < 15) return 0;
        float natural = c.Measure(text, 11.5f, true);
        float width = Math.Min(limit, natural + 12);
        float size = natural > width - 6 ? 10.5f : 11.5f;
        c.Pill(x, y, width, 18, Color.FromArgb(c.Dark ? 38 : 25, color));
        c.Text(text, x + 3, y, width - 6, 18, size, color, true, StringAlignment.Center);
        return width + 5;
    }
}
