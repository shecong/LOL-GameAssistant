using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using LOL_GameAssistant.Infrastructure.Settings;

namespace LOL_GameAssistant.Infrastructure.Pengu;

internal sealed record SkinOwnershipHint(int ChampionId, long Until, string[] Marks);
internal sealed record PenguDraftConfiguration(string Session, long Until, bool RuneButton, bool TeamHover, bool Bench, int[] Priority);

public sealed record PenguVisualSettings
{
    public bool Enabled { get; init; } = true;
    public bool ShowBadges { get; init; } = true;
    public bool ShowPlayerStats { get; init; } = true;
    public bool ShowCounters { get; init; } = true;
    public bool UnlockLockedSkins { get; init; } = true;
    public bool WallpaperEnabled { get; init; } = true;
    public bool HideNavigation { get; init; }
    public string TierMode { get; init; } = "auto";
    public string WallpaperUrl { get; init; } = "";
    public string WallpaperName { get; init; } = "";
    public string Revision { get; init; } = "";
    public string RefreshNonce { get; init; } = "";
    public PenguPlayerStatistics? PlayerStatistics { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal SkinOwnershipHint? SkinOwnership { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal PenguDraftConfiguration? Draft { get; init; }
}

/// <summary>Settings live beside the plugin, so the client keeps them when the assistant exits.</summary>
public sealed class PenguVisualSettingsService(Func<string> pluginsDirectory)
{
    internal static readonly object WriteGate = new();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private string Target()
    {
        string target = Path.Combine(pluginsDirectory(), PenguPluginService.PluginId);
        for (DirectoryInfo? item = new(target); item != null; item = item.Parent)
            if (item.Exists && item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("视觉插件目录不能使用目录链接。");
        return target;
    }

    public PenguVisualSettings Read()
    {
        string file = Path.Combine(Target(), "settings.json");
        if (!File.Exists(file)) return new();
        if (new FileInfo(file).Length > 65536) throw new InvalidOperationException("视觉设置文件过大。");
        return JsonSerializer.Deserialize<PenguVisualSettings>(File.ReadAllText(file), Json) ?? new();
    }

    public PenguVisualSettings Save(PenguVisualSettings settings)
    {
        if (!new[] { "auto", "ranked", "aram", "arena", "urf" }.Contains(settings.TierMode))
            throw new InvalidOperationException("请选择有效的英雄评级模式。");
        string url = settings.WallpaperUrl.Trim();
        if (url.Length > 4096) throw new InvalidOperationException("图片链接过长。");
        if (url.Length > 0)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                throw new InvalidOperationException("请输入 http/https 图片直链，或点击选择本地图片。");
            if ((uri.Host == "unsplash.com" || uri.Host.EndsWith(".unsplash.com")) && uri.AbsolutePath.StartsWith("/photos/"))
                throw new InvalidOperationException("这是 Unsplash 作品网页，请使用图片直链，或下载图片后选择本地图片。");
        }
        lock (WriteGate)
        {
            var current = Read();
            var saved = settings with
            {
                Revision = Guid.NewGuid().ToString("N"),
                WallpaperUrl = url,
                PlayerStatistics = current.PlayerStatistics,
                SkinOwnership = current.SkinOwnership,
                Draft = current.Draft
            };
            string target = Target();
            Directory.CreateDirectory(target);
            AtomicWrite(Path.Combine(target, "settings.json"), JsonSerializer.Serialize(saved, Json));
            return saved;
        }
    }

    // 用同一把锁合并选人状态、角标、战绩和用户配置。续期不改变用户设置 revision。
    private bool UpdateRuntimeSettings(Func<JsonObject, bool> update, bool initializeDraft = false)
    {
        lock (WriteGate)
        {
            string target = Target();
            string file = Path.Combine(target, "settings.json");
            JsonObject current;
            if (File.Exists(file))
            {
                if (new FileInfo(file).Length > 65536 || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) ||
                    JsonNode.Parse(File.ReadAllText(file)) is not JsonObject existing) return false;
                current = existing;
            }
            else
            {
                // 新安装的区域插件可能还没有保存过设置。确认是助手插件后只写本局字段。
                if (!initializeDraft || !File.Exists(Path.Combine(target, "index.js"))) return false;
                PenguPluginService.ValidateSource(target);
                current = new JsonObject();
            }
            if (!update(current)) return false;
            string json = current.ToJsonString(Json);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 65536) return false;
            AtomicWrite(file, json);
            return true;
        }
    }

    internal bool PublishSkinOwnership(SkinOwnershipHint? hint, long? expectedUntil = null) =>
        UpdateRuntimeSettings(current =>
        {
            if (hint == null)
                return current["skinOwnership"]?["until"]?.GetValue<long>() == expectedUntil && current.Remove("skinOwnership");
            if (current["enabled"]?.GetValue<bool>() == false || current["unlockLockedSkins"]?.GetValue<bool>() == false)
                return false;
            current["skinOwnership"] = JsonSerializer.SerializeToNode(hint, Json);
            return true;
        });

    internal bool PublishDraft(PenguDraftConfiguration draft, CancellationToken token) =>
        UpdateRuntimeSettings(current =>
        {
            if (token.IsCancellationRequested || current["enabled"]?.GetValue<bool>() == false ||
                !File.Exists(Path.Combine(Target(), "index.js"))) return false;
            current["draft"] = JsonSerializer.SerializeToNode(draft, Json);
            return true;
        }, initializeDraft: true);

    // 退出选人/切换区域时，迟到的清理不能删除下一局已经发布的入口。
    internal void ClearDraft(string session) =>
        UpdateRuntimeSettings(current => current["draft"]?["session"]?.GetValue<string>() == session && current.Remove("draft"));

    public void PublishStatistics(PenguPlayerStatistics? statistics)
    {
        if (string.IsNullOrWhiteSpace(pluginsDirectory())) return;
        lock (WriteGate)
        {
            string target = Target();
            // Runtime results do not install a plugin or turn its visual options on.
            if (!File.Exists(Path.Combine(target, "settings.json")) &&
                !File.Exists(Path.Combine(target, "index.js")) &&
                !File.Exists(Path.Combine(target, "index.js.disabled"))) return;
            var saved = Read() with { PlayerStatistics = statistics };
            AtomicWrite(Path.Combine(target, "settings.json"), JsonSerializer.Serialize(saved, Json));
        }
    }

    public PenguVisualSettings ImportWallpaper(string source, PenguVisualSettings settings)
    {
        using var stream = File.OpenRead(source);
        using var normalized = WallpaperFiles.Decode(stream);
        using var output = new MemoryStream();
        normalized.Save(output, System.Drawing.Imaging.ImageFormat.Png);
        byte[] bytes = output.ToArray();
        string name = "wallpaper-" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ".png";
        string target = Target();
        Directory.CreateDirectory(target);
        string destination = Path.Combine(target, name);
        if (!File.Exists(destination)) File.WriteAllBytes(destination, bytes);
        return settings with { WallpaperUrl = $"https://plugins/{PenguPluginService.PluginId}/{name}", WallpaperName = Path.GetFileName(source) };
    }

    private static void AtomicWrite(string file, string value)
    {
        if (File.Exists(file) && File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("设置文件不能使用文件链接。");
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, value); File.Move(temp, file, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
