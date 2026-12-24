using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>设置页中的随机词库、预览和主动发送操作。</summary>
public sealed class QuickShoutForm : UserControl, IThemeAware
{
    /// <summary>快捷喊话列表中的文案及分类信息。</summary>
    private sealed record PhraseItem(string Text, bool IsCustom)
    {
        /// <summary>返回当前条目用于文本控件展示的内容。</summary>
        public string Category => IsCustom ? "自定义" : "默认";
        public override string ToString() => $"{(IsCustom ? "自定义" : "默认")} · {Text}";
    }

    private static readonly string[] BuiltInPhrases =
    [
        "我去支援，请注意地图。",
        "这波先稳住，等关键技能。",
        "准备打龙，麻烦先做视野。",
        "可以一起推线后集合。",
        "Nice play，继续保持！"
    ];

    private readonly LcuQuickShoutService _clientChat;
    private readonly Func<string, bool, bool, bool, int, Task<GameShoutSendResult>> _sendGameMessage;
    private readonly Func<IReadOnlyList<string>, bool, bool, bool, int, Task<GameShoutSendResult>> _sendGameBatch;
    private readonly Func<Task<GameShoutSendResult>> _testGameChatOpen;
    private readonly Action _saveSettings;
    private readonly Func<Action<AssistantSettings>, bool>? _saveOption;
    private bool _loadingSettings = true;
    private int _updatingSelection;
    private readonly AntdUI.Table _phrases = new() { Dock = DockStyle.Fill, Bordered = true, AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill, LostFocusClearSelection = false, EnableFocusNavigation = true, MultipleRows = true };
    private PhraseItem[] _phraseItems = [];
    private readonly AntdUI.Input _selectedPhrase = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true };
    private readonly AntdUI.Input _customPhrases = new() { Dock = DockStyle.Fill, Multiline = true };
    private readonly AntdUI.Checkbox _perCharacter = new() { Text = "逐字发送", AutoSize = true };
    private readonly AntdUI.Checkbox _sendToAll = new() { Text = "游戏内发给所有人（/all）", AutoSize = true };
    private readonly AntdUI.Checkbox _useClipboard = new() { Text = "游戏内使用粘贴输入", AutoSize = true };
    private readonly AntdUI.Checkbox _hotkeysEnabled = new() { Text = "启用词库快捷键", AutoSize = true };
    private readonly AntdUI.Input _builtInHotkey = new() { ReadOnly = true, Width = 180, Height = 36, Anchor = AnchorStyles.Left, Text = "F6" };
    private readonly AntdUI.Input _customHotkey = new() { ReadOnly = true, Width = 180, Height = 36, Anchor = AnchorStyles.Left, Text = "F7" };
    private readonly AntdUI.Input _batchHotkey = new() { ReadOnly = true, Width = 180, Height = 36, Anchor = AnchorStyles.Left, Text = "F8" };
    private readonly AntdUI.Checkbox _kdaHotkeyEnabled = new() { Text = "手动发送对局 KDA", AutoSize = true };
    private readonly AntdUI.Checkbox _playerHotkeysEnabled = new() { Text = "小键盘逐人 KDA 测评", AutoSize = true };
    private readonly AntdUI.Input _kdaHotkey = new() { ReadOnly = true, Width = 180, Height = 36, Anchor = AnchorStyles.Left, Text = "F9" };
    private readonly AntdUI.Label _previewLabel = OptionLabel("待发送内容预览");
    private readonly AntdUI.InputNumber _minimumInterval = new() { Minimum = 2, Maximum = 30, Value = 3, Width = 96, Height = 36 };

    private readonly AntdUI.InputNumber _typingDelay = new()
    {
        Minimum = 0,
        Maximum = AssistantSettings.MaximumQuickShoutTypingDelayMilliseconds,
        Width = 96,
        Height = 36,
        AccessibleName = "模拟键盘打字间隔"
    };

    private int _savedTypingDelay;
    private readonly AntdUI.Label _status = new() { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(12, 5, 0, 0) };
    private readonly AntdUI.Button _clientSend = new() { Text = "发送到客户端群聊", AutoSize = true };
    private readonly AntdUI.Button _gameSend = new() { Text = "一键发送到游戏", AutoSize = true, Type = AntdUI.TTypeMini.Primary };
    private readonly AntdUI.Button _testGameEnter = new() { Text = "测试游戏回车", AutoSize = true };
    private readonly Func<Task<GameShoutSendResult>>? _calibrateGameChatWidth;
    private readonly AntdUI.Button _testGameWidth = new() { Name = "TestGameChatWidth", Text = "测试每行字数", AutoSize = true };
    private Dictionary<string, string> _kdaCustomRemarks = new();
    private DateTime _lastSentAtUtc = DateTime.MinValue;

    /// <summary>初始化 QuickShoutForm 的实例状态，并保存传入的依赖或数据。</summary>
    public QuickShoutForm(LcuQuickShoutService clientChat,
        Func<string, bool, bool, bool, int, Task<GameShoutSendResult>> sendGameMessage,
        Func<IReadOnlyList<string>, bool, bool, bool, int, Task<GameShoutSendResult>> sendGameBatch,
        Func<Task<GameShoutSendResult>> testGameChatOpen, Action saveSettings,
        Func<Action<AssistantSettings>, bool>? saveOption = null,
        Func<Task<GameShoutSendResult>>? calibrateGameChatWidth = null)
    {
        _clientChat = clientChat;
        _sendGameMessage = sendGameMessage;
        _sendGameBatch = sendGameBatch;
        _testGameChatOpen = testGameChatOpen;
        _saveSettings = saveSettings;
        _saveOption = saveOption;
        _calibrateGameChatWidth = calibrateGameChatWidth;
        Dock = DockStyle.Fill;
        WindowLayout.ConfigureDpi(this);
        BuildLayout();

        var playerHotkeysTip = new UiToolTip();
        void UpdatePlayerHotkeysTip(object? sender, EventArgs e) =>
            playerHotkeysTip.SetToolTip(_playerHotkeysEnabled,
                UiLanguage.T("开启后，在游戏内按小键盘 1–5 对应蓝方 5 人，6、7、8、9、0 对应红方 5 人。每次按键把对应玩家的近期战绩发到游戏聊天。"));
        UpdatePlayerHotkeysTip(this, EventArgs.Empty);
        UiLanguage.Changed += UpdatePlayerHotkeysTip;
        Disposed += (_, _) =>
        {
            UiLanguage.Changed -= UpdatePlayerHotkeysTip;
            playerHotkeysTip.Dispose();
        };

        _phrases.Columns.Add(new AntdUI.Column(nameof(PhraseItem.Category), "分类") { Width = "80" });
        _phrases.Columns.Add(new AntdUI.Column(nameof(PhraseItem.Text), "喊话内容") { LineBreak = true }.SetWidthFill());
        _phrases.CellClickBegin += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Record is not PhraseItem) return;
            e.Handled = true;
            var selected = _phrases.SelectedIndexs.ToHashSet();
            if (!selected.Add(e.RowIndex)) selected.Remove(e.RowIndex);
            _phrases.SelectedIndexs = selected.Order().ToArray();
        };
        _phrases.SelectIndexChanged += (_, _) =>
        {
            UpdateSelectionPreview();
            if (_updatingSelection == 0 && !_loadingSettings && SelectedItems().Length <= 10)
                AutoSave(s => s.QuickShoutSelectedPhrases = SelectedItems().Select(PhraseKey).ToList());
        };
        _customPhrases.TextChanged += (_, _) => RefreshPhrases();
        _clientSend.Click += async (_, _) => await SendClientAsync();
        _gameSend.Click += async (_, _) => await SendGameAsync();
        _testGameEnter.Click += async (_, _) => await TestGameEnterAsync();
        _testGameWidth.Click += async (_, _) => await TestGameWidthAsync();
        _builtInHotkey.KeyDown += (_, e) => CaptureHotkey(_builtInHotkey, e);
        _customHotkey.KeyDown += (_, e) => CaptureHotkey(_customHotkey, e);
        _batchHotkey.KeyDown += (_, e) => CaptureHotkey(_batchHotkey, e);
        _kdaHotkey.KeyDown += (_, e) => CaptureHotkey(_kdaHotkey, e);
        void Bind(AntdUI.Checkbox control, Action<AssistantSettings, bool> update)
        {
            control.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                bool value = control.Checked;
                if (AutoSave(s => update(s, value))) return;
                _loadingSettings = true;
                try { control.Checked = !value; }
                finally { _loadingSettings = false; }
            };
        }
        Bind(_perCharacter, (s, v) => s.QuickShoutPerCharacter = v);
        Bind(_sendToAll, (s, v) => s.QuickShoutSendToAll = v);
        Bind(_useClipboard, (s, v) => s.QuickShoutUseClipboard = v);
        _useClipboard.CheckedChanged += (_, _) => _typingDelay.Enabled = !_useClipboard.Checked;
        Bind(_hotkeysEnabled, (s, v) => s.QuickShoutHotkeysEnabled = v);
        Bind(_kdaHotkeyEnabled, (s, v) => s.GameKdaHotkeyEnabled = v);
        Bind(_playerHotkeysEnabled, (s, v) => s.GameKdaPlayerHotkeysEnabled = v);
        _minimumInterval.ValueChanged += (_, _) => AutoSave(s => s.QuickMessageSendIntervalSeconds = (int)_minimumInterval.Value);
        _typingDelay.ValueChanged += (_, _) =>
        {
            if (_loadingSettings) return;
            int value = (int)_typingDelay.Value;
            if (value == _savedTypingDelay) return;
            if (AutoSave(s => s.QuickShoutTypingDelayMilliseconds = value)) _savedTypingDelay = value;
            else _typingDelay.Value = _savedTypingDelay;
        };
        _customPhrases.Leave += (_, _) => SaveOptions();
        RefreshPhrases();
        ApplyTheme(UiTheme.Palette);
        _loadingSettings = false;
    }

    /// <summary>读取配置并同步到当前界面。</summary>
    public void LoadSettings(AssistantSettings settings)
    {
        _loadingSettings = true;
        try
        {
            _customPhrases.Text = settings.QuickMessageCustomPhrases ?? "";
            SyncSwitches(settings);
            _builtInHotkey.Text = settings.QuickShoutBuiltInHotkey;
            _customHotkey.Text = settings.QuickShoutCustomHotkey;
            _batchHotkey.Text = settings.QuickShoutBatchHotkey;
            _kdaHotkey.Text = settings.GameKdaHotkey;
            _kdaCustomRemarks = new Dictionary<string, string>(settings.GameKdaCustomRemarks);
            _minimumInterval.Value = Math.Clamp(settings.QuickMessageSendIntervalSeconds, 2, 30);
            _typingDelay.Value = _savedTypingDelay = Math.Clamp(settings.QuickShoutTypingDelayMilliseconds, 0, AssistantSettings.MaximumQuickShoutTypingDelayMilliseconds);
            _typingDelay.Enabled = !_useClipboard.Checked;
            RefreshPhrases();
            RestoreSelection(settings.QuickShoutSelectedPhrases);
        }
        finally { _loadingSettings = false; }
    }

    internal void SyncSwitches(AssistantSettings settings)
    {
        bool wasLoading = _loadingSettings;
        _loadingSettings = true;
        try
        {
            _perCharacter.Checked = settings.QuickShoutPerCharacter;
            _sendToAll.Checked = settings.QuickShoutSendToAll;
            _useClipboard.Checked = settings.QuickShoutUseClipboard;
            _hotkeysEnabled.Checked = settings.QuickShoutHotkeysEnabled;
            _kdaHotkeyEnabled.Checked = settings.GameKdaHotkeyEnabled;
            _playerHotkeysEnabled.Checked = settings.GameKdaPlayerHotkeysEnabled;
            _typingDelay.Enabled = !_useClipboard.Checked;
        }
        finally { _loadingSettings = wasLoading; }
    }

    private bool AutoSave(Action<AssistantSettings> update)
    {
        if (_loadingSettings || IsDisposed) return false;
        try
        {
            if (_saveOption != null && !_saveOption(update))
            {
                _status.Text = "设置未保存，请检查快捷键冲突或本地写入权限。";
                return false;
            }
            else if (_saveOption == null) _saveSettings();
            return true;
        }
        catch (Exception ex) { _status.Text = $"保存失败：{ex.Message}"; return false; }
    }

    /// <summary>将当前界面选项写入配置对象。</summary>
    public void WriteSettings(AssistantSettings settings)
    {
        settings.QuickMessageCustomPhrases = _customPhrases.Text.Trim();
        settings.QuickShoutPerCharacter = _perCharacter.Checked;
        settings.QuickShoutSendToAll = _sendToAll.Checked;
        settings.QuickShoutUseClipboard = _useClipboard.Checked;
        settings.QuickShoutHotkeysEnabled = _hotkeysEnabled.Checked;
        settings.QuickShoutBuiltInHotkey = _builtInHotkey.Text;
        settings.QuickShoutCustomHotkey = _customHotkey.Text;
        settings.QuickShoutBatchHotkey = _batchHotkey.Text;
        settings.GameKdaHotkeyEnabled = _kdaHotkeyEnabled.Checked;
        settings.GameKdaHotkey = _kdaHotkey.Text;
        settings.GameKdaPlayerHotkeysEnabled = _playerHotkeysEnabled.Checked;
        settings.GameKdaCustomRemarks = new Dictionary<string, string>(_kdaCustomRemarks);
        settings.QuickShoutSelectedPhrases = SelectedItems().Select(PhraseKey).ToList();
        settings.QuickMessageSendIntervalSeconds = (int)_minimumInterval.Value;
        settings.QuickShoutTypingDelayMilliseconds = (int)_typingDelay.Value;
    }

    /// <summary>保存快捷喊话相关选项。</summary>
    private void SaveOptions()
    {
        if (SelectedItems().Length > 10)
        {
            _status.Text = "一次最多发送 10 句，请减少选中短句后保存。";
            return;
        }
        if (_customPhrases.Lines.Any(line => line.Trim().Length > 500))
        {
            _status.Text = "自定义词条每句最多 500 字，请缩短后保存。";
            return;
        }
        if (_hotkeysEnabled.Checked && new[] { _builtInHotkey.Text, _customHotkey.Text, _batchHotkey.Text }
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3)
        {
            _status.Text = "三个喊话快捷键不能重复。";
            return;
        }
        try
        {
            _saveSettings();
            RefreshPhrases();
            _status.Text = "词库与发送选项已保存。";
        }
        catch (Exception ex) { _status.Text = $"保存失败：{ex.Message}"; }
    }

    /// <summary>记录用户按下的按键并生成热键配置。</summary>
    private void CaptureHotkey(AntdUI.Input target, KeyEventArgs e)
    {
        e.SuppressKeyPress = true;
        e.Handled = true;
        if (!WindowHoldController.TryParseGameHotkey(WindowHoldController.FormatGameHotkey(e.KeyData), out Keys key))
        {
            _status.Text = "请按一个按键，或按 Ctrl / Alt / Shift 与按键的组合。";
            return;
        }
        string previous = target.Text;
        target.Text = WindowHoldController.FormatGameHotkey(key);
        if (!AutoSave(s =>
        {
            if (target == _builtInHotkey) s.QuickShoutBuiltInHotkey = target.Text;
            else if (target == _customHotkey) s.QuickShoutCustomHotkey = target.Text;
            else if (target == _batchHotkey) s.QuickShoutBatchHotkey = target.Text;
            else s.GameKdaHotkey = target.Text;
        })) target.Text = previous;
    }

    private void BuildLayout()
    {
        var header = OptionLabel("一键喊话");
        header.Dock = DockStyle.Top;
        header.Height = 44;
        header.Padding = new Padding(15, 0, 12, 0);

        var viewport = new System.Windows.Forms.Panel { Name = "quickShoutViewport", Dock = DockStyle.Fill, AutoScroll = true };
        var content = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 288));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        var workspace = CreateWorkspace();
        var options = CreateOptionsArea();
        content.Controls.Add(workspace, 0, 0);
        content.Controls.Add(options, 0, 1);
        var diagnostics = ActionRow(_testGameEnter, _testGameWidth);
        diagnostics.Dock = DockStyle.Fill;
        diagnostics.Padding = new Padding(12, 0, 12, 0);
        content.Controls.Add(diagnostics, 0, 2);
        viewport.Controls.Add(content);

        bool? stacked = null;
        void ResizeContent()
        {
            // 使用外宽判断分栏，避免垂直滚动条的出现和消失反复触发布局切换。
            bool narrow = viewport.Width < WindowLayout.Px(viewport, 740);
            content.SuspendLayout();
            try
            {
                if (narrow != stacked)
                {
                    stacked = narrow;
                    LayoutColumns(workspace, narrow);
                    LayoutColumns(options, narrow);
                }
                int optionsHeight = WindowLayout.Px(viewport, narrow ? 608 : 296);
                int diagnosticsHeight = WindowLayout.Px(viewport, 50);
                int workspaceHeight = WindowLayout.Px(viewport, narrow ? 492 : 336);
                content.RowStyles[1].Height = optionsHeight;
                content.RowStyles[2].Height = diagnosticsHeight;
                content.Height = Math.Max(viewport.ClientSize.Height, workspaceHeight + optionsHeight + diagnosticsHeight);
            }
            finally { content.ResumeLayout(true); }
        }
        viewport.Resize += (_, _) => ResizeContent();
        viewport.DpiChangedAfterParent += (_, _) => ResizeContent();
        Controls.Add(viewport);
        Controls.Add(_status);
        Controls.Add(header);
        ResizeContent();
    }

    private static void LayoutColumns(TableLayoutPanel area, bool stacked)
    {
        area.SuspendLayout();
        try
        {
            area.ColumnStyles[0].Width = stacked ? 100 : 60;
            area.ColumnStyles[1].Width = stacked ? 0 : 40;
            area.RowStyles[0].Height = stacked ? 55 : 100;
            area.RowStyles[1].Height = stacked ? 45 : 0;
            area.SetCellPosition(area.Controls[1], stacked ? new(0, 1) : new(1, 0));
            int gap = WindowLayout.Px(area, 8);
            area.Controls[0].Margin = stacked ? new Padding(0, 0, 0, gap) : new Padding(0, 0, gap, 0);
            area.Controls[1].Margin = stacked ? new Padding(0, gap, 0, 0) : new Padding(gap, 0, 0, 0);
        }
        finally { area.ResumeLayout(true); }
    }

    private TableLayoutPanel CreateWorkspace()
    {
        var workspace = CreateTwoColumns(new Padding(12, 4, 12, 4));
        var library = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 0, 8, 0) };
        library.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        library.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        library.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        library.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        library.Controls.Add(OptionLabel("喊话词库"), 0, 0);
        _phrases.Margin = new Padding(3, 3, 8, 3);
        library.Controls.Add(_phrases, 0, 1);
        library.Controls.Add(OptionLabel("自定义词库（一行一句）"), 1, 0);
        library.Controls.Add(_customPhrases, 1, 1);

        var preview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(8, 0, 0, 0) };
        preview.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        preview.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _selectedPhrase.AccessibleName = "待发送内容预览";
        _customPhrases.AccessibleName = "自定义词库（一行一句）";
        preview.Controls.Add(_previewLabel, 0, 0);
        preview.Controls.Add(_selectedPhrase, 0, 1);
        preview.Controls.Add(ActionRow(_clientSend, _gameSend), 0, 2);
        workspace.Controls.Add(library, 0, 0);
        workspace.Controls.Add(preview, 1, 0);
        return workspace;
    }

    private static TableLayoutPanel CreateTwoColumns(Padding padding)
    {
        var area = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = padding, Margin = Padding.Empty };
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        area.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        area.RowStyles.Add(new RowStyle(SizeType.Percent, 0));
        return area;
    }

    private static FlowLayoutPanel ActionRow(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        row.Controls.AddRange(controls);
        return row;
    }

    /// <summary>创建快捷喊话选项区域。</summary>
    private TableLayoutPanel CreateOptionsArea()
    {
        var area = CreateTwoColumns(new Padding(12, 8, 12, 4));
        area.Name = "QuickShoutOptions";
        var sending = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Margin = new Padding(0, 0, 8, 0) };
        sending.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sending.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        for (int i = 0; i < 3; i++) sending.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        sending.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        sending.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        sending.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        sending.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sending.Controls.Add(OptionLabel("发送选项"), 0, 0);
        AntdUI.Checkbox[] sendingToggles = [_perCharacter, _sendToAll, _useClipboard];
        for (int index = 0; index < sendingToggles.Length; index++)
        {
            var checkbox = sendingToggles[index];
            checkbox.AutoSize = false;
            checkbox.Dock = DockStyle.Fill;
            sending.Controls.Add(checkbox, 0, index + 1);
        }
        sending.Controls.Add(NumericOption("触发冷却", _minimumInterval, "秒"), 0, 4);
        sending.Controls.Add(NumericOption("模拟键盘打字间隔", _typingDelay, "毫秒/字（0 为自动）"), 0, 5);
        sending.Controls.Add(OptionLabel("KDA 测评"), 0, 6);
        var customize = new AntdUI.Button { Text = "自定义测评文案", AutoSize = true };
        customize.Click += (_, _) => EditKdaRemarks();
        sending.Controls.Add(ActionRow(_playerHotkeysEnabled, customize), 0, 7);

        var shortcuts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7, Margin = new Padding(8, 0, 0, 0) };
        shortcuts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 59));
        shortcuts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41));
        shortcuts.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        shortcuts.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        for (int i = 0; i < 4; i++) shortcuts.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        shortcuts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var shortcutTitle = OptionLabel("快捷键");
        shortcuts.Controls.Add(shortcutTitle, 0, 0);
        shortcuts.SetColumnSpan(shortcutTitle, 2);
        _hotkeysEnabled.AutoSize = false;
        _hotkeysEnabled.Dock = DockStyle.Fill;
        shortcuts.Controls.Add(_hotkeysEnabled, 0, 1);
        shortcuts.SetColumnSpan(_hotkeysEnabled, 2);
        shortcuts.Controls.Add(OptionLabel("默认词库随机"), 0, 2);
        shortcuts.Controls.Add(_builtInHotkey, 1, 2);
        shortcuts.Controls.Add(OptionLabel("自定义词库随机"), 0, 3);
        shortcuts.Controls.Add(_customHotkey, 1, 3);
        shortcuts.Controls.Add(OptionLabel("多选批量发送"), 0, 4);
        shortcuts.Controls.Add(_batchHotkey, 1, 4);
        shortcuts.Controls.Add(_kdaHotkeyEnabled, 0, 5);
        shortcuts.Controls.Add(_kdaHotkey, 1, 5);
        foreach (var input in new[] { _builtInHotkey, _customHotkey, _batchHotkey, _kdaHotkey })
        {
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(8, 3, 0, 3);
        }
        _kdaHotkeyEnabled.AutoSize = false;
        _kdaHotkeyEnabled.Dock = DockStyle.Fill;
        area.Controls.Add(sending, 0, 0);
        area.Controls.Add(shortcuts, 1, 0);
        // 延迟创建的选项页可能错过窗体的首次缩放。由当前 DPI 统一计算固定行高。
        void SizeRows()
        {
            int Px(int height) => WindowLayout.Px(area, height);
            int[] heights = [28, 32, 32, 32, 42, 42, 26];
            for (int i = 0; i < heights.Length; i++) sending.RowStyles[i].Height = Px(heights[i]);
            shortcuts.RowStyles[0].Height = Px(30);
            shortcuts.RowStyles[1].Height = Px(42);
            for (int i = 2; i < 6; i++) shortcuts.RowStyles[i].Height = Px(38);
        }
        area.HandleCreated += (_, _) => SizeRows();
        area.DpiChangedAfterParent += (_, _) => SizeRows();
        SizeRows();
        return area;
    }

    private static Control NumericOption(string label, AntdUI.InputNumber input, string units)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 144));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(3, 0, 3, 0);
        row.Controls.Add(OptionLabel(label), 0, 0);
        row.Controls.Add(input, 1, 0);
        row.Controls.Add(OptionLabel(units), 2, 0);
        return row;
    }

    /// <summary>打开 KDA 文案编辑器并处理保存结果。</summary>
    private void EditKdaRemarks()
    {
        using var editor = new GameKdaRemarkEditor(_kdaCustomRemarks, updated =>
        {
            var previous = _kdaCustomRemarks;
            _kdaCustomRemarks = updated;
            try
            {
                _saveSettings();
                _status.Text = "自定义 KDA 文案已保存，下一次小键盘发送立即使用。";
            }
            catch { _kdaCustomRemarks = previous; throw; }
        });
        editor.ShowDialog(FindForm());
    }

    /// <summary>创建设置项的说明标签。</summary>
    private static AntdUI.Label OptionLabel(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        TextMultiLine = true,
        Margin = new Padding(3, 0, 3, 0)
    };

    /// <summary>从候选喊话中选择一条并发送到游戏。</summary>
    public async Task SendRandomToGameAsync(bool custom)
    {
        PhraseItem[] candidates = _phraseItems.AsEnumerable()
            .Where(item => item.IsCustom == custom).ToArray();
        if (candidates.Length == 0)
        {
            _status.Text = custom ? "自定义词库为空，请先填写并保存。" : "默认词库为空。";
            return;
        }
        await SendGameAsync([candidates[Random.Shared.Next(candidates.Length)].Text]);
    }

    /// <summary>按选中顺序发送多条游戏聊天消息。</summary>
    public Task SendSelectedBatchToGameAsync() => SendGameAsync(SelectedItems().Select(item => item.Text).ToArray());

    /// <summary>重新读取喊话文案并更新列表。</summary>
    private void RefreshPhrases()
    {
        string[] selected = SelectedItems().Select(PhraseKey).ToArray();
        PhraseItem[] items = BuiltInPhrases.Select(text => new PhraseItem(text, false))
            .Concat(_customPhrases.Lines.Select(text => text.Trim())
                .Where(text => text.Length is > 0 and <= 500)
                .Distinct(StringComparer.CurrentCulture)
                .Select(text => new PhraseItem(text, true)))
            .ToArray();
        _phrases.PauseLayout = true;
        _updatingSelection++;
        try
        {
            _phraseItems = items;
            _phrases.DataSource = items;
            RestoreSelection(selected);
        }
        finally { _phrases.PauseLayout = false; _updatingSelection--; }
    }

    /// <summary>为喊话条目生成稳定的选择标识。</summary>
    private static string PhraseKey(PhraseItem item) => $"{(item.IsCustom ? "C" : "D")}|{item.Text}";

    /// <summary>读取当前列表选中的喊话条目。</summary>
    private PhraseItem[] SelectedItems() => _phrases.SelectedIndexs.Order().Where(index => index > 0 && index <= _phraseItems.Length)
        .Select(index => _phraseItems[index - 1]).ToArray();

    /// <summary>刷新列表后恢复仍然有效的选择。</summary>
    private void RestoreSelection(IReadOnlyCollection<string>? keys)
    {
        _updatingSelection++;
        try
        {
            var wanted = new HashSet<string>(keys ?? Array.Empty<string>(), StringComparer.Ordinal);
            int[] selected = _phraseItems.Select((item, index) => (item, index))
                .Where(pair => wanted.Contains(PhraseKey(pair.item))).Select(pair => pair.index + 1).ToArray();
            if (selected.Length == 0 && _phraseItems.Length > 0) selected = [1];
            _phrases.SelectedIndexs = selected;
            UpdateSelectionPreview();
        }
        finally { _updatingSelection--; }
    }

    /// <summary>将当前选择的喊话文案显示到预览区域。</summary>
    private void UpdateSelectionPreview()
    {
        PhraseItem[] selected = SelectedItems();
        _previewLabel.Text = $"待发送内容预览（{selected.Length}/10 句）";
        _selectedPhrase.Text = string.Join(Environment.NewLine, selected.Select(item => item.Text));
        _clientSend.Text = selected.Length > 1 ? $"发送客户端（{selected.Length}）" : "发送到客户端群聊";
        _gameSend.Text = selected.Length > 1 ? $"发送游戏（{selected.Length}）" : "一键发送到游戏";
    }

    /// <summary>验证当前输入和选择是否满足发送条件。</summary>
    private bool CanSend(IReadOnlyList<string> phrases)
    {
        if (!_clientSend.Enabled || !_gameSend.Enabled)
        {
            _status.Text = "上一组消息仍在发送，请稍候。";
            return false;
        }
        if (phrases.Count == 0) { _status.Text = "请先选择短句。"; return false; }
        if (phrases.Count > 10) { _status.Text = "一次最多发送 10 句，请减少选中短句。"; return false; }
        int seconds = (int)_minimumInterval.Value;
        if ((DateTime.UtcNow - _lastSentAtUtc).TotalSeconds >= seconds) return true;
        _status.Text = $"两次喊话至少间隔 {seconds} 秒，请稍后再试。";
        return false;
    }

    /// <summary>向客户端聊天发送选中的消息。</summary>
    private async Task SendClientAsync()
    {
        string[] phrases = SelectedItems().Select(item => item.Text).ToArray();
        if (!CanSend(phrases)) return;
        _clientSend.Enabled = false;
        _gameSend.Enabled = false;
        _status.Text = "正在发送到客户端群聊…";
        try
        {
            string result = phrases.Length == 1
                ? await _clientChat.SendAsync(phrases[0], _perCharacter.Checked)
                : await _clientChat.SendBatchAsync(phrases, _perCharacter.Checked);
            _status.Text = result;
            if (result.StartsWith("已发送", StringComparison.Ordinal)) _lastSentAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex) { _status.Text = $"发送失败：{ex.Message}"; }
        finally { _clientSend.Enabled = true; _gameSend.Enabled = true; }
    }

    /// <summary>向游戏聊天发送指定消息并展示发送结果。</summary>
    private Task SendGameAsync() => SendGameAsync(SelectedItems().Select(item => item.Text).ToArray());

    /// <summary>向游戏聊天发送指定消息并展示发送结果。</summary>
    private async Task SendGameAsync(IReadOnlyList<string> phrases)
    {
        if (!CanSend(phrases)) return;
        _clientSend.Enabled = false;
        _gameSend.Enabled = false;
        _status.Text = phrases.Count > 1
            ? $"正在按顺序发送 {phrases.Count} 句到游戏…"
            : "正在发送到游戏…";
        try
        {
            GameShoutSendResult result = phrases.Count == 1
                ? await _sendGameMessage(phrases[0], _sendToAll.Checked,
                    _useClipboard.Checked, _perCharacter.Checked, (int)_minimumInterval.Value)
                : await _sendGameBatch(phrases, _sendToAll.Checked,
                    _useClipboard.Checked, _perCharacter.Checked, (int)_minimumInterval.Value);
            _status.Text = result.Message;
            if (result.Succeeded || result.SentCount > 0) _lastSentAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex) { _status.Text = $"游戏内发送失败：{ex.Message}"; }
        finally { _clientSend.Enabled = true; _gameSend.Enabled = true; }
    }

    /// <summary>测试当前游戏聊天输入方式。</summary>
    private async Task TestGameEnterAsync()
    {
        _testGameEnter.Enabled = false;
        try { _status.Text = (await _testGameChatOpen()).Message; }
        catch (Exception ex) { _status.Text = $"测试游戏回车失败：{ex.Message}"; }
        finally { _testGameEnter.Enabled = true; }
    }

    private async Task TestGameWidthAsync()
    {
        if (_calibrateGameChatWidth == null) return;
        _testGameWidth.Enabled = false;
        _status.Text = "正在发送标尺并自动进行 OCR 校准，请保持游戏前台……";
        try
        {
            var result = await _calibrateGameChatWidth();
            if (!IsDisposed) _status.Text = result.Message;
        }
        catch (Exception error) { if (!IsDisposed) _status.Text = "字数测试失败：" + error.Message; }
        finally { if (!IsDisposed) _testGameWidth.Enabled = true; }
    }

    private static void ApplyControlColors(Control root, ThemePalette palette)
    {
        foreach (Control child in root.Controls)
        {
            if (child is AntdUI.Label label)
                label.ForeColor = palette.TextPrimary;
            else if (child is AntdUI.Button { Type: AntdUI.TTypeMini.Default } button)
            {
                button.ForeColor = palette.TextPrimary;
                button.DefaultBack = palette.SurfaceMuted;
                button.DefaultBorderColor = palette.Border;
            }
            ApplyControlColors(child, palette);
        }
    }

    /// <summary>将语义主题颜色应用到当前控件或窗口。</summary>
    public void ApplyTheme(ThemePalette palette)
    {
        AntdContentTheme.Apply(this, palette);
        BackColor = palette.Surface;
        ForeColor = palette.TextPrimary;
        _phrases.RowSelectedBg = palette.SurfaceMuted;
        _phrases.RowSelectedFore = palette.TextPrimary;
        foreach (var checkbox in new[] { _perCharacter, _sendToAll, _useClipboard, _hotkeysEnabled, _kdaHotkeyEnabled, _playerHotkeysEnabled })
            checkbox.ForeColor = palette.TextPrimary;
        ApplyControlColors(this, palette);
        foreach (var input in new[] { _builtInHotkey, _customHotkey, _batchHotkey, _kdaHotkey })
        {
            input.BackColor = palette.SurfaceRaised;
            input.ForeColor = palette.TextPrimary;
            input.BorderColor = palette.Border;
            input.BorderHover = palette.Accent;
            input.BorderActive = palette.Accent;
        }
        foreach (var input in new[] { _minimumInterval, _typingDelay })
        {
            input.BackColor = palette.SurfaceRaised;
            input.ForeColor = palette.TextPrimary;
            input.BorderColor = palette.Border;
        }
        _status.ForeColor = palette.TextSecondary;
    }
}
