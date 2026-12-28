using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant;

public partial class GameMain
{
    // 仅登记可独立重建的页。设置编辑器、下载任务、游戏服务及快捷键的宿主常驻。
    private readonly List<DeferredPageHost> _releasablePages = [];
    private BattleQueryForm.SearchDraft? _lastSearch;

    private DeferredPageHost ReleasablePage(Func<Control> create, Func<Control, bool> prepareRelease)
    {
        var host = new DeferredPageHost(create, prepareRelease);
        host.SetIdleRelease(!HighPerformanceEnabled);
        _releasablePages.Add(host);
        return host;
    }

    private BattleQueryForm CreateBattleQueryPage()
    {
        var page = new BattleQueryForm();
        if (_lastSearch != null) page.RestoreSearchDraft(_lastSearch);
        _lastSearch = null;
        return page;
    }

    private bool ReleaseBattleQueryPage(Control page)
    {
        if (page is not BattleQueryForm { CanReleaseWhenIdle: true } query) return false;
        _lastSearch = query.CaptureSearchDraft();
        _battleQueryForm = null;
        return true;
    }
}
