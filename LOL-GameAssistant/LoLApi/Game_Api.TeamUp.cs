using System.Globalization;
using System.Text.Json;
using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.LoLApi;

/// <summary>人才市场建房需要的最小 LCU 能力：创建大厅与读取当前召唤师 ID。</summary>
public static partial class Game_Api
{
    /// <summary>创建指定队列的大厅，返回 LCU 的原始 JSON（含 partyId）。</summary>
    public static async Task<string> CreateTeamUpLobbyAsync(int queueId, CancellationToken cancellationToken = default)
    {
        using var client = new HttpClientHelper();
        string body = "{\"queueId\":" + queueId.ToString(CultureInfo.InvariantCulture) + "}";
        LcuHttpResult result = await client.SendRequestResultAsync(
            "POST", "/lol-lobby/v2/lobby", body: body, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Failure != LcuHttpFailure.None || result.StatusCode is null ||
            (int)result.StatusCode is < 200 or >= 300)
        {
            int? status = result.StatusCode is { } code ? (int)code : null;
            result.Content?.Dispose();
            throw new HttpRequestException(
                "LCU 创建大厅失败" + (status is { } s ? $"（HTTP {s}）" : $"（{result.Failure}）") +
                "；请确认已进入游戏大厅且是当前小队队长", null, result.StatusCode);
        }
        using Stream? stream = result.Content;
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>当前登录召唤师的 summonerId（人才市场里的房主 roleid）。</summary>
    public static async Task<long> GetCurrentSummonerIdAsync(CancellationToken cancellationToken = default)
    {
        using var client = new HttpClientHelper();
        LcuHttpResult result = await client.SendRequestResultAsync(
            "GET", "/lol-summoner/v1/current-summoner", cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Failure != LcuHttpFailure.None || result.StatusCode is null ||
            (int)result.StatusCode is < 200 or >= 300)
        {
            result.Content?.Dispose();
            throw new HttpRequestException("未读取到当前英雄联盟登录信息，请先启动并登录游戏客户端", null, result.StatusCode);
        }
        using Stream? stream = result.Content;
        if (stream is null) throw new InvalidOperationException("未读取到当前英雄联盟登录信息");
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("summonerId", out JsonElement id))
        {
            if (id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long number)) return number;
            if (id.ValueKind == JsonValueKind.String &&
                long.TryParse(id.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)) return value;
        }
        throw new InvalidOperationException("当前客户端未返回 summonerId");
    }
}
