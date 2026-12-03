using LOL_GameAssistant.Entity;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// 选人页本地玩家当前的皮肤选择快照。只描述 LCU 会话事实，
/// 不依赖 Pengu 插件的 DOM 或请求钩子，客户端界面改版后仍然成立。
/// </summary>
internal readonly record struct ChampSelectSkinState(long GameId, int ChampionId, int SkinId, int ChromaId)
{
    internal string SelectionKey => $"{ChampionId}:{SkinId}:{ChromaId}";
}

internal static class ChampSelectSkinReader
{
    /// <summary>从 LCU 选人会话里取本地玩家的 championId + selectedSkinId。</summary>
    internal static ChampSelectSkinState? FromSession(ChampSelectSession? session)
    {
        if (session is null || session.LocalPlayerCellId < 0) return null;
        ChampSelectTeamMember? member = session.MyTeam?
            .FirstOrDefault(item => item.CellId == session.LocalPlayerCellId);
        if (member is null) return null;
        // 未锁定英雄时只有 pickIntent；锁定后 championId 才有值。
        int championId = member.ChampionId > 0 ? member.ChampionId : member.ChampionPickIntent;
        if (championId <= 0 || member.SelectedSkinId <= 0) return null;
        return new ChampSelectSkinState(session.GameId, championId, member.SelectedSkinId,
            Math.Max(0, member.SelectedChromaId));
    }
}

/// <summary>
/// 把选人会话的连续快照收敛成“用户点了一下皮肤”这一个事实。
///
/// 选人页有两类会自动改变 selectedSkinId 的事件：
/// 1. 锁定英雄时客户端回填上次使用的皮肤；
/// 2. 点到未拥有皮肤后服务器把它回退到上一次的有效选择。
/// 两者都不是用户点击。因此每个 (对局, 英雄) 组合先做基线并留一个稳定窗口，
/// 之后只有“离开当前稳定值”的变化才算意图；回退到稳定值的事件会被吞掉。
/// 这样一次点击（瞬时值 + 回退）恰好产生一次意图。
/// </summary>
internal sealed class ChampSelectSkinWatcher
{
    internal static readonly TimeSpan SettleWindow = TimeSpan.FromMilliseconds(1200);
    internal static readonly TimeSpan RevertWindow = TimeSpan.FromSeconds(3);

    private long _epoch = long.MinValue;
    private bool _seeded;
    private string _sessionKey = "";
    private int _skinId;
    private int _chromaId;
    private DateTime _settleUntil = DateTime.MinValue;
    private int _stableSkinId;
    private int _stableChromaId;
    private DateTime _lastEmitAt = DateTime.MinValue;

    internal ChampSelectSkinState? Observe(long epoch, ChampSelectSkinState? state, DateTime nowUtc)
    {
        if (epoch != _epoch)
        {
            _epoch = epoch;
            Reset();
        }
        if (state is not { } value)
        {
            Reset();
            return null;
        }
        string key = $"{value.GameId}:{value.ChampionId}";
        if (!_seeded || !string.Equals(key, _sessionKey, StringComparison.Ordinal))
        {
            Seed(key, value, nowUtc);
            return null;
        }
        bool unchanged = value.SkinId == _skinId && value.ChromaId == _chromaId;
        if (unchanged)
        {
            // 值稳定超过回退窗口：它成为下一次回退的基准（拥有皮肤的点击不会回退）。
            if (nowUtc - _lastEmitAt >= RevertWindow)
            {
                _stableSkinId = value.SkinId;
                _stableChromaId = value.ChromaId;
            }
            return null;
        }
        if (nowUtc < _settleUntil)
        {
            // 换英雄后的自动回填只更新基线，不产生意图。
            _skinId = value.SkinId;
            _chromaId = value.ChromaId;
            return null;
        }
        if (value.SkinId == _stableSkinId && value.ChromaId == _stableChromaId &&
            nowUtc - _lastEmitAt < RevertWindow)
        {
            // 未拥有皮肤的服务器回退：回到点击前的稳定值，不是新点击。
            _skinId = value.SkinId;
            _chromaId = value.ChromaId;
            return null;
        }
        _skinId = value.SkinId;
        _chromaId = value.ChromaId;
        _lastEmitAt = nowUtc;
        return value;
    }

    private void Seed(string key, ChampSelectSkinState value, DateTime nowUtc)
    {
        _seeded = true;
        _sessionKey = key;
        _skinId = value.SkinId;
        _chromaId = value.ChromaId;
        _stableSkinId = value.SkinId;
        _stableChromaId = value.ChromaId;
        _settleUntil = nowUtc + SettleWindow;
        _lastEmitAt = DateTime.MinValue;
    }

    private void Reset()
    {
        _seeded = false;
        _sessionKey = "";
        _skinId = 0;
        _chromaId = 0;
        _stableSkinId = 0;
        _stableChromaId = 0;
        _settleUntil = DateTime.MinValue;
        _lastEmitAt = DateTime.MinValue;
    }
}
