namespace LOL_GameAssistant.Entity
{
    /// <summary>
    /// 收藏玩家数据。
    /// </summary>
    public class FavoritePlayer
    {
        public string? Platform { get; set; }
        public string Puuid { get; set; } = "";
        public string GameName { get; set; } = "";
        public string TagLine { get; set; } = "";
        public string? SummonerLevel { get; set; }
        public DateTime AddedAt { get; set; } = DateTime.Now;
    }
}
