using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Helper;
using System.ComponentModel;
using System.ComponentModel.Design;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class WinFormsDesignerTests
{
    [Fact]
    public void DesignerCanCreateTheSharedWindowBase() => MatchListScrollingTests.OnUiThread(() =>
    {
        Assert.Equal(typeof(BorderlessAntdWindow), typeof(GameMain).BaseType);
        Assert.Equal(typeof(BorderlessAntdWindow), typeof(MatchDetailForm).BaseType);
        using var surface = new DesignSurface(typeof(BorderlessAntdWindow));
        Assert.Empty(surface.LoadErrors);
        var host = Assert.IsAssignableFrom<IDesignerHost>(surface.GetService(typeof(IDesignerHost)));
        var window = Assert.IsType<BorderlessAntdWindow>(host.RootComponent);
        Assert.True(UiDesignMode.IsActive(window));
        Assert.NotNull(surface.View);
    });

    [Fact]
    public void PageDesignerCanCreateCustomControls() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var surface = new DesignSurface(typeof(UserControl));
        Assert.Empty(surface.LoadErrors);
        var host = Assert.IsAssignableFrom<IDesignerHost>(surface.GetService(typeof(IDesignerHost)));
        var page = Assert.IsType<UserControl>(host.RootComponent);
        Type[] controlTypes = [typeof(GradientPanel), typeof(RoundPictureBox), typeof(PulseDot),
            typeof(MatchScrollPanel), typeof(MatchFlowPanel)];
        foreach (Type type in controlTypes)
        {
            var control = Assert.IsAssignableFrom<Control>(host.CreateComponent(type));
            page.Controls.Add(control);
            Assert.True(UiDesignMode.IsActive(control), type.FullName);
        }
        Assert.NotNull(surface.View);
    });

    [Fact]
    public void FormResourcesStillResolveByType()
    {
        Type[] types = [typeof(GameMain), typeof(AboutForm), typeof(BackupPreviewForm), typeof(BattleQueryForm),
            typeof(DiagnosticsForm), typeof(HomeForm), typeof(InfoMsgForm), typeof(LiveGameForm),
            typeof(LivePlayerForm), typeof(MatchDetailForm), typeof(RecentMatchRow), typeof(RecordForm), typeof(SettingForm)];
        var names = typeof(GameMain).Assembly.GetManifestResourceNames();
        foreach (Type type in types)
            Assert.Contains(type.FullName + ".resources", names);
        var resources = new ComponentResourceManager(typeof(GameMain));
        Assert.NotEmpty(resources.GetString("tab0_grid1.Text")!);
    }
}
