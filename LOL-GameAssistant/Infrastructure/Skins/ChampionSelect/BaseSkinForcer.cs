using System.Net.Http;
using LOL_GameAssistant.Application.LeagueClient;
using Newtonsoft.Json.Linq;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>回写基础皮肤的结果：<c>BaseSelected</c> 为 false 时换肤补丁仍可能写盘，只是大概率看不到效果。</summary>
internal sealed record BaseSkinForceResult(bool BaseSelected, int SelectedSkinId, string Message);

/// <summary>
/// 落盘换肤的前置动作：把 LCU 里的 <c>selectedSkinId</c> 写回基础皮肤（<c>championId * 1000</c>）。
///
/// 补丁写的是 <c>skins/skin0.bin</c>，只有游戏按皮肤 0 加载时才生效。玩家当前挂着已拥有的非 0 皮肤时，
/// 点了未拥有皮肤后客户端会回退到那套旧皮肤，补丁写进去也看不到——必须先把这个前提坐实。
/// 对齐 Rose 的 <c>injection_trigger._force_base_skin</c>：pick action 优先、my-selection 兜底、写完回读校验。
/// </summary>
internal static class BaseSkinForcer
{
    private const int VerificationDelayMs = 150;

    internal static async Task<BaseSkinForceResult> ForceAsync(ILcuRequestSender lcu, int championId,
        CancellationToken token)
    {
        if (championId <= 0) return new(false, 0, "未识别当前英雄，未回写基础皮肤");
        int baseSkinId = championId * 1000;
        Selection? session = await ReadSelectionAsync(lcu, token).ConfigureAwait(false);
        if (session is null) return new(false, 0, "不在选人阶段，未回写基础皮肤");
        if (session.Value.SelectedSkinId == baseSkinId) return new(true, baseSkinId, "已是基础皮肤");

        string body = $"{{\"selectedSkinId\":{baseSkinId}}}";
        bool patched = false;
        if (session.Value.PickActionId > 0)
        {
            patched = await lcu.PatchAsync($"/lol-champ-select/v1/session/actions/{session.Value.PickActionId}", body, token)
                .ConfigureAwait(false);
        }
        if (!patched)
        {
            patched = await lcu.PatchAsync("/lol-champ-select/v1/session/my-selection", body, token)
                .ConfigureAwait(false);
        }
        if (!patched) return new(false, session.Value.SelectedSkinId, $"客户端拒绝回写基础皮肤（当前 {session.Value.SelectedSkinId}）");

        try { await Task.Delay(VerificationDelayMs, token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        Selection? after = await ReadSelectionAsync(lcu, token).ConfigureAwait(false);
        int confirmed = after?.SelectedSkinId ?? 0;
        return confirmed == baseSkinId
            ? new(true, baseSkinId, "已切回基础皮肤")
            : new(false, confirmed, $"回写基础皮肤未生效（当前 {confirmed}）");
    }

    private static async Task<Selection?> ReadSelectionAsync(ILcuRequestSender lcu, CancellationToken token)
    {
        string? json;
        try
        {
            json = await lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var session = JObject.Parse(json);
            int cell = session.Value<int?>("localPlayerCellId") ?? -1;
            if (cell < 0) return null;
            int selected = (session["myTeam"] as JArray)?.OfType<JObject>()
                .FirstOrDefault(member => member.Value<int?>("cellId") == cell)
                ?.Value<int?>("selectedSkinId") ?? 0;
            int action = (session["actions"] as JArray)?.OfType<JArray>()
                .SelectMany(round => round.OfType<JObject>())
                .Where(item => item.Value<string>("type") == "pick"
                    && item.Value<int?>("actorCellId") == cell
                    && item.Value<bool?>("completed") != true)
                .Select(item => item.Value<int?>("id") ?? 0)
                .LastOrDefault() ?? 0;
            return new Selection(selected, action);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return null;
        }
    }

    private readonly record struct Selection(int SelectedSkinId, int PickActionId);
}
