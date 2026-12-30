using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.LoLApi
{
    // 保留旧版公开的组队入口，命令发送和错误处理复用大厅逻辑。
    public static partial class Game_Api
    {
        /// <summary>加入指定小队（party_id 必须是 UUID，不是加密的 room_id）。</summary>
        public static Task JoinPartyAsync(string partyId, CancellationToken cancellationToken = default) =>
            ChangePartyMembershipAsync(partyId, join: true, cancellationToken);

        /// <summary>退出当前小队。</summary>
        public static Task LeavePartyAsync(string partyId, CancellationToken cancellationToken = default) =>
            ChangePartyMembershipAsync(partyId, join: false, cancellationToken);

        private static Task ChangePartyMembershipAsync(string partyId, bool join, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(partyId, out _))
                return Task.FromException(new ArgumentException("party_id 必须是 UUID 形式", nameof(partyId)));
            return join
                ? SendLobbyCommandAsync("POST", $"/lol-lobby/v2/party/{partyId}/join", cancellationToken)
                : SendLobbyCommandAsync("DELETE", $"/lol-lobby/v2/party/{partyId}/leave", cancellationToken);
        }

        /// <summary>把成员移出小队。</summary>
        public static Task KickPartyMemberAsync(long summonerId, CancellationToken cancellationToken = default) =>
            SendLobbyCommandAsync("POST", $"/lol-lobby/v2/lobby/members/{summonerId}/kick", cancellationToken);

        /// <summary>查当前小队快照（不在队伍里时返回 null）。</summary>
        public static async Task<string?> GetCurrentPartyJsonAsync(CancellationToken cancellationToken = default)
        {
            using var client = new HttpClientHelper();
            using var stream = await client.GetAsync("/lol-lobby/v2/party", cancellationToken: cancellationToken).ConfigureAwait(false);
            if (stream is null) return null;
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
