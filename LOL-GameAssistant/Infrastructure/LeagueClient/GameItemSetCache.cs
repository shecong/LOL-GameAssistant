using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Infrastructure.Skins;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>读取当前连接的客户端所报告的安装目录，不使用本机历史配置。</summary>
internal static class ClientInstallDirectory
{
    internal static async Task<string?> ReadAsync(ILcuRequestSender lcu, CancellationToken token)
    {
        string? response = await lcu.GetStringAsync("/data-store/v1/install-dir", token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(response)) return null;
        try
        {
            var value = JToken.Parse(response);
            return value is JValue { Value: string path } && Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (JsonException) { return Path.IsPathFullyQualified(response.Trim()) ? response.Trim() : null; }
    }
}

/// <summary>清理客户端写入物品集后留在游戏商店目录中的旧助手方案。</summary>
internal sealed class GameItemSetCache(ILcuRequestSender lcu, Func<string?> fallbackGameDirectory)
{
    internal const string RecommendedTitlePrefix = "LOL助手 OP.GG · ";
    internal const string PersonalTitlePrefix = "LOL助手 个人 · ";
    private static readonly string[] ExportedFields = ["uid", "title", "associatedChampions", "associatedMaps", "blocks"];
    private static readonly EnumerationOptions CacheEntries = new() { AttributesToSkip = FileAttributes.ReparsePoint };

    internal static bool IsManaged(JObject itemSet) =>
        itemSet["title"] is JValue { Value: string title } &&
        (title.StartsWith(RecommendedTitlePrefix, StringComparison.Ordinal) ||
         title.StartsWith(PersonalTitlePrefix, StringComparison.Ordinal));

    internal async Task<string> CleanAsync(JArray currentItemSets, CancellationToken token)
    {
        int removed = 0;
        int unreadable = 0;
        try
        {
            string? clientPath = await ClientInstallDirectory.ReadAsync(lcu, token).ConfigureAwait(false);
            string? gameDirectory = (clientPath == null ? null : CslolSkinService.ResolveGameDirectory(clientPath))
                ?? fallbackGameDirectory();
            if (gameDirectory == null) return "；未定位游戏目录，局内旧装备缓存未清理";

            var active = currentItemSets.OfType<JObject>().Where(IsManaged).ToArray();
            foreach (string config in ConfigDirectories(gameDirectory))
            {
                var retained = new HashSet<(int Item, string Map)>();
                foreach (string directory in RecommendedDirectories(config))
                {
                    foreach (string file in Directory.EnumerateFiles(directory, "RIOT_ItemSet_*.json", CacheEntries))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var info = new FileInfo(file);
                            DateTime modified = info.LastWriteTimeUtc;
                            long length = info.Length;
                            var exported = JObject.Parse(await File.ReadAllTextAsync(file, token).ConfigureAwait(false));
                            if (exported["type"] is not JValue { Value: "custom" } || !IsManaged(exported)) continue;

                            int index = Array.FindIndex(active, item => ExportedFields.All(field =>
                                JToken.DeepEquals(item[field], exported[field])));
                            // The client can export separate copies for Summoner's Rift and ARAM.
                            if (index >= 0 && retained.Add((index, (exported.Value<string>("map") ?? "").ToUpperInvariant())))
                                continue;

                            info.Refresh();
                            if (!info.Exists) continue;
                            if (info.LastWriteTimeUtc != modified || info.Length != length ||
                                (info.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                unreadable++;
                                continue;
                            }
                            File.Delete(file);
                            removed++;
                        }
                        catch (FileNotFoundException) { }
                        catch (JsonException) { /* An unrecognized file has no verified owner. */ }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidCastException)
                        {
                            unreadable++;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            unreadable++;
        }

        string summary = removed > 0 ? $"；已清理 {removed} 份局内旧助手装备缓存" : "";
        return unreadable > 0 ? summary + "；部分局内旧装备缓存未能检查或清理" : summary;
    }

    private static IEnumerable<string> ConfigDirectories(string gameDirectory)
    {
        yield return Path.Combine(gameDirectory, "Config");
        // Some installations keep the client Config next to the Game directory.
        if (string.Equals(Path.GetFileName(gameDirectory), "Game", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(gameDirectory) is { } parent)
            yield return Path.Combine(parent, "Config");
    }

    private static IEnumerable<string> RecommendedDirectories(string config)
    {
        if (!IsLocalDirectory(config)) yield break;
        string champions = Path.Combine(config, "Champions");
        if (IsLocalDirectory(champions))
            foreach (string champion in Directory.EnumerateDirectories(champions, "*", CacheEntries))
            {
                string recommended = Path.Combine(champion, "Recommended");
                if (IsLocalDirectory(recommended)) yield return recommended;
            }

        string global = Path.Combine(config, "Global");
        string globalRecommended = Path.Combine(global, "Recommended");
        if (IsLocalDirectory(global) && IsLocalDirectory(globalRecommended)) yield return globalRecommended;
    }

    private static bool IsLocalDirectory(string path) =>
        Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
}
