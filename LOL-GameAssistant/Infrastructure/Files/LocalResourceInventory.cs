using LOL_GameAssistant.Application.Files;

namespace LOL_GameAssistant.Infrastructure.Files;

/// <summary>统计其他助手数据；不把组件、用户数据或未知文件当作可安全删除的缓存。</summary>
internal static class LocalResourceInventory
{
    private static readonly (LocalCacheCategory Category, string Name, string Location)[] Groups =
    [
        (LocalCacheCategory.SkinResources, "文件皮肤资源与皮肤包", "FileSkinResources · Cslol · ResourceSkins"),
        (LocalCacheCategory.SkinArtwork, "皮肤预览图", "Cslol/artwork"),
        (LocalCacheCategory.AugmentCatalog, "强化对照表与修正", "mayhem-augments-cache.json · augment-corrections.json"),
        (LocalCacheCategory.PenguResources, "Pengu 组件、备份与壁纸", "PenguLoader · PenguPluginBackups · wallpapers"),
        (LocalCacheCategory.OverlayRuntime, "游戏覆盖层与 SkinCore", "GameOverlay · SkinCore"),
        (LocalCacheCategory.Logs, "诊断日志", "diagnostics.log*"),
        (LocalCacheCategory.UserData, "账户、收藏、个人记录与备份", "配置快照、收藏、排位记录等"),
        (LocalCacheCategory.OtherAppData, "其他助手数据", "未单独分类的文件")
    ];

    internal static void AppendUsage(List<LocalCacheUsage> result, string appDataRoot, string cacheRoot,
        string? installRoot, CancellationToken token)
    {
        var totals = new Dictionary<LocalCacheCategory, (long Bytes, int Files, int Errors)>();
        var alreadyCounted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(cacheRoot, "assets"), Path.Combine(cacheRoot, "builds"), Path.Combine(cacheRoot, "player-data")
        };
        CacheFiles.MeasureEach(appDataRoot, token, (path, bytes) => Add(path, bytes, 1, 0),
            path => Add(path, 0, 0, 1), path => alreadyCounted.Contains(path) || IsBaseSetting(Relative(path)));

        foreach (var (category, name, location) in Groups)
        {
            var (bytes, files, errors) = totals.GetValueOrDefault(category);
            result.Add(new(category, name, $"{appDataRoot}  ·  {location}", bytes, files, 0, 0, errors, CanClear: false));
        }

        if (installRoot is not null && !string.Equals(installRoot, appDataRoot, StringComparison.OrdinalIgnoreCase))
            AppendInstallUsage(result, installRoot, token);

        string Relative(string path) => Path.GetRelativePath(appDataRoot, path);

        void Add(string path, long bytes, int files, int errors)
        {
            var category = Classify(Relative(path));
            var old = totals.GetValueOrDefault(category);
            totals[category] = (old.Bytes + bytes, old.Files + files, old.Errors + errors);
        }
    }

    private static void AppendInstallUsage(List<LocalCacheUsage> result, string root, CancellationToken token)
    {
        (LocalCacheCategory Category, string Name, string[] Entries)[] groups =
        [
            (LocalCacheCategory.UpdatePackages, "助手更新包与暂存", [".update"]),
            (LocalCacheCategory.InstallData, "安装目录中的备份、旧收藏和日志", ["game-settings-backups", "favorites.json", "ranked_debug.log"]),
            (LocalCacheCategory.BundledResources, "随助手安装的资源和工具", ["Data", "Resources", "Tools"])
        ];
        var categories = groups.SelectMany(group => group.Entries.Select(name => (name, group.Category)))
            .ToDictionary(entry => entry.name, entry => entry.Category, StringComparer.OrdinalIgnoreCase);
        var totals = new Dictionary<LocalCacheCategory, (long Bytes, int Files, int Errors)>();
        CacheFiles.MeasureEach(root, token, (path, size) => Add(path, size, 1, 0), path => Add(path, 0, 0, 1),
            path => !categories.ContainsKey(FirstSegment(path)));
        foreach (var (category, name, entries) in groups)
        {
            var (bytes, files, errors) = totals.GetValueOrDefault(category);
            result.Add(new(category, name, $"{root}  ·  {string.Join(" · ", entries)}", bytes, files, 0, 0, errors, CanClear: false));
        }

        string FirstSegment(string path) => Path.GetRelativePath(root, path).Split(['\\', '/'], 2)[0];

        void Add(string path, long bytes, int files, int errors)
        {
            // If the installation root itself is unreadable, show it on the first installation row.
            var category = categories.GetValueOrDefault(FirstSegment(path), LocalCacheCategory.UpdatePackages);
            var old = totals.GetValueOrDefault(category);
            totals[category] = (old.Bytes + bytes, old.Files + files, old.Errors + errors);
        }
    }

    private static bool IsBaseSetting(string relative) =>
        relative.Equals("settings.json", StringComparison.OrdinalIgnoreCase) ||
        relative.Equals("settings.json.bak", StringComparison.OrdinalIgnoreCase) ||
        (relative.IndexOfAny(['\\', '/']) < 0 && relative.StartsWith("settings.json.", StringComparison.OrdinalIgnoreCase)
            && relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

    private static LocalCacheCategory Classify(string relative)
    {
        string[] parts = relative.ToLowerInvariant().Split(['\\', '/'], 3);
        return parts[0] switch
        {
            "cslol" when parts.Length > 1 && parts[1] == "artwork" => LocalCacheCategory.SkinArtwork,
            "fileskinresources" or "resourceskins" or "cslol" => LocalCacheCategory.SkinResources,
            "mayhem-augments-cache.json" or "augment-corrections.json" => LocalCacheCategory.AugmentCatalog,
            "penguloader" or "pengupluginbackups" or "wallpapers" => LocalCacheCategory.PenguResources,
            "gameoverlay" or "skincore" => LocalCacheCategory.OverlayRuntime,
            var name when name.StartsWith("diagnostics.log", StringComparison.Ordinal) => LocalCacheCategory.Logs,
            "configuration-snapshots" or "favorites.json" or "tcls-accounts.json" or "experience" or
                "ranked-lp.json" or "ranked-lp.json.pending" => LocalCacheCategory.UserData,
            _ => LocalCacheCategory.OtherAppData
        };
    }
}
