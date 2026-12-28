using System.Text.Json;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;

namespace LOL_GameAssistant.Infrastructure.Skins;

internal static class FileSkinQualities
{
    private static readonly Lazy<Dictionary<int, SkinQuality>> ById = new(() =>
    {
        using var stream = typeof(FileSkinQualities).Assembly.GetManifestResourceStream("LOL_GameAssistant.Resources.FileSkinQualities.json")
            ?? throw new InvalidOperationException("缺少文件皮肤品质资源");
        using var document = JsonDocument.Parse(stream);
        var groups = document.RootElement.GetProperty("qualities").Deserialize<Dictionary<SkinQuality, int[]>>()
            ?? throw new InvalidDataException("文件皮肤品质资源无效");
        return groups
            .SelectMany(group => group.Value.Select(id => (Id: id, Quality: group.Key)))
            .ToDictionary(item => item.Id, item => item.Quality);
    });

    // Variants may use a parent SkinId or be packaged directly under their own ID.
    public static SkinQuality Get(CslolSkinEntry entry) => ById.Value.GetValueOrDefault(entry.SkinId);
}
