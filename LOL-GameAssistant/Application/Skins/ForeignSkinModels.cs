namespace LOL_GameAssistant.Application.Skins;

/// <summary>外服换肤目标解析结果。空目标表示尚未检测到可用安装。</summary>
public sealed record ForeignSkinTarget(string GameDirectory, string ExecutablePath, string Version, bool LooksLikeGlobalClient)
{
    public static readonly ForeignSkinTarget Empty = new("", "", "", false);

    public bool IsValid => GameDirectory.Length > 0 && ExecutablePath.Length > 0;
}

public enum ForeignSkinAvailability
{
    Available,
    GamePathMissing,
    ExecutableMissing
}
