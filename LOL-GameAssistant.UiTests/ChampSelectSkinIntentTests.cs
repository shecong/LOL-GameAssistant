using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class ChampSelectSkinIntentTests
{
    private static ChampSelectSession Session(int champion, int skin, int chroma = 0, int local = 2, long game = 1) => new()
    {
        GameId = game,
        LocalPlayerCellId = local,
        MyTeam =
        [
            new ChampSelectTeamMember { CellId = 1, ChampionId = 35, SelectedSkinId = 35071 },
            new ChampSelectTeamMember
            {
                CellId = local, ChampionId = champion, SelectedSkinId = skin, SelectedChromaId = chroma,
            },
        ],
    };

    [Fact]
    public void ReadsLocalPlayerSelection()
    {
        ChampSelectSkinState? state = ChampSelectSkinReader.FromSession(Session(266, 266007, 266040, game: 42));
        Assert.Equal(new ChampSelectSkinState(42, 266, 266007, 266040), state);
    }

    [Fact]
    public void FallsBackToPickIntentBeforeChampionLock()
    {
        var session = Session(0, 266007);
        session.MyTeam[1].ChampionPickIntent = 266;
        Assert.Equal(266, ChampSelectSkinReader.FromSession(session)?.ChampionId);
    }

    [Fact]
    public void IgnoresTeammatesAndUnselectedSkins()
    {
        var missingLocal = Session(35, 35071);
        missingLocal.LocalPlayerCellId = 5; // 5 不在 myTeam 里，只能看到队友的选择
        Assert.Null(ChampSelectSkinReader.FromSession(missingLocal));
        Assert.Null(ChampSelectSkinReader.FromSession(Session(266, 0)));
        Assert.Null(ChampSelectSkinReader.FromSession(null));
    }

    [Fact]
    public void WatcherSeedsBaselineWithoutEmitting()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start.AddSeconds(2)));
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 0), start.AddSeconds(1)));
    }

    [Fact]
    public void WatcherReportsSkinClickAfterSettleWindow()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));

        ChampSelectSkinState? clicked =
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 0), start.AddSeconds(3));

        Assert.Equal(266007, clicked?.SkinId);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 0), start.AddSeconds(3.2)));
    }

    [Fact]
    public void WatcherAbsorbsChampionAutoSelection()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));

        // 换英雄时客户端会回填上次皮肤，这段不算点击。
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 103, 103001, 0), start.AddSeconds(2)));
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 103, 103002, 0), start.AddSeconds(2.4)));

        Assert.Equal(103016,
            watcher.Observe(1, new ChampSelectSkinState(1, 103, 103016, 0), start.AddSeconds(6))?.SkinId);
    }

    [Fact]
    public void WatcherReportsChromaOnlyChange()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 266040), start));

        Assert.Equal(new ChampSelectSkinState(1, 266, 266007, 266049),
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 266049), start.AddSeconds(4)));
    }

    [Fact]
    public void WatcherRebaselinesWhenSessionEpochChanges()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));

        // 离开选人再回来：同名英雄也要重新做基线。
        Assert.Null(watcher.Observe(2, new ChampSelectSkinState(2, 266, 266007, 0), start.AddSeconds(10)));
        Assert.Null(watcher.Observe(2, new ChampSelectSkinState(2, 266, 266007, 0), start.AddSeconds(12)));
        Assert.Equal(266016,
            watcher.Observe(2, new ChampSelectSkinState(2, 266, 266016, 0), start.AddSeconds(14))?.SkinId);
    }

    [Fact]
    public void WatcherSuppressesServerRevertOfUnownedSkin()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));

        Assert.Equal(266007,
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 0), start.AddSeconds(2))?.SkinId);
        // 未拥有皮肤被服务器回退到点击前的稳定值：不是新点击。
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start.AddSeconds(2.3)));
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start.AddSeconds(5)));

        // 窗口结束后再点同一个皮肤必须重新产生意图。
        Assert.Equal(266007,
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 0), start.AddSeconds(9))?.SkinId);
    }

    [Fact]
    public void WatcherKeepsSecondClickWhileRevertWindowIsOpen()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));

        Assert.Equal(266007,
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266007, 0), start.AddSeconds(2))?.SkinId);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start.AddSeconds(2.3)));
        Assert.Equal(266016,
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266016, 0), start.AddSeconds(3))?.SkinId);
    }

    [Fact]
    public void WatcherUsesAcceptedSelectionAsNextRevertBase()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));

        // 拥有皮肤的点击会被客户端保留，稳定后成为新的回退基准。
        Assert.Equal(266001,
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266001, 0), start.AddSeconds(2))?.SkinId);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266001, 0), start.AddSeconds(6)));

        Assert.Equal(266016,
            watcher.Observe(1, new ChampSelectSkinState(1, 266, 266016, 0), start.AddSeconds(7))?.SkinId);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266001, 0), start.AddSeconds(7.3)));
    }

    [Fact]
    public void WatcherResetsWhenSessionEnds()
    {
        var watcher = new ChampSelectSkinWatcher();
        var start = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(watcher.Observe(1, new ChampSelectSkinState(1, 266, 266000, 0), start));
        Assert.Null(watcher.Observe(1, null, start.AddSeconds(2)));
        Assert.Null(watcher.Observe(2, new ChampSelectSkinState(3, 266, 266030, 0), start.AddSeconds(30)));
        Assert.Equal(266031,
            watcher.Observe(2, new ChampSelectSkinState(3, 266, 266031, 0), start.AddSeconds(40))?.SkinId);
    }
}
