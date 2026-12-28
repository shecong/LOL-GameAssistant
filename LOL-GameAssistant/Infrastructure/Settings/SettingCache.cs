using Newtonsoft.Json;

// 保留原命名空间，兼容已有的 Entity 类型调用。
namespace LOL_GameAssistant.Entity
{
    /// <summary>
    /// 设置缓存管理器（JSON 文件持久化）。
    /// </summary>
    public static class SettingCache
    {
        private static readonly string CacheFilePath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LOL-GameAssistant", "settings.json");

        private static readonly string LegacyFilePath =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");

        /// <summary>
        /// 从本地 JSON 文件加载设置。
        /// </summary>
        public static SettingConfig Load() => Load(CacheFilePath, includeLegacy: true);

        internal static SettingConfig Load(string file, bool includeLegacy)
        {
            string[] candidates = includeLegacy ? [file, file + ".bak", LegacyFilePath] : [file, file + ".bak"];
            foreach (string path in candidates)
            {
                try { if (File.Exists(path)) return LoadFromFile(path); }
                catch { /* 损坏或不可读时尝试下一份。 */ }
            }
            return LOL_GameAssistant.Infrastructure.Settings.LegacySettingsMapper.ToLegacy(
                LOL_GameAssistant.Domain.Settings.AssistantDefaultSettings.Create());
        }

        /// <summary>从配置文件读取设置并构建配置对象。</summary>
        private static SettingConfig LoadFromFile(string path)
        {
            string json = File.ReadAllText(path);
            var config = JsonConvert.DeserializeObject<SettingConfig>(json) ?? new SettingConfig();
            config.Normalize();
            return config;
        }

        /// <summary>
        /// 保存设置到本地 JSON 文件。
        /// </summary>
        public static void Save(SettingConfig config) => Save(config, CacheFilePath);

        internal static void Save(SettingConfig config, string file)
        {
            config.Normalize();
            string json = JsonConvert.SerializeObject(config, Newtonsoft.Json.Formatting.Indented);
            string directory = Path.GetDirectoryName(file) ?? AppDomain.CurrentDomain.BaseDirectory;
            Directory.CreateDirectory(directory);
            string temporaryPath = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, json);
                if (File.Exists(file))
                    File.Replace(temporaryPath, file, file + ".bak", ignoreMetadataErrors: true);
                else
                    File.Move(temporaryPath, file);
            }
            finally
            {
                try { File.Delete(temporaryPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// 获取缓存文件路径。
        /// </summary>
        public static string GetCacheFilePath() => CacheFilePath;
    }
}
