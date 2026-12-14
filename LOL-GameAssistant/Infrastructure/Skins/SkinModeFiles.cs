namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>插件写下的 random/historic 模式文件（modes.json），UI 开关切换时清理，避免覆盖设置。</summary>
public static class SkinModeFiles
{
    public static void Clear()
    {
        string? active = LOL_GameAssistant.Infrastructure.Pengu.PenguRegionalLoaders.ActivePluginsDirectory();
        if (!string.IsNullOrWhiteSpace(active))
            TryDelete(Path.Combine(active, "lol-game-assistant-visuals", "modes.json"));
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "PenguLoader");
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (string file in Directory.GetFiles(root, "modes.json", SearchOption.AllDirectories))
                TryDelete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
