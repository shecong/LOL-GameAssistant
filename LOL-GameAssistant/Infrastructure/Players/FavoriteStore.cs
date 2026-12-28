using Newtonsoft.Json;

// 保留原命名空间，兼容已有的 Entity 类型调用。
namespace LOL_GameAssistant.Entity
{
    /// <summary>
    /// 收藏列表的本地 JSON 持久化。
    /// </summary>
    public static class FavoriteStore
    {
        private static readonly string CacheFilePath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LOL-GameAssistant", "favorites.json");

        private static readonly string LegacyFilePath =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "favorites.json");

        /// <summary>依次尝试主文件、备份及旧文件，损坏或不可读时继续尝试下一份。</summary>
        public static List<FavoritePlayer> Load()
        {
            foreach (string path in new[] { CacheFilePath, CacheFilePath + ".bak", LegacyFilePath })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    string json = File.ReadAllText(path);
                    return JsonConvert.DeserializeObject<List<FavoritePlayer>>(json) ?? new List<FavoritePlayer>();
                }
                catch { /* 损坏或不可读时尝试下一份。 */ }
            }
            return new List<FavoritePlayer>();
        }

        /// <summary>将当前收藏玩家列表保存到本地存储。</summary>
        public static void Save(List<FavoritePlayer> favorites)
        {
            string json = JsonConvert.SerializeObject(favorites, Formatting.Indented);
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFilePath)!);
            string temporaryPath = CacheFilePath + ".tmp";
            File.WriteAllText(temporaryPath, json);
            if (File.Exists(CacheFilePath))
                File.Replace(temporaryPath, CacheFilePath, CacheFilePath + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(temporaryPath, CacheFilePath);
        }
    }
}
