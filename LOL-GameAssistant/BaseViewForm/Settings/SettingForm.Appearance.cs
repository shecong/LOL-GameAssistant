using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        public void ApplyTheme(ThemePalette palette)
        {
            BackColor = palette.Surface;
            _settingsSegmented.BackColor = palette.Surface;
            _settingsSegmented.ForeColor = palette.TextPrimary;
            _settingsSegmented.ForeActive = palette.Accent;
            _settingsSegmented.BackActive = palette.SurfaceMuted;
            foreach (var mode in new[] { _performanceMode, _ratingMode, _battleOverlayLayout })
            {
                mode.BackColor = palette.Surface;
                mode.ForeColor = palette.TextPrimary;
                mode.ForeActive = palette.Accent;
                mode.BackActive = palette.SurfaceMuted;
            }
            _ratingNote.ForeColor = palette.TextSecondary;
            _performanceNote.ForeColor = _performanceDetails.ForeColor = palette.TextSecondary;
            _wallpaperStrength.TrackColor = palette.Border;
            _wallpaperStrength.Fill = palette.Accent;
            _wallpaperStrengthText.ForeColor = palette.TextSecondary;
            _settingsSegmentHost.BackColor = palette.SurfaceRaised;
            foreach (Control? segment in _settingsSegments)
            {
                if (segment == null) continue;
                segment.BackColor = palette.SurfaceRaised;
                foreach (TableLayoutPanel layout in segment.Controls.OfType<TableLayoutPanel>())
                    layout.BackColor = palette.SurfaceRaised;
            }
        }

        /// <summary>按当前语言刷新界面文本。</summary>
        public void ApplyLanguage()
        {
            HideSettingTips();
            for (int index = 0; index < SettingsSections.Length; index++)
            {
                var title = UiLanguage.T(SettingsSections[index]);
                _settingsSegmented.Items[index].Text = title;
                _compactSections.Items[index] = title;
            }
            if (_settingsSegmented.SelectIndex >= 0)
                _compactSections.Text = UiLanguage.T(SettingsSections[_settingsSegmented.SelectIndex]);
            RefreshPerformanceText();
            RefreshRatingText();
            _battleOverlayLayout.AccessibleName = UiLanguage.T("显示样式：");
            for (int i = 0; i < BattleLayoutCaptions.Length; i++)
                _battleOverlayLayout.Items[i].Text = UiLanguage.T(BattleLayoutCaptions[i]);
            RefreshBenchDockOptions();
            LayoutSettingsNavigation();
            _settingsSegments[0].PerformLayout();
            ApplyTips(this, _featureTip);
            ApplyTips(this, toolTip1);
            if (_settingsSegments[5] is ClientToolsForm tools) tools.ApplyLanguage();
            if (_settingsSegments[GeneralSettingsIndex] is FeatureSwitchboard dashboard) dashboard.ApplyLanguage();
        }

        /// <summary>保存所选语言并触发界面文本刷新。</summary>
        private void SwitchLanguage()
        {
            if (_isLoading) return;
            string mode = _languageMode.SelectedIndex switch { 1 => "en-US", 2 => "zh-TW", _ => "zh-CN" };
            if (_config.LanguageMode == mode) return;
            _config = _settingsStore.Update(settings => settings.LanguageMode = mode);
            UiLanguage.SetMode(mode);
            ApplyLanguage();
        }

        /// <summary>创建窗口行为和热键设置区域。</summary>
        private Control CreateWindowSegment()
        {
            var panel = CreateSegmentPanel();
            var layout = CreateSegmentLayout();
            panel.Controls.Add(layout);

            var opacityPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            opacityPanel.Controls.Add(_opacity);
            opacityPanel.Controls.Add(new AntdUI.Label { Text = "%（40–100）", AutoSize = true, Padding = new Padding(6, 6, 0, 0) });
            _hotkey.KeyDown += CaptureHoldToTopHotkey;
            _hotkey.Click += (_, _) => _hotkey.Focus();
            _hotkey.Enter += (_, _) => Program.GameMain.SetWindowHotkeyCapturePaused(true);
            _hotkey.Leave += (_, _) => Program.GameMain.SetWindowHotkeyCapturePaused(false);

            var performance = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            performance.Controls.Add(_performanceMode);
            performance.Controls.Add(_performanceNote);
            performance.Controls.Add(_performanceDetails);
            AddSegmentRow(layout, 0, "性能模式：", performance, PerformanceTip);
            AddSegmentRow(layout, 1, "界面主题：", _themeMode,
                "界面配色：跟随系统、浅色或深色，保存后立即生效。");
            AddWallpaperRows(layout);
            AddSegmentRow(layout, 5, "界面语言：", _languageMode, "保存后立即切换简体中文、繁体中文或英文界面。");
            AddSegmentRow(layout, 6, "AntdUI 动画：", _antdUiAnimations, AnimationTip);
            AddSegmentRow(layout, 7, "窗口透明度：", opacityPanel,
                "助手窗口的不透明度（40–100），数值越小越透明。");
            AddSegmentRow(layout, 8, "按住置顶键：", _hotkey,
                "点击输入框后按一个键即可设定。按住该键时助手临时置顶且不抢焦点，松开后隐藏到托盘。");
            AddSegmentRow(layout, 9, "快捷键范围：", _onlyLeagueFocused,
                "开启时只有 LOL 位于前台才响应置顶键；关闭则任何窗口下都响应。");
            AddSectionHeader(layout, 10, "窗口行为");
            AddSegmentRow(layout, 11, "最小化到托盘：", swi_tray);
            AddSegmentRow(layout, 12, "助手分辨率：", select_resolution);
            layout.ResumeLayout(true);
            return panel;
        }

        private void RefreshPerformanceText()
        {
            _performanceMode.Items[0].Text = UiLanguage.T("节能模式");
            _performanceMode.Items[1].Text = UiLanguage.T("高性能模式");
            _performanceNote.Text = _config.HighPerformanceEnabled
                ? UiLanguage.T("提前读取对局战绩，后台接收休息室消息")
                : UiLanguage.T("按需加载对局和聊天，减少后台占用");
            _performanceDetails.Text = _config.HighPerformanceEnabled
                ? UiLanguage.T("预加载原画、符文推荐和近期战绩详情")
                : UiLanguage.T("原画和详情按需加载，离开 5 分钟后释放部分页面");
        }

        /// <summary>录制按住置顶功能使用的热键。</summary>
        private void CaptureHoldToTopHotkey(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) return;
            _hotkey.Tag = e.KeyCode;
            _hotkey.Text = WindowHoldController.DescribeKey(e.KeyCode);
            PersistValue(s => s.HoldToTopHotkey = e.KeyCode.ToString());
            e.SuppressKeyPress = true;
            e.Handled = true;
        }

        /// <summary>响应分辨率设置变化并保存对应配置。</summary>
        private void SelectResolutionChanged(object? sender, EventArgs e)
        {
            int index = select_resolution.SelectedIndex;
            if (_isLoading || index < 0 || index >= WindowLayout.ResolutionPresets.Length)
                return;

            string selectedRes = WindowLayout.ResolutionPresets[index];
            if (!PersistValue(settings => settings.Resolution = selectedRes)) return;
            if (Program.GameMain is { IsDisposed: false } mainForm)
            {
                WindowLayout.ApplyMainResolution(mainForm, selectedRes);
                label_cache_status.Text = $"分辨率已切换到: {mainForm.ClientSize.Width}x{mainForm.ClientSize.Height}";
            }
        }
    }
}
