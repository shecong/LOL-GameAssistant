using LOL_GameAssistant.Application.Files;
using LOL_GameAssistant.Infrastructure.GameData;
using LOL_GameAssistant.LoLApi;

namespace LOL_GameAssistant.Infrastructure.Files;

internal sealed class LocalCacheManagementService(string? root = null,
    IReadOnlyList<(Func<(int Entries, long Bytes)> Measure, Action Clear)>? matchCaches = null,
    string? appDataRoot = null, string? installRoot = null) : ILocalCacheManagementService
{
    private readonly string _root = Normalize(root ?? LocalDataCache<string>.Root);
    private readonly string _appDataRoot = Normalize(appDataRoot ?? root ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOL-GameAssistant"));
    private readonly string? _installRoot = installRoot is not null ? Normalize(installRoot)
        : root is null && appDataRoot is null
            ? Normalize(LOL_GameAssistant.Infrastructure.Skins.RuntimeIdentity.InstallRoot) : null;

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public Task<IReadOnlyList<LocalCacheUsage>> GetUsageAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<LocalCacheUsage>>(() =>
        {
            var result = new List<LocalCacheUsage>();
            foreach (var (category, name, folder) in new[] {
                (LocalCacheCategory.GameAssets, "游戏图标与名称", "assets"),
                (LocalCacheCategory.OpggBuilds, "OP.GG 符文装备方案", "builds") })
            {
                cancellationToken.ThrowIfCancellationRequested();
                string directory = Path.Combine(_root, folder);
                var disk = CacheFiles.Measure(directory, cancellationToken);
                var memory = LocalCacheRegistry.Find(directory).Select(store => store.MeasureMemory()).ToArray();
                result.Add(new(category, name, directory, disk.Bytes, disk.Files,
                    memory.Sum(value => value.Bytes), memory.Sum(value => value.Entries), disk.Errors));
            }
            var matches = Game_Api.MeasureGameDetailCache();
            var additional = (matchCaches ?? []).Select(cache => cache.Measure()).ToArray();
            string playerDirectory = Path.Combine(_root, "player-data");
            var playerDisk = CacheFiles.Measure(playerDirectory, cancellationToken);
            var playerMemory = LocalCacheRegistry.Find(playerDirectory).Select(store => store.MeasureMemory()).ToArray();
            result.Add(new(LocalCacheCategory.MatchDetails, "对局战绩与玩家资料", playerDirectory, playerDisk.Bytes, playerDisk.Files,
                matches.Bytes + additional.Sum(cache => cache.Bytes) + playerMemory.Sum(cache => cache.Bytes),
                matches.Entries + additional.Sum(cache => cache.Entries) + playerMemory.Sum(cache => cache.Entries), playerDisk.Errors));
            var augments = AugmentCatalog.MeasureIconCache();
            result.Add(new(LocalCacheCategory.AugmentIcons, "强化图标", "仅内存，退出助手后释放", 0, 0, augments.Bytes, augments.Entries));
            LocalResourceInventory.AppendUsage(result, _appDataRoot, _root, _installRoot, cancellationToken);
            return result;
        }, cancellationToken);

    public Task<LocalCacheClearResult> ClearAsync(LocalCacheCategory category, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (category == LocalCacheCategory.MatchDetails)
            {
                Game_Api.ClearGameDetailCache();
                foreach (var cache in matchCaches ?? []) cache.Clear();
            }
            if (category == LocalCacheCategory.AugmentIcons)
            {
                AugmentCatalog.ClearIconCache();
                return new LocalCacheClearResult(0, 0, "强化图标缓存已清除。");
            }
            string folder = category switch
            {
                LocalCacheCategory.GameAssets => "assets",
                LocalCacheCategory.OpggBuilds => "builds",
                LocalCacheCategory.MatchDetails => "player-data",
                _ when Enum.IsDefined(category) => throw new InvalidOperationException("此类资源仅统计，不支持在此页清理。"),
                _ => throw new ArgumentOutOfRangeException(nameof(category))
            };
            string directory = Path.Combine(_root, folder);
            CacheFiles.ValidateRoot(directory);
            // 先使已启动的共享请求过期，避免清除后迟到的下载写回旧缓存。
            int errors = 0;
            var before = CacheFiles.Measure(directory, cancellationToken);
            foreach (var store in LocalCacheRegistry.Find(directory))
            {
                try { store.Clear(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors++; }
            }
            var remaining = CacheFiles.Clear(directory, cancellationToken);
            errors = Math.Max(errors, remaining.Errors);
            var after = CacheFiles.Measure(directory, cancellationToken);
            return new LocalCacheClearResult(Math.Max(0, before.Files - after.Files), errors,
                errors == 0 ? "本地缓存已清除，后续使用时会重新获取。" : $"部分缓存已清除，{errors} 项因占用、权限或链接未能清理。");
        }, cancellationToken);
}
