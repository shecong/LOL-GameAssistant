namespace LOL_GameAssistant.Helper;

/// <summary>先绘制当前主题的等待内容，再在首次打开页面时创建控件。</summary>
internal sealed class DeferredPageHost : UserControl, IThemeAware
{
    private readonly Func<Control> _factory;
    private readonly Func<Control, bool>? _prepareRelease;
    private const int LoadDelayMs = 35;
    private const int IdleReleaseMs = 5 * 60 * 1000;
    private readonly System.Windows.Forms.Timer _timer = new();

    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        Text = "正在加载页面…",
        AutoEllipsis = true
    };

    private readonly Button _retry = new() { Dock = DockStyle.Bottom, Height = 40, Text = "重新加载", Visible = false };
    private Control? _page;
    private bool _releaseWhenIdle;
    private bool _loading;
    private readonly List<AntdUI.Tabs> _tabOwners = [];

    internal DeferredPageHost(Func<Control> factory, Func<Control, bool>? prepareRelease = null)
    {
        _factory = factory;
        _prepareRelease = prepareRelease;
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        Controls.Add(_status);
        Controls.Add(_retry);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (_page == null) LoadPage();
            else ReleaseIdlePage();
        };
        _retry.Click += (_, _) =>
        {
            _retry.Visible = false;
            _status.Text = UiLanguage.T("正在加载页面…");
            ScheduleLoad();
        };
        ApplyTheme(UiTheme.Palette);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        BindTabSelection();
        ScheduleLoad();
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        BindTabSelection();
        ScheduleLoad();
    }

    private void BindTabSelection()
    {
        foreach (var tabs in _tabOwners) tabs.SelectedIndexChanged -= TabSelectionChanged;
        _tabOwners.Clear();
        for (Control? ancestor = Parent; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor is AntdUI.Tabs tabs)
            {
                _tabOwners.Add(tabs);
                tabs.SelectedIndexChanged += TabSelectionChanged;
            }
    }

    private void TabSelectionChanged(object? sender, EventArgs args)
    {
        ScheduleLoad();
    }

    private bool IsSelectedPage()
    {
        // AntdUI moves inactive pages outside the viewport without hiding them;
        // Control.Visible alone does not mean the user has opened this page.
        for (Control? ancestor = Parent; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor is AntdUI.TabPage page && page.Parent is AntdUI.Tabs tabs &&
                (tabs.SelectedIndex < 0 || tabs.SelectedIndex >= tabs.Pages.Count ||
                 !ReferenceEquals(tabs.Pages[tabs.SelectedIndex], page))) return false;
        return true;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        ScheduleLoad();
    }

    internal void SetIdleRelease(bool enabled)
    {
        if (_releaseWhenIdle == enabled) return;
        _releaseWhenIdle = enabled;
        ScheduleLoad();
    }

    // AntdUI 的未选中页可能仍为 Visible。最小化或隐藏整个窗口时保留用户停留的页。
    private bool CanRetire => _releaseWhenIdle && _prepareRelease != null && _page != null &&
        (!IsSelectedPage() || !Visible && FindForm() is { Visible: true });

    private void ScheduleLoad()
    {
        if (IsDisposed || Disposing || _loading || !IsHandleCreated) return;
        if (_page != null && CanRetire)
        {
            // 切换其他标签不应重置本页已累计的空闲时间。
            if (_timer.Enabled && _timer.Interval == IdleReleaseMs) return;
            _timer.Interval = IdleReleaseMs;
        }
        else
        {
            _timer.Stop();
            if (_page != null || !Visible || !IsSelectedPage()) return;
            _timer.Interval = LoadDelayMs;
        }
        _timer.Start();
    }

    private void ReleaseIdlePage()
    {
        if (IsDisposed || Disposing || _loading || !CanRetire || _page is not { } page) return;
        try
        {
            if (page.ContainsFocus || FindForm() is { Enabled: false } || !_prepareRelease!(page)) return;
            _page = null;
            _status.Text = UiLanguage.T("正在加载页面…");
            _status.Visible = true;
            page.Dispose();
        }
        catch (Exception error) { RuntimeDiagnostics.WriteException(error); }
        finally { ScheduleLoad(); }
    }

    private void LoadPage()
    {
        _timer.Stop();
        if (IsDisposed || Disposing || !Visible || !IsSelectedPage() || _page != null || _loading) return;
        _loading = true;
        Control? page = null;
        try
        {
            // Flush the placeholder before synchronous WinForms control construction.
            Update();
            using var performance = new UiPerformanceSample("首次打开页面", () => page?.GetType().Name ?? "未知页面");
            page = _factory();
            if (IsDisposed || Disposing) { page.Dispose(); return; }
            page.Visible = false;
            page.Dock = DockStyle.Fill;
            UiTheme.Apply(page);
            SuspendLayout();
            try
            {
                Controls.Add(page);
                page.BringToFront();
                page.Visible = true;
                _status.Visible = false;
                _retry.Visible = false;
                _page = page;
            }
            finally { ResumeLayout(true); }
            UiLanguage.EnsureAttached(page);
        }
        catch (Exception ex)
        {
            _page = null;
            if (page != null && !page.IsDisposed) page.Dispose();
            if (IsDisposed || Disposing) return;
            _status.Visible = true;
            _status.Text = $"{UiLanguage.T("页面加载失败")}：{ex.Message}";
            _retry.Visible = true;
            _retry.BringToFront();
            RuntimeDiagnostics.WriteException(ex);
        }
        finally
        {
            _loading = false;
            if (_page != null) ScheduleLoad();
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = _status.BackColor = _retry.BackColor = palette.Surface;
        ForeColor = _status.ForeColor = _retry.ForeColor = palette.TextSecondary;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            foreach (var tabs in _tabOwners) tabs.SelectedIndexChanged -= TabSelectionChanged;
            _tabOwners.Clear();
        }
        base.Dispose(disposing);
    }
}
