namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>保留旧版公开数据类型。</summary>
public sealed record SkinHistoryEntry(int SkinId, int ChromaId, DateTimeOffset AppliedAt);

/// <summary>仅兼容旧调用方，已停止读取和保存选人历史。</summary>
public sealed class SkinHistoryStore
{
    public SkinHistoryStore(string path) { }
    public SkinHistoryEntry? TryGet(int championId) => null;
    public void Set(int championId, int skinId, int chromaId) { }
}
