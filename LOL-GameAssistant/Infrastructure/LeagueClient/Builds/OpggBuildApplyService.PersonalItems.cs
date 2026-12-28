using LOL_GameAssistant.Domain.Builds;
using Newtonsoft.Json.Linq;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

public sealed partial class OpggBuildApplyService
{
    private async Task<string> ApplyPersonalItemsAsync(PersonalRunePreset preset, CancellationToken token)
    {
        if (preset.ItemBlocks is not { Count: > 0 }) return "方案未记录装备，保留现有物品集";
        if (preset.ItemBlocks.Any(b => b.ItemIds is not { Count: > 0 } || b.ItemIds.Any(id => id <= 0))) throw new InvalidOperationException("个人装备块含无效项目，未写入装备");
        var blocks = new JArray(preset.ItemBlocks.Select(block => BuildBlock(block.Title, block.ItemIds)));
        string cleanup = await WriteManagedItemSetAsync(preset.ChampionId,
            GameItemSetCache.PersonalTitlePrefix + preset.Name, blocks, token).ConfigureAwait(false);
        return $"已写入 {preset.ItemBlocks.Count} 组个人装备" + cleanup;
    }
}