using LOL_GameAssistant.Helper;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        private void ConfigureInteractiveControls(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (child is AntdUI.Select select)
                {
                    // 收起后即使焦点仍在下拉框，也让滚轮继续滚动设置页，避免误改并自动保存。
                    select.WheelModifyEnabled = select.ExpandDrop;
                    // DPI 改变时会重新遍历控件，避免重复订阅。
                    select.ExpandDropChanged -= OnSettingsDropDownChanged;
                    select.ExpandDropChanged += OnSettingsDropDownChanged;
                }
                if (child == _performanceMode || child == _ratingMode || child == _battleOverlayLayout)
                    child.Size = new Size(WindowLayout.Px(this, 280), WindowLayout.Px(this, UiMetrics.ControlHeight + 4));
                if (child is AntdUI.Input or AntdUI.InputNumber or AntdUI.Select or AntdUI.SelectMultiple or AntdUI.Button)
                    child.Height = Math.Max(child.Height, (child is AntdUI.SelectMultiple ? 48 : UiMetrics.ControlHeight) * DeviceDpi / 96);
                ConfigureInteractiveControls(child);
                if (child is FlowLayoutPanel flow && flow.Controls.Cast<Control>().Any(c => c is AntdUI.Input or AntdUI.InputNumber or AntdUI.Button))
                    flow.Height = Math.Max(flow.Height, flow.Controls.Cast<Control>().Max(c => c.Bottom + c.Margin.Bottom) + flow.Padding.Bottom);
            }
        }

        private static void OnSettingsDropDownChanged(object? sender, AntdUI.BoolEventArgs e)
        {
            if (sender is AntdUI.Select select) select.WheelModifyEnabled = e.Value;
        }

        /// <summary>向设置布局追加分组标题。</summary>
        private static void AddSectionHeader(TableLayoutPanel layout, int row, string text)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title = new AntdUI.Label
            {
                Text = text,
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                Padding = new Padding(0, 16, 0, 7)
            };
            layout.Controls.Add(title, 0, row);
            layout.SetColumnSpan(title, 2);
        }

        private static Control InputWithAction(Control input, AntdUI.Button action)
        {
            // 使用按钮的实际首选高度，避免固定高度面板裁掉高 DPI 下的按钮下沿。
            var row = new TableLayoutPanel
            {
                ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            input.Margin = action.Margin = Padding.Empty;
            row.Controls.Add(input, 0, 0);
            row.Controls.Add(action, 1, 0);
            return row;
        }

        // AntdUI.Panel 自身不提供滚动条；此处仅作为滚动内容承载容器，内部控件仍使用 AntdUI。
        private static AntdUI.Panel CreateSegmentPanel() => new()
        {
            AutoScroll = true,
            Padding = new Padding(UiMetrics.SpaceMedium)
        };

        /// <summary>创建统一间距的设置分区布局。</summary>
        private static TableLayoutPanel CreateSegmentLayout()
        {
            var layout = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Padding = new Padding(UiMetrics.SpaceMedium),
                ColumnCount = 2
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            // 批量加入设置行后再统一布局，避免每增加一个控件都重排整个表格。
            layout.SuspendLayout();
            return layout;
        }

        /// <summary>设置项的悬停说明：标题和控件上都挂同一段文字，鼠标停在行的任意位置都能看到。</summary>
        private void AddSegmentRow(TableLayoutPanel layout, int row, string caption, Control control, string? tip = null)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new AntdUI.Label
            {
                Text = caption,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Padding = new Padding(0, 7, 0, 0)
            };
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(3, 5, 3, 5);
            // Designer controls were formerly docked in fixed-height rows. After moving them
            // into an auto-sized section their measured height can be zero unless restored.
            if (control.Height == 0)
                control.Height = control is AntdUI.SelectMultiple ? 48 : UiMetrics.ControlHeight;
            if (control is AntdUI.Switch)
            {
                control.Anchor = AnchorStyles.Left;
                control.Width = 80;
            }
            else if (control is AntdUI.InputNumber)
            {
                control.Anchor = AnchorStyles.Left;
                control.Width = 120;
            }
            if (!string.IsNullOrWhiteSpace(tip)) AttachTipDeep(label, control, tip);
            layout.Controls.Add(label, 0, row);
            layout.Controls.Add(control, 1, row);
            control.Visible = true;
        }

        /// <summary>向设置区域追加保存操作行。</summary>
        private void AddSaveRow(TableLayoutPanel layout, int row, string text)
        {
            var save = new AntdUI.Button { Text = text, AutoSize = true };
            save.Click += (_, _) => SaveExtendedSettings();
            AddSegmentRow(layout, row, "", save, $"点击后立即生效，并写入本机的 {_settingsStore.GetStoragePath()}");
        }

        /// <summary>
        /// “通用”分页由设计器生成，这里统一补上悬停说明。
        /// 只挂到该行的标题、开关与选择框本身：英雄头像预览另有一套显示名称的提示，
        /// 递归挂载会把那套提示覆盖掉。
        /// </summary>
        private void AttachCommonSegmentTips()
        {
            AttachTipDeep(labelAutoMatch, swi_open,
                "开启后，客户端回到大厅时助手会自动开始排队匹配；两次自动排队之间至少间隔 10 秒，避免重复触发。");
            AttachTipDeep(labelAutoAccept, swi_gametrue,
                "开启后，匹配到对手时自动点“接受”，不会因为没来得及点而退回队列。");
            AttachTipDeep(label3, swi_jyyx,
                "开启后在选人阶段快速检查本人的禁用动作，并按列表顺序选择可禁用的英雄。");
            AttachTipDeep(setting_select_jyx, "要自动禁用的英雄，可多选，按列表顺序尝试禁用。");
            AttachTip(flow_ban_preview, "已选禁用英雄的头像预览。");
            AttachTipDeep(label4, swi_xyx,
                "开启后在选人阶段快速检查本人的选用动作，并按列表顺序选择可用的英雄。");
            AttachTipDeep(setting_select_xyx, "要自动抢选的英雄，可多选，按列表顺序尝试选用。");
            AttachTip(flow_pick_preview, "已选抢选英雄的头像预览。");
            AttachTipDeep(label_resolution, select_resolution,
                "调整助手主窗口的大小，不会更改游戏分辨率或伴随窗口的大小。");
            AttachTipDeep(label_tray, swi_tray,
                "开启后，关闭窗口只会最小化到系统托盘，单击托盘图标可恢复；关闭则关闭窗口即退出程序。");
            AttachTipDeep(label_auto_refresh, swi_auto_refresh, AutoRefreshTip);
            AttachTipDeep(label_refresh_interval, input_auto_refresh,
                "对局自动刷新的间隔（秒），最小 10 秒；间隔越短对客户端的请求压力越大。");
            AttachTipDeep(label_notify_end, swi_notify_end,
                "对局结束时用托盘气泡提醒，并写入消息区。");
            AttachTipDeep(label_startup, swi_startup,
                "登录 Windows 后自动启动助手（写入当前用户的启动项）。");
            AttachTipDeep(label_cache, label_cache_status,
                "设置与缓存的存放位置；删除该文件相当于恢复默认设置。本页的开关切换后会自动保存，不需要再点保存按钮。");
        }

        /// <summary>只给控件本身挂说明（用于内部已有自定义提示的控件，避免覆盖它的提示）。</summary>
        private void AttachTip(Control control, string text)
        {
            _featureTip.SetToolTip(control, text);
            if (_featureTipTargets.Add(control))
                control.MouseLeave += (_, _) =>
                {
                    if (IsDisposed || control.IsDisposed) return;
                    _featureTip.Hide(control);
                    if (ReferenceEquals(_activeFeatureTipControl, control)) _activeFeatureTipControl = null;
                };
        }

        /// <summary>
        /// 给控件及其所有子控件挂同一段说明。设置了说明的控件多为容器（面板、下拉框、按钮组），
        /// 只有递归下去，鼠标落在里面真正的输入控件上才会显示。
        /// </summary>
        private void AttachTipDeep(Control control, string text)
        {
            AttachTip(control, text);
            foreach (Control child in control.Controls) AttachTipDeep(child, text);
        }

        /// <summary>将同一功能说明绑定到控件及其子控件。</summary>
        private void AttachTipDeep(Control caption, Control control, string text)
        {
            AttachTip(caption, text);
            AttachTipDeep(control, text);
        }

        /// <summary>为设置控件绑定对应的功能说明。</summary>
        private void ApplyTips(Control root, ToolTip tip)
        {
            string current = tip.GetToolTip(root) ?? "";
            if (!string.IsNullOrWhiteSpace(current))
            {
                var key = (tip, root);
                if (!_originalTips.TryGetValue(key, out string? original))
                    _originalTips[key] = original = current;
                tip.SetToolTip(root, UiLanguage.T(original));
            }
            foreach (Control child in root.Controls) ApplyTips(child, tip);
        }

        /// <summary>切换页面前隐藏当前设置提示。</summary>
        private void HideSettingTips()
        {
            if (_activeFeatureTipControl is { IsDisposed: false } feature)
                _featureTip.Hide(feature);
            if (_activeDesignerTipControl is { IsDisposed: false } designer)
                toolTip1.Hide(designer);
            _activeFeatureTipControl = null;
            _activeDesignerTipControl = null;
        }
    }
}
