using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        /// <summary>创建分类设置页面并建立切换关系。</summary>
        private void InitializeSegmentedSettings()
        {
            Controls.Remove(gridPanel2);

            _settingsSegmented.Dock = DockStyle.Left;
            _settingsSegmented.Vertical = true;
            _settingsSegmented.Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold);
            // 让所有分类均分侧栏可用高度，避免高 DPI 下底部的分类落在可见区外。
            _settingsSegmented.Full = true;
            _settingsSegmented.Margin = new Padding(10, 8, 10, 6);
            foreach (string section in SettingsSections)
            {
                _settingsSegmented.Items.Add(new AntdUI.SegmentedItem { Text = UiLanguage.T(section) });
                _compactSections.Items.Add(UiLanguage.T(section));
            }
            _settingsSegmented.SelectIndexChanged += (_, e) =>
            {
                if (_compactSections.SelectedIndex != e.Value) _compactSections.SelectedIndex = e.Value;
                ShowSettingsSegment(e.Value);
            };
            _compactSections.SelectedIndexChanged += (_, _) =>
            {
                int index = _compactSections.SelectedIndex;
                if (index >= 0 && index != _settingsSegmented.SelectIndex) _settingsSegmented.SelectIndex = index;
            };

            _settingsSegmentHost.Dock = DockStyle.Fill;
            _settingsSegments[0] = CreateMatchSegment();
            foreach (Control? segment in _settingsSegments)
            {
                if (segment is null) continue;
                segment.Dock = DockStyle.Fill;
                segment.Visible = false;
                _settingsSegmentHost.Controls.Add(segment);
            }

            var root = new AntdUI.Panel { Dock = DockStyle.Fill, Padding = new Padding(12), Radius = 12 };
            root.Controls.Add(_settingsSegmentHost);
            root.Controls.Add(_settingsSegmented);
            root.Controls.Add(_compactSections);
            Controls.Add(root);
            root.ClientSizeChanged += (_, _) => LayoutSettingsNavigation();
            root.DpiChangedAfterParent += (_, _) => LayoutSettingsNavigation();
            LayoutSettingsNavigation();
            _settingsSegmented.SelectIndex = 0;
            _compactSections.SelectedIndex = 0;
            ShowSettingsSegment(0);
        }

        private void LayoutSettingsNavigation()
        {
            if (_settingsSegmented.Parent is not { } root || root.ClientSize.Width <= 0) return;
            int width = WindowLayout.LogicalWidth(root);
            bool compact = width < (UiLanguage.IsEnglish ? 960 : 740) ||
                root.ClientSize.Height - root.Padding.Vertical < WindowLayout.Px(root, SettingsSections.Length * 46);
            // 只切换导航控件，复用已经加载的页面、输入内容及滚动位置。
            root.SuspendLayout();
            try
            {
                if (compact) _compactSections.Height = WindowLayout.Px(root, 44);
                else _settingsSegmented.Width = WindowLayout.Px(root,
                    UiLanguage.IsEnglish ? 246 : width < 940 ? 148 : width < 1140 ? 172 : 200);
                _compactSections.Visible = compact;
                _settingsSegmented.Visible = !compact;
            }
            finally { root.ResumeLayout(true); }
        }

        /// <summary>显示选中的设置分类。</summary>
        private void ShowSettingsSegment(int index)
        {
            if (index < 0 || index >= _settingsSegments.Length) return;
            if (_activeSettingsSegment == index) return;
            HideSettingTips();
            EnsureSettingsSegment(index);
            _settingsSegmentHost.SuspendLayout();
            try
            {
                for (int i = 0; i < _settingsSegments.Length; i++)
                    if (_settingsSegments[i] is Control segment)
                    {
                        if (i == 4) SetAiSegmentVisible(segment, i == index);
                        else segment.Visible = i == index;
                    }
                _activeSettingsSegment = index;
                RefreshFeatureSwitchboard();
            }
            finally { _settingsSegmentHost.ResumeLayout(true); }
        }

        public void ShowAiRecommendationSettings()
        {
            _settingsSegmented.SelectIndex = 4;
            ShowSettingsSegment(4);
        }

        private static void SetAiSegmentVisible(Control segment, bool visible)
        {
            WithAiLayoutSuspended(segment, () => segment.Visible = visible);
            if (visible) segment.PerformLayout();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            // Switching the main settings tab also changes every descendant's
            // effective visibility, even when the AI category stays selected.
            if (_settingsSegments?[4] is not Control ai)
            {
                base.OnVisibleChanged(e);
                return;
            }
            WithAiLayoutSuspended(ai, () => base.OnVisibleChanged(e));
            if (Visible && _activeSettingsSegment == 4) ai.PerformLayout();
        }

        private static void WithAiLayoutSuspended(Control segment, Action action)
        {
            // VisibleChanged cascades through every row. Do not let each child
            // visibility notification remeasure the complete auto-sized dashboard.
            static IEnumerable<Control> Containers(Control root) => new[] { root }
                .Concat(root.Controls.Cast<Control>().Where(child => child.HasChildren).SelectMany(Containers));
            var containers = Containers(segment).ToArray();
            foreach (var control in containers) control.SuspendLayout();
            try { action(); }
            finally
            {
                for (int i = containers.Length - 1; i >= 0; i--) containers[i].ResumeLayout(false);
            }
        }

        /// <summary>子页面在首次使用时创建，切换回来复用原有状态。</summary>
        private Control EnsureSettingsSegment(int index)
        {
            if (_settingsSegments[index] is Control existing) return existing;
            using var performance = new UiPerformanceSample("设置子页 " + index);
            Control segment = index switch
            {
                1 => CreateClientSegment(),
                2 => CreateWindowSegment(),
                3 => CreateShoutSegment(),
                4 => CreateAiSegment(),
                5 => new ClientToolsForm(_matchFeatures,
                    AppCompositionRoot.ChampionInsightsService, AppCompositionRoot.ProfileIconService),
                PenguSettingsIndex => new PenguSettingsPage(_penguPlugin, AppCompositionRoot.PenguLocalLoader),
                GeneralSettingsIndex => CreateFeatureSwitchboard(),
                _ => throw new ArgumentOutOfRangeException(nameof(index))
            };
            // 批量完成尺寸、列宽与主题调整后再统一布局，避免每个属性写入都触发整页重排。
            segment.SuspendLayout();
            try
            {
                segment.Dock = DockStyle.Fill;
                segment.Visible = false;
                ConfigureInteractiveControls(segment);
                UiTheme.Apply(segment);
            }
            finally { segment.ResumeLayout(false); }
            _settingsSegments[index] = segment;
            _settingsSegmentHost.Controls.Add(segment);
            return segment;
        }

        /// <summary>创建匹配及对局自动操作的设置区域。</summary>
        private Control CreateMatchSegment()
            => CreateMatchDashboard();
    }
}
