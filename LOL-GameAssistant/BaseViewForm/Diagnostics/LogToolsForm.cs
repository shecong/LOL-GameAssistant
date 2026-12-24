using LOL_GameAssistant.Helper;
using Panel = AntdUI.Panel;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>日志、运行诊断与流量监控共用导航。</summary>
internal sealed class LogToolsForm : UserControl, IThemeAware
{
    private readonly AntdUI.Segmented _navigation = new()
    {
        Dock = DockStyle.Left,
        Width = 200,
        Vertical = true,
        Full = false,
        SelectIndex = 0,
        Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold)
    };

    private readonly Panel _content = new() { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };

    public LogToolsForm(InfoMsgForm messages, Func<Control> diagnostics)
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(12);
        _navigation.Items.Add(new AntdUI.SegmentedItem { Text = "运行日志" });
        _navigation.Items.Add(new AntdUI.SegmentedItem { Text = "运行诊断" });
        _navigation.Items.Add(new AntdUI.SegmentedItem { Text = "流量监控" });
        messages.Dock = DockStyle.Fill;
        _content.Controls.Add(messages);
        Control? diagnosticPage = null;
        Control? trafficPage = null;
        _navigation.SelectIndexChanged += (_, e) =>
        {
            if (e.Value == 1 && diagnosticPage == null)
            {
                diagnosticPage = new DeferredPageHost(diagnostics) { Dock = DockStyle.Fill };
                _content.Controls.Add(diagnosticPage);
            }
            if (e.Value == 2 && trafficPage == null)
            {
                trafficPage = new TrafficMonitorForm { Dock = DockStyle.Fill };
                _content.Controls.Add(trafficPage);
            }
            if (trafficPage != null) trafficPage.Visible = e.Value == 2;
            messages.Visible = e.Value == 0;
            if (diagnosticPage != null) diagnosticPage.Visible = e.Value == 1;
        };
        Controls.Add(_content);
        Controls.Add(_navigation);
        ClientSizeChanged += (_, _) => LayoutNavigation();
        DpiChangedAfterParent += (_, _) => LayoutNavigation();
        LayoutNavigation();
        UiTheme.Apply(this);
    }

    private void LayoutNavigation()
    {
        int width = WindowLayout.LogicalWidth(this);
        bool horizontal = width < 1000;
        int extent = WindowLayout.Px(this, horizontal ? 44 : width < 1240 ? 168 : 200);
        if (_navigation.Vertical != horizontal &&
            (horizontal ? _navigation.Height : _navigation.Width) == extent) return;
        SuspendLayout();
        try
        {
            _navigation.Vertical = !horizontal;
            _navigation.Full = horizontal;
            _navigation.Dock = horizontal ? DockStyle.Top : DockStyle.Left;
            if (horizontal) _navigation.Height = extent;
            else _navigation.Width = extent;
            _content.Padding = horizontal ? new Padding(0, WindowLayout.Px(this, 6), 0, 0)
                : new Padding(WindowLayout.Px(this, 12), 0, 0, 0);
        }
        finally { ResumeLayout(true); }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = _content.BackColor = palette.Surface;
        _navigation.BackColor = palette.SurfaceRaised;
        _navigation.ForeColor = palette.TextPrimary;
    }
}
