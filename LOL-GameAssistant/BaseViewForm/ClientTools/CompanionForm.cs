using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Companion;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class CompanionForm : BorderlessAntdWindow, IThemeAware
{
    private readonly CompanionClient _client;
    private readonly AntdUI.Input _address = new() { Dock = DockStyle.Fill, PlaceholderText = "https://你的服务器域名" };
    private readonly AntdUI.Button _switch = ActionButton("启用同步");
    private readonly AntdUI.Button _copy = ActionButton("复制手机链接");
    private readonly AntdUI.Button _create = ActionButton("生成配对码");
    private readonly AntdUI.Button _cancel = ActionButton("取消配对");
    private readonly AntdUI.Button _accept = ActionButton("数字一致，绑定并保存权限");
    private readonly AntdUI.Button _reject = ActionButton("拒绝");
    private readonly AntdUI.Button _unbind = ActionButton("解除绑定");
    private readonly AntdUI.Label _connection = Caption("");
    private readonly AntdUI.Label _mobileUrl = Caption("");
    private readonly AntdUI.Label _code = Caption("", 24);
    private readonly AntdUI.Label _detail = Caption("");
    private readonly AntdUI.Switch _allowMatch = new() { Dock = DockStyle.Fill, Name = "allowMobileMatch" };
    private readonly AntdUI.Switch _allowSkin = new() { Dock = DockStyle.Fill, Name = "allowMobileSkin" };
    private readonly AntdUI.Switch _scan = new() { Dock = DockStyle.Fill, Name = "mobileMayhemScan" };
    private readonly AntdUI.Label _scanHint = Caption("");
    private readonly AntdUI.Label _operation = Caption("");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 400 };
    private CompanionStatus? _shown;
    private int _seconds;
    private bool _busy;
    private bool _updating;

    internal CompanionForm(CompanionClient client)
    {
        _client = client;
        Name = "companionForm";
        Text = "手机伴侣";
        ClientSize = new Size(630, 652);
        MinimumSize = Size;
        if (Screen.FromPoint(Cursor.Position).WorkingArea.Height >= 760) Height += 56;
        Font = new Font(UiMetrics.FontFamily, 10F);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = 650, Padding = new Padding(22, 12, 22, 8), ColumnCount = 2, RowCount = 13
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
        void Row(int index, int height, Control left, Control? right = null)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(left, 0, index);
            if (right == null) layout.SetColumnSpan(left, 2);
            else layout.Controls.Add(right, 1, index);
        }
        _address.Text = client.Server;
        _copy.Dock = _switch.Dock = DockStyle.Fill;
        _accept.Type = AntdUI.TTypeMini.Primary;
        Row(0, 36, Caption("中转服务器", 13));
        Row(1, 50, _address, _switch);
        Row(2, 54, _connection);
        Row(3, 36, Caption("手机访问地址", 13));
        Row(4, 48, _mobileUrl, _copy);
        Row(5, 6, new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Palette.Border });
        Row(6, 68, _code);
        Row(7, 48, _detail);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        actions.Controls.AddRange([_create, _cancel, _accept, _reject, _unbind]);
        var grants = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
        foreach (int width in new[] { 116, 64, 116, 64 })
            grants.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        grants.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grants.Controls.Add(Caption("对局控制", 11), 0, 0);
        grants.Controls.Add(_allowMatch, 1, 0);
        grants.Controls.Add(Caption("换肤控制", 11), 2, 0);
        grants.Controls.Add(_allowSkin, 3, 0);
        Row(8, 48, grants);
        Row(9, 52, _operation);
        Row(10, 54, actions);
        Row(11, 72, Caption("仅授权自己的手机。已授权操作将直接执行，重连和重启后仍有效。换肤授权涵盖游戏内、游戏外和外服，可能修改游戏文件、重启客户端，并有账号处罚风险。"));
        var scanRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        scanRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        scanRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
        scanRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scanRow.Controls.Add(Caption("手机独立识别", 11), 0, 0);
        scanRow.Controls.Add(_scan, 1, 0);
        scanRow.Controls.Add(_scanHint, 2, 0);
        Row(12, 56, scanRow);
        viewport.Controls.Add(layout);
        Controls.Add(viewport);
        AntdWindowChrome.AddHeader(this);
        _address.TextChanged += (_, _) => UpdateView(true);
        _switch.Click += (_, _) => ChangeConnection();
        _allowMatch.CheckedChanged += (_, _) => ChangePermissions();
        _allowSkin.CheckedChanged += (_, _) => ChangePermissions();
        _scan.CheckedChanged += (_, _) =>
        {
            if (_updating || _shown?.Peer == null) return;
            _client.SetIndependentScan(_shown.Peer, _scan.Checked);
            UpdateView(true);
        };
        _copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(CompanionSettings.Validate(_address.Text) + "/companion/");
                UiMessage.info(this, "手机链接已复制，不含配对码。");
            }
            catch (Exception) { UiMessage.error(this, "复制失败，请手动输入手机访问地址。"); }
        };
        _create.Click += async (_, _) => await PerformAsync(_client.CreateCodeAsync);
        _cancel.Click += async (_, _) => await PerformAsync(_client.CancelPairAsync);
        _accept.Click += async (_, _) => await DecideAsync(true);
        _reject.Click += async (_, _) => await DecideAsync(false);
        _unbind.Click += async (_, _) =>
        {
            if (_shown?.Peer is not { Bound: true } displayed) return;
            if (MessageBox.Show(this, "解除后，手机需要重新配对才能查看这台电脑的对局。", "解除手机绑定？",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                await PerformAsync(() => _client.UnbindAsync(displayed));
        };
        _timer.Tick += (_, _) => UpdateView();
        _timer.Start();
        Disposed += (_, _) => _timer.Dispose();
        FormClosed += async (_, _) =>
        {
            if (_busy || _client.Status.Deadline == 0) return;
            try { await _client.CancelPairAsync(); }
            catch (InvalidOperationException) { /* 断线或服务端超时也会关闭配对窗口。 */ }
        };
        UpdateView(true);
        UiTheme.Apply(this);
    }

    private static AntdUI.Label Caption(string text, float size = 10) => new()
    {
        Text = text, Dock = DockStyle.Fill, TextMultiLine = true, AutoEllipsis = true,
        Font = new Font(UiMetrics.FontFamily, size, size > 10 ? FontStyle.Bold : FontStyle.Regular)
    };

    private static AntdUI.Button ActionButton(string text) => new() { Text = text, AutoSize = true, Height = 42 };
    public void ApplyTheme(ThemePalette palette) => AntdContentTheme.Apply(this, palette);

    private void ChangePermissions()
    {
        if (_updating || _busy) return;
        if (_shown?.Request != null)
        {
            UpdateView(true);
            return;
        }
        if (_shown?.Peer is not { Bound: true } peer) return;
        try { _client.AllowControls(peer, _allowMatch.Checked, _allowSkin.Checked); }
        catch (InvalidOperationException error) { UiMessage.error(this, error.Message); }
        UpdateView(true);
    }

    private void ChangeConnection()
    {
        try
        {
            if (_client.Enabled) _client.Disable();
            else
            {
                if (_client.WouldReplaceIdentity(_address.Text) &&
                    MessageBox.Show(this, "启用新地址会替换本机设备凭据。旧服务器如有绑定，请先在原地址或手机上解绑。确定更换服务器？",
                        "更换中转服务器", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                _client.Enable(_address.Text);
                _address.Text = _client.Server;
            }
        }
        catch (ArgumentException error) { UiMessage.error(this, error.Message); }
        catch (Exception)
        {
            UiMessage.error(this, "配置未保存，请检查本机文件权限和 Windows 凭据保护。下次启动会沿用上一次保存的设置。");
        }
        UpdateView(true);
    }

    private Task DecideAsync(bool approve)
    {
        // 使用界面上实际展示过的申请编号。新申请不能复用前一条申请的点击。
        var shown = _shown;
        if (shown?.Request is not { } request || shown.Remaining == 0 || _client.Status.Request != request)
            return Task.CompletedTask;
        bool match = _allowMatch.Checked, skin = _allowSkin.Checked;
        return PerformAsync(() => _client.DecideAsync(request.RequestId, approve, match, skin));
    }

    private async Task PerformAsync(Func<Task> operation)
    {
        if (_busy || IsDisposed) return;
        _busy = true;
        UpdateView(true);
        try { await operation(); }
        catch (InvalidOperationException error) { if (!IsDisposed) UiMessage.error(this, error.Message); }
        finally { _busy = false; if (!IsDisposed) UpdateView(true); }
    }

    private void UpdateView(bool force = false)
    {
        var state = _client.Status;
        int remaining = state.Remaining;
        if (!force && ReferenceEquals(_shown, state) && _seconds == remaining) return;
        bool waiting = state.Request != null && remaining > 0;
        bool retainSelection = waiting && state.Request!.RequestId == _shown?.Request?.RequestId;
        _shown = state;
        _seconds = remaining;
        _updating = true;
        if (!retainSelection)
        {
            _allowMatch.Checked = state.MatchAllowed;
            _allowSkin.Checked = state.SkinAllowed;
        }
        bool bound = state.Peer is { Bound: true } peerState && CompanionSettings.ValidBinding(peerState.BindingId);
        _allowMatch.Enabled = _allowSkin.Enabled = !_busy && (waiting || bound);
        _scan.Enabled = !_busy && bound && state.Peer?.Online == true;
        _scan.Checked = state.IndependentScan;
        _scanHint.Text = state.ScanNotice.Length > 0 ? state.ScanNotice :
            "手机在线时可开启。仅游戏前台定期截取海克斯卡片区，本机识别，断开即关闭。";
        _updating = false;
        _operation.Text = waiting ? (_allowMatch.Checked || _allowSkin.Checked
                ? "绑定后授予上方选中的权限。手机操作无需再次在电脑确认。"
                : "未开启控制时只可查看状态、匿名记分板和海克斯装备与候选。") :
            state.ControlsUnavailable ? "控制信息暂时不可用，正在重试。请检查中转服务版本和客户端状态。" :
            state.Operation.Length > 0 ? state.Operation :
            !bound ? "收到手机绑定申请后，可分别授权对局和换肤控制。" :
            state.MatchAllowed || state.SkinAllowed ? "权限已保存。可随时关闭对应开关，解绑后全部撤销。" :
            "当前仅查看。打开上方开关可授权这台手机，权限会自动保存。";
        _address.ReadOnly = _client.Enabled;
        _switch.Text = _client.Enabled ? "关闭同步" : "启用同步";
        _switch.Type = _client.Enabled ? AntdUI.TTypeMini.Default : AntdUI.TTypeMini.Primary;
        _switch.Enabled = !_busy;
        _connection.Text = state.Message;
        try
        {
            string server = CompanionSettings.Validate(_address.Text);
            _mobileUrl.Text = server + "/companion/";
            _copy.Enabled = true;
            if (server.StartsWith("http://", StringComparison.Ordinal))
                _connection.Text += " · 回环地址仅供本机开发，手机访问需使用 HTTPS 域名。";
        }
        catch (ArgumentException)
        {
            _mobileUrl.Text = "请填写电脑和手机都可访问的 HTTPS 地址";
            _copy.Enabled = false;
        }

        bool issued = state.Code.Length > 0 && remaining > 0;
        _create.Visible = state.Peer is { Bound: false } && !waiting;
        _create.Text = issued ? "重新生成" : "生成配对码";
        _cancel.Visible = issued;
        _accept.Visible = _reject.Visible = waiting;
        _unbind.Visible = state.Peer?.Bound == true;
        _create.Enabled = _cancel.Enabled = _accept.Enabled = _reject.Enabled = _unbind.Enabled = !_busy;
        if (issued && remaining > 118) _create.Enabled = false;
        if (waiting)
        {
            _code.Text = "核对数字   " + state.Request!.VerifyCode;
            _detail.Text = $"来自 {state.Request.Name} 的申请 · 剩余 {remaining} 秒。只在手机显示相同数字时同意。";
        }
        else if (issued)
        {
            _code.Text = "配对码   " + state.Code;
            _detail.Text = $"用手机打开上方链接，输入 8 位数字 · 剩余 {remaining} 秒。请勿将配对码告诉他人。";
        }
        else if (state.Peer is { Bound: true } peer)
        {
            _code.Text = peer.Online ? "正在同步" : "已绑定";
            _detail.Text = peer.Name + (state.LastSent is { } at ? $" · 最近同步 {at:HH:mm:ss}" :
                peer.Online ? " · 等待首次同步" : " · 在手机上重新打开伴侣即可继续同步。");
        }
        else
        {
            _code.Text = state.Deadline != 0 ? "配对已超时" : "绑定手机";
            _detail.Text = state.Peer == null ? "确认服务器地址后启用同步，连接成功即可生成配对码。" :
                "在手机上打开访问地址，生成配对码后按页面提示完成绑定。";
        }
    }
}
