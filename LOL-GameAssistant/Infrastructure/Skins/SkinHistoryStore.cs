using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>每个英雄上次成功应用的皮肤/炫彩（Rose HistoricMode 的存储等价）。</summary>
public sealed record SkinHistoryEntry(int SkinId, int ChromaId, DateTimeOffset AppliedAt);

public sealed class SkinHistoryStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _sync = new();
    private Dictionary<string, SkinHistoryEntry>? _cache;

    public SkinHistoryEntry? TryGet(int championId)
    {
        if (championId <= 0) return null;
        lock (_sync)
        {
            var map = Load();
            return map.TryGetValue(Key(championId), out var entry) ? entry : null;
        }
    }

    public void Set(int championId, int skinId, int chromaId)
    {
        if (championId <= 0 || skinId <= 0) return;
        lock (_sync)
        {
            var map = Load();
            map[Key(championId)] = new SkinHistoryEntry(skinId, chromaId, DateTimeOffset.Now);
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(path, JsonSerializer.Serialize(map, Json));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private Dictionary<string, SkinHistoryEntry> Load()
    {
        if (_cache is not null) return _cache;
        try
        {
            if (File.Exists(path))
                _cache = JsonSerializer.Deserialize<Dictionary<string, SkinHistoryEntry>>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
        }
        return _cache ??= new Dictionary<string, SkinHistoryEntry>();
    }

    private static string Key(int championId) => championId.ToString();
}
