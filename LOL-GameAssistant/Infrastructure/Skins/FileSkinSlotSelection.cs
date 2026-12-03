using System.Text.Json;
using LOL_GameAssistant.Application.Skins;

namespace LOL_GameAssistant.Infrastructure.Skins;

internal enum FileSkinSlotRoute { Unknown, Native, Default, Remapped, Unsupported }

internal static class FileSkinSlotSelection
{
    internal const string SessionEndpoint = "/lol-champ-select/v1/session";

    // Consume the client's read-only session, not the selection PATCH intercepted by Pengu.
    internal static int? ReadConfirmedSlot(string? json, int championId)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (Number(root, "localPlayerCellId") is not int localCell || localCell < 0 ||
                !root.TryGetProperty("myTeam", out var team) || team.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var member in team.EnumerateArray())
            {
                if (Number(member, "cellId") != localCell) continue;
                if (Number(member, "championId") != championId ||
                    Number(member, "selectedSkinId") is not int skinId)
                    return null;
                return RequestedSlot(championId, skinId, Number(member, "selectedChromaId") ?? 0);
            }
        }
        catch (JsonException) { }
        return null;
    }

    internal static int? RequestedSlot(int championId, int skinId, int chromaId)
    {
        if (championId <= 0 || skinId <= 0 || skinId / 1000 != championId || chromaId < 0) return null;
        return chromaId == 0 ? skinId % 1000 :
            chromaId / 1000 == championId && chromaId % 1000 > 0 ? chromaId % 1000 : null;
    }

    internal static CslolSkinEntry? FindTarget(IReadOnlyList<CslolSkinEntry> catalog, int championId, int skinId, int chromaId)
    {
        int? targetSlot = RequestedSlot(championId, skinId, chromaId);
        if (targetSlot is null) return null;
        IEnumerable<CslolSkinEntry> entries = catalog.Where(e =>
            (e.ChampionId > 0 ? e.ChampionId : e.SkinId / 1000) == championId && e.LocalDefinitionSlot == targetSlot);
        if (chromaId > 0)
            return entries.FirstOrDefault(e => int.TryParse(e.ChromaId, out int value) && value == chromaId && e.SkinId == skinId);
        return entries.FirstOrDefault(e => e.SkinId == skinId && string.IsNullOrWhiteSpace(e.ChromaId))
            ?? entries.FirstOrDefault(e => int.TryParse(e.ChromaId, out int value) && value == skinId);
    }

    internal static FileSkinSlotRoute Choose(int? sourceSlot, int? requestedSlot, CslolSkinEntry? target) => sourceSlot switch
    {
        null => FileSkinSlotRoute.Unknown,
        int slot when slot == requestedSlot => FileSkinSlotRoute.Native,
        0 when target is not null => FileSkinSlotRoute.Default,
        int slot when target?.CanApplyForSlot(slot) == true => FileSkinSlotRoute.Remapped,
        _ => FileSkinSlotRoute.Unsupported
    };

    internal static async Task<int?> ReadStableSlotAsync(int championId, Func<CancellationToken, Task<string?>> read,
        CancellationToken token, int minimumObserveMs = 1100, int sampleDelayMs = 160, int maxSamples = 16)
    {
        // 未拥有皮肤的点击会先写进会话再被服务器回退；采样窗口必须覆盖这段回退，
        // 否则会把瞬时值当成“客户端已选中”，从而跳过覆盖层。
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(2800));
        int? previous = null;
        int elapsed = 0;
        try
        {
            for (int i = 0; i < maxSamples; i++)
            {
                int delay = i == 0 ? Math.Max(sampleDelayMs, 260) : sampleDelayMs;
                await Task.Delay(delay, deadline.Token).ConfigureAwait(false);
                elapsed += delay;
                int? current = ReadConfirmedSlot(await read(deadline.Token).ConfigureAwait(false), championId);
                if (elapsed >= minimumObserveMs && current is int slot && current == previous) return slot;
                previous = current;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return null;
    }

    private static int? Number(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
}
