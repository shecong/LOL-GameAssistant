using LOL_GameAssistant.Application.LeagueClient;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>一次皮肤选择的完整解析结果（对齐 Rose 的 skin/chroma/parent 关系）。</summary>
public sealed record SkinSelection(int ChampionId, int ClickedId, int ParentSkinId, int Slot, int ChromaId,
    bool IsChroma, bool IsForm, bool IsBase, bool Owned, bool Selectable, string? Error);

/// <summary>引擎使用的槽位解析：炫彩优先自己的皮肤目录，父槽位作为回退。</summary>
public sealed record SkinSlotResolution(int Slot, int ChromaId, int ParentSlot, string? Error);

/// <summary>
/// 把点击的皮肤/炫彩 ID 解析成客户端 WAD 的槽位：
/// 炫彩优先自己的 skin<chroma> 目录，父皮肤槽位作为回退；普通皮肤/形态用 skins 里的槽位。
/// </summary>
public sealed class SkinSelectionResolver(LcuSkinCache cache)
{
    public LcuSkinCache Cache => cache;

    public async Task<SkinSelection> ResolveAsync(int championId, int skinId, int chromaId, CancellationToken token)
    {
        int clicked = chromaId > 0 ? chromaId : skinId;
        if (clicked <= 0) return Base(championId, "基础皮肤不需要补丁");
        var data = await cache.GetAsync(championId, token).ConfigureAwait(false);
        if (data is null)
        {
            int fallback = clicked % 1000;
            return fallback <= 0
                ? Base(championId, "基础皮肤不需要补丁")
                : new SkinSelection(championId, clicked, clicked, fallback, chromaId, chromaId > 0, false, false, false, false, null);
        }
        var chroma = FirstOrDefault(data.Chromas, item => item.ChromaId == clicked);
        if (chroma is not null)
        {
            int parentSlot = chroma.ParentSkinId % 1000;
            var parent = FirstOrDefault(data.Skins, item => item.SkinId == chroma.ParentSkinId);
            bool selectable = chroma.Owned && (parent?.Owned ?? false);
            return new SkinSelection(championId, clicked, chroma.ParentSkinId, parentSlot, chroma.ChromaId,
                true, false, parentSlot == 0, chroma.Owned, selectable, null);
        }
        var skin = FirstOrDefault(data.Skins, item => item.SkinId == clicked);
        if (skin is not null)
        {
            if (skin.IsBase)
                return new SkinSelection(championId, clicked, clicked, 0, 0, false, false, true, skin.Owned, true, null);
            return new SkinSelection(championId, clicked, clicked, skin.SkinNumber, 0, false, false, false,
                skin.Owned, true, null);
        }
        // 形态（元素使拉克丝等）可能不在 skins 里，先按 1000 取槽位，Phase 5 再按 childSkins 精确化。
        int slot = clicked % 1000;
        if (slot <= 0) return Base(championId, "基础皮肤不需要补丁");
        return new SkinSelection(championId, clicked, clicked, slot, chromaId, chromaId > 0, false, false,
            false, false, null);
    }

    /// <summary>给 SkinPatchEngine 的委托：只返回槽位和炫彩。</summary>
    public async Task<SkinSlotResolution> ResolveSlotAsync(int championId, int skinId, int chromaId,
        CancellationToken token)
    {
        var selection = await ResolveAsync(championId, skinId, chromaId, token).ConfigureAwait(false);
        if (selection.IsBase) return new(0, 0, 0, null);
        if (selection.Error is not null) return new(0, 0, 0, selection.Error);
        int parentSlot = selection.ParentSkinId > 0 ? selection.ParentSkinId % 1000 : 0;
        // 客户端把很多炫彩做成独立的 skin<chroma> 目录（如 110059 -> skin59.bin），
        // 优先用它自己的目录；没有时由引擎回退父皮肤目录。
        int slot = selection.IsChroma ? selection.ClickedId % 1000 : selection.Slot;
        if (slot <= 0 && parentSlot <= 0) return new(0, 0, 0, null);
        return new(slot, selection.ChromaId, parentSlot, null);
    }

    private static SkinSelection Base(int championId, string error) =>
        new(championId, 0, 0, 0, 0, false, false, true, true, true, error);

    private static T? FirstOrDefault<T>(IReadOnlyList<T> items, Func<T, bool> predicate)
    {
        foreach (var item in items)
            if (predicate(item)) return item;
        return default;
    }
}
