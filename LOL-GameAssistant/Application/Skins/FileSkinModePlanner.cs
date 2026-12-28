namespace LOL_GameAssistant.Application.Skins;

/// <summary>把环境快照映射为按优先级排列的资源来源；纯函数，不触碰磁盘/网络。</summary>
public static class FileSkinModePlanner
{
    public static FileSkinModePlan Create(FileSkinEnvironmentSnapshot env,
        FileSkinModePreference preference = FileSkinModePreference.Auto)
    {
        var sources = new List<FileSkinResourceSource>();
        bool localReady = env.State == FileSkinClientState.Complete && env.VersionMatches && env.ToolsAvailable;
        if (localReady) sources.Add(FileSkinResourceSource.LocalPatch);
        if (env.CompactV2Available) sources.Add(FileSkinResourceSource.CompactV2);
        if (env.OnlineSourceAvailable) sources.Add(FileSkinResourceSource.OnlineFantome);
        if (env.LegacyPackageAvailable || env.SkinLibraryAvailable) sources.Add(FileSkinResourceSource.LegacyV1);

        if (preference != FileSkinModePreference.Auto)
        {
            var preferred = preference switch
            {
                FileSkinModePreference.LocalPatchFirst => FileSkinResourceSource.LocalPatch,
                FileSkinModePreference.OnlineFirst => FileSkinResourceSource.OnlineFantome,
                _ => FileSkinResourceSource.LegacyV1
            };
            if (sources.Remove(preferred)) sources.Insert(0, preferred);
        }

        string summary;
        if (sources.Count == 0)
            summary = env.State == FileSkinClientState.MissingGame
                ? "未找到游戏目录且没有可用资源包，请先选择 Game 目录或安装资源"
                : env.State == FileSkinClientState.Complete
                    ? "本机没有可用的皮肤资源，请安装/导入资源包"
                    : $"{env.StateText}；暂无可回退的皮肤资源";
        else if (sources[0] == FileSkinResourceSource.LocalPatch)
            summary = "优先本机生成/复用已验证皮肤包（无额外下载）";
        else if (sources[0] == FileSkinResourceSource.CompactV2)
            summary = "使用 PLskin v2 紧凑皮肤包，按需还原单条皮肤（无整包下载）";
        else if (sources[0] == FileSkinResourceSource.OnlineFantome)
            summary = env.State == FileSkinClientState.Complete && env.VersionMatches
                ? "本机尚未生成已验证包，按需下载单条皮肤资源"
                : $"{env.StateText}；按需下载单条皮肤资源";
        else
            summary = "使用已安装的完整皮肤资源包";

        return new FileSkinModePlan(env.State, preference, sources, summary);
    }
}
