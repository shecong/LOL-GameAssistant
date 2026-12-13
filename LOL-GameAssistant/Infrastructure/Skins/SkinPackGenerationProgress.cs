using System.Text.Json;
using System.Text.Json.Serialization;

namespace LOL_GameAssistant.Infrastructure.Skins;

public sealed record SkinPackGenerationProgress
{
    public const string Prefix = "@@SKINPACK_PROGRESS@@";
    public string Stage { get; init; } = "running";
    public string Champion { get; init; } = "";
    public string OutputDirectory { get; init; } = "";
    public int ChampionsCompleted { get; init; }
    public int ChampionsTotal { get; init; }
    public int SkinTotal { get; init; }
    public int SkinGenerated { get; init; }
    public int SkinExisting { get; init; }
    public int SkinSkipped { get; init; }
    // Subsets of skipped rows, never additional processed items.
    public int Native { get; init; }
    public int Aliases { get; init; }
    public int Variants { get; init; }
    public int SkinFailed { get; init; }
    public int ChromaTotal { get; init; }
    public int ChromaGenerated { get; init; }
    public int ChromaExisting { get; init; }
    public int ChromaSkipped { get; init; }
    public int ChromaFailed { get; init; }
    [JsonIgnore] public int SkinsProcessed => SkinGenerated + SkinExisting + SkinSkipped + SkinFailed;
    [JsonIgnore] public int ChromasProcessed => ChromaGenerated + ChromaExisting + ChromaSkipped + ChromaFailed;
    [JsonIgnore] public int Processed => SkinsProcessed + ChromasProcessed;
    [JsonIgnore] public int Total => SkinTotal + ChromaTotal;

    internal static SkinPackGenerationProgress? Parse(string line)
    {
        if (!line.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            var value = JsonSerializer.Deserialize<SkinPackGenerationProgress>(line[Prefix.Length..],
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (value == null || new[] { value.ChampionsCompleted, value.ChampionsTotal, value.SkinTotal,
                value.Native, value.Aliases, value.Variants, value.SkinGenerated, value.SkinExisting, value.SkinSkipped, value.SkinFailed, value.ChromaTotal,
                value.ChromaGenerated, value.ChromaExisting, value.ChromaSkipped, value.ChromaFailed }.Any(n => n < 0)) return null;
            if ((long)value.Native + value.Aliases > value.SkinSkipped || value.Variants > value.ChromaSkipped ||
                (long)value.SkinGenerated + value.SkinExisting + value.SkinSkipped + value.SkinFailed > value.SkinTotal ||
                (long)value.ChromaGenerated + value.ChromaExisting + value.ChromaSkipped + value.ChromaFailed > value.ChromaTotal ||
                (long)value.SkinTotal + value.ChromaTotal > int.MaxValue || value.ChampionsCompleted > value.ChampionsTotal) return null;
            return value;
        }
        catch (JsonException) { return null; }
    }
}
