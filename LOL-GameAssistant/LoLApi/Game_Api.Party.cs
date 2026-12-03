using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.LoLApi
{
    /// <summary>
    /// Game_Api 队伍部分：把 room_id 解出来的 party_id 真正打进 LCU。
    /// pallas.exe 的 lol_team_up_lcu_adapter 最终打的就是这一条：
    ///   POST /lol-lobby/v2/party/&lt;party_id&gt;/join
    /// </summary>
    public static partial class Game_Api
    {
        /// <summary>加入指定小队（party_id 必须是 UUID，不是加密的 room_id）。</summary>
        public static async Task JoinPartyAsync(string partyId, CancellationToken cancellationToken = default)
        {
            if (!Guid.TryParse(partyId, out _))
                throw new ArgumentException("party_id 必须是 UUID 形式", nameof(partyId));

            using var client = new HttpClientHelper();
            LcuHttpResult result = await client.SendRequestResultAsync(
                "POST", $"/lol-lobby/v2/party/{partyId}/join",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            EnsureLobbyCommandSucceeded(result);
        }

        /// <summary>退出当前小队。</summary>
        public static async Task LeavePartyAsync(string partyId, CancellationToken cancellationToken = default)
        {
            if (!Guid.TryParse(partyId, out _))
                throw new ArgumentException("party_id 必须是 UUID 形式", nameof(partyId));

            using var client = new HttpClientHelper();
            LcuHttpResult result = await client.SendRequestResultAsync(
                "DELETE", $"/lol-lobby/v2/party/{partyId}/leave",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            EnsureLobbyCommandSucceeded(result);
        }

        /// <summary>把成员移出小队。</summary>
        public static async Task KickPartyMemberAsync(long summonerId, CancellationToken cancellationToken = default)
        {
            using var client = new HttpClientHelper();
            LcuHttpResult result = await client.SendRequestResultAsync(
                "POST", $"/lol-lobby/v2/lobby/members/{summonerId}/kick",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            EnsureLobbyCommandSucceeded(result);
        }

        /// <summary>查当前小队快照（不在队伍里时返回 null）。</summary>
        public static async Task<string?> GetCurrentPartyJsonAsync(CancellationToken cancellationToken = default)
        {
            using var client = new HttpClientHelper();
            LcuHttpResult result = await client.SendRequestResultAsync(
                "GET", "/lol-lobby/v2/party",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (result.Failure != LcuHttpFailure.None || result.StatusCode is null ||
                (int)result.StatusCode is < 200 or >= 300)
                return null;
            using Stream? stream = result.Content;
            if (stream is null) return null;
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
