using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>关于页：展示项目说明、版本更新和外部数据来源。</summary>
public partial class AboutForm
{
    private readonly AntdUI.Segmented _aboutNavigation = new() { Dock = DockStyle.Top, Height = 44, Full = true };
    private readonly List<TableLayoutPanel> _aboutCards = [];
    private readonly List<(Panel Page, TableLayoutPanel List)> _aboutLists = [];
    private readonly Dictionary<TableLayoutPanel, (int Width, int Dpi)> _measuredAboutLists = [];
    private bool _layingOutAbout;
    private static readonly string[] AboutTabs = ["功能说明", "常用网站"];

    /// <summary>组织关于页的说明、项目链接和数据来源卡片。</summary>
    private void BuildAboutUi()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 90, Padding = new Padding(18, 10, 18, 8) };
        header.Controls.Add(new AntdUI.Label
        {
            Text = "选人配置符文装备，局内查看双方信息，赛后查战绩和回放",
            Dock = DockStyle.Bottom,
            Height = 26,
            ForeColor = Color.DimGray,
            AutoEllipsis = true
        });
        header.Controls.Add(new AntdUI.Label
        {
            Text = "LOL 对局小助手",
            Dock = DockStyle.Top,
            Height = 38,
            Font = new Font(UiMetrics.FontFamily, 19, FontStyle.Bold),
            AutoEllipsis = true
        });
        foreach (string title in AboutTabs) _aboutNavigation.Items.Add(new AntdUI.SegmentedItem { Text = title });

        Panel features = CreateAboutPage("aboutFeatures", out TableLayoutPanel featureList);
        AddAboutCard(featureList, "首页与好友", "在首页查看自己的段位和近期战绩。到客户端工具查看好友在线状态、正在进行的对局及游戏时长。");
        AddAboutCard(featureList, "实时对局与局内面板", "查看双方段位、近期表现、KDA 和开黑标记。对局中按住面板快捷键，可查看双方的本局 KDA、补刀与视野得分。");
        AddAboutCard(featureList, "战绩查询与回放", "搜索或收藏玩家，按模式筛选并导出战绩。点开单局可查看装备、伤害、经济和视野数据，可用的回放可前往下载中心下载或观看。");
        AddAboutCard(featureList, "对局自动化", "按需开启自动匹配、接受、选禁和赛后操作。选人可设置英雄优先级、仅预选或补位跳过。可从排位、大乱斗或纯净辅助预设开始配置。");
        AddAboutCard(featureList, "一键符文与装备", "预选、选定或更换英雄时，可按模式和分路自动配置符文、召唤师技能及装备。优先使用匹配的个人方案，也可以手动选择 OP.GG 推荐。");
        AddAboutCard(featureList, "选人伴随窗与大乱斗备战席", "在客户端旁查看队友段位和近期战绩，快速选择符文装备。普通和海克斯大乱斗支持手动交换备战席英雄，也可设置优先级自动交换。");
        AddAboutCard(featureList, "海克斯增幅与 OCR", "在局内侧边栏按白银、黄金、棱彩查看增幅推荐。可在本机扫描当前三张增幅卡片，校正识别结果并比较胜率。");
        AddAboutCard(featureList, "KDA 评估与快捷喊话", "按近期同模式战绩评估 KDA。可在选人阶段发送我方汇总，在对局中发送双方汇总，也可用自定义热键发送常用短句。");
        AddAboutCard(featureList, "智能建议", "开启后可查看本机对局状态提醒。配置 AI 服务后，还可以查看行动建议、本局建议记录，并按需开启局内浮窗。");
        AddAboutCard(featureList, "奖励与魄罗商店", "在客户端工具领取可用奖励、处理待选奖励。魄罗商店可按类型批量勾选，提交后在后台兑换，完成时通知。");
        AddAboutCard(featureList, "lol休息室与开黑", "在公共频道聊天、查看在线成员和战绩播报，发布或报名同区开黑招募。可复制游戏 ID，在 LOL 客户端添加好友组队。");
        AddAboutCard(featureList, "下载中心", "管理助手更新、游戏外换肤资源、Pengu 视觉组件和对局回放。高性能模式启动后自动检查 Pengu 更新，节能模式在首次打开 Pengu 分类时检查。");
        AddAboutCard(featureList, "Pengu 视觉组件", "首次启动时自动从 Gitee 下载安装，后续可在下载中心从 Gitee 更新。可在客户端工具中设置段位角标、玩家数据、英雄克制和壁纸。");
        AddAboutCard(featureList, "高级功能", "提供实验性的游戏内皮肤切换、视距调整及其他外观选项。支持范围和使用提示以高级功能页面为准。");
        AddAboutCard(featureList, "客户端工具", "备份与恢复游戏设置，管理在线状态、签名、头像、挑战角标和生涯背景，也可查看英雄强度与大乱斗平衡数据。");
        AddAboutCard(featureList, "客户端、外观与窗口", "设置 LOL 安装目录和启动方式。助手界面支持主题、语言和透明度设置，可使用 LOL 海报或本地图片作为背景，并调节背景强度。");
        AddAboutCard(featureList, "日志、诊断与本地缓存", "查看客户端连接、游戏流程和功能运行结果，排查读取或操作失败。可在客户端工具查看和管理本地缓存。");

        Panel websites = CreateAboutPage("aboutWebsites", out TableLayoutPanel siteList);
        AddAboutCard(siteList, "OP.GG", "英雄统计、符文、出装与各模式数据。", "https://www.op.gg/");
        AddAboutCard(siteList, "aramgg", "海克斯大乱斗英雄及增幅胜率数据。", "https://aramgg.com/en/augments");
        AddAboutCard(siteList, "ARAMKit", "大乱斗英雄与增幅数据查询。", "https://aramkit.com/");
        AddAboutCard(siteList, "CommunityDragon", "英雄联盟社区资源与游戏数据项目。", "https://www.communitydragon.org/");
        AddAboutCard(siteList, "项目发布与更新记录", "查看完整发布包、版本记录和更新内容。", "https://github.com/shecong/LOL-GameAssistant/releases");
        AddAboutCard(siteList, "问题反馈与功能建议", "向项目提交问题、查看现有反馈和讨论改进。", "https://github.com/shecong/LOL-GameAssistant/issues");

        _aboutPages.Controls.Add(features);
        _aboutPages.Controls.Add(websites);
        _aboutNavigation.SelectIndexChanged += (_, e) =>
        {
            features.Visible = e.Value == 0;
            websites.Visible = e.Value == 1;
            LayoutAboutCards();
        };
        _aboutNavigation.SelectIndex = 0;
        features.Visible = true;
        websites.Visible = false;

        aboutFooter.Controls.Add(UpdateBadge.Create("AboutUpdateBadge", _openUrl));
        var joinGroup = new AntdUI.Button { Name = "JoinQqGroup", Text = $"加入QQ群 · {UpdateAvailableForm.QqGroupNumber}", AutoSize = true, Height = 36 };
        joinGroup.Click += (_, _) => OpenUrl(UpdateAvailableForm.QqGroupUrl);
        aboutFooter.Controls.Add(joinGroup);
        aboutFooter.Controls.Add(new AntdUI.Label
        {
            Name = "FreeSoftware",
            Text = "免费不要一分钱",
            AutoSizeMode = AntdUI.TAutoSize.Auto,
            Height = 36,
            TextAlign = ContentAlignment.MiddleLeft
        });
        Controls.Add(_aboutNavigation);
        Controls.Add(header);
        SizeChanged += (_, _) => LayoutAboutCards();
        DpiChangedAfterParent += (_, _) => LayoutAboutCards();
        VisibleChanged += (_, _) => { if (Visible) LayoutAboutCards(); };
        ApplyTheme(UiTheme.Palette);
        ApplyLanguage();
    }

    /// <summary>创建关于页使用的内容容器。</summary>
    private Panel CreateAboutPage(string name, out TableLayoutPanel list)
    {
        var page = new Panel { Name = name, Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12, 6, 12, 6) };
        list = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(4)
        };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.Controls.Add(list);
        _aboutLists.Add((page, list));
        var content = list;
        bool scrollUpdatePending = false;
        list.SizeChanged += (_, _) =>
        {
            LayoutAboutCards();
            // 分栏和文字换行会连续改变表格高度。等本轮布局完成再按最终高度更新滚动范围。
            if (scrollUpdatePending || !page.IsHandleCreated || page.Disposing) return;
            scrollUpdatePending = true;
            page.BeginInvoke(() =>
            {
                scrollUpdatePending = false;
                if (page.IsDisposed || content.IsDisposed) return;
                page.AutoScrollMinSize = new Size(0, content.Height + page.Padding.Vertical);
            });
        };
        return page;
    }

    /// <summary>向关于页追加带说明和链接的内容卡片。</summary>
    private void AddAboutCard(TableLayoutPanel list, string title, string description, string? url = null)
    {
        var card = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(16, 10, 16, 12),
            Margin = new Padding(0, 0, 0, 10)
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _aboutCards.Add(card);
        var heading = new AntdUI.Label
        {
            Text = title,
            TextMultiLine = true,
            Font = new Font(UiMetrics.FontFamily, 11, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 5)
        };
        var detail = new AntdUI.Label { Text = description, TextMultiLine = true, Margin = Padding.Empty };
        void InvalidateMeasurements(object? sender, EventArgs e)
        {
            _measuredAboutLists.Remove(list);
            LayoutAboutCards();
        }
        heading.TextChanged += InvalidateMeasurements;
        detail.TextChanged += InvalidateMeasurements;
        heading.FontChanged += InvalidateMeasurements;
        detail.FontChanged += InvalidateMeasurements;
        card.Controls.Add(heading, 0, 0);
        card.Controls.Add(detail, 0, 1);
        if (url != null)
        {
            var link = new AntdUI.Button { Text = "打开网站", Tag = url, AutoSize = true, Height = 34, Margin = new Padding(0, 8, 0, 0) };
            link.Click += (_, _) => OpenUrl(url);
            card.Controls.Add(link, 0, 2);
        }
        int row = list.RowCount++;
        list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        list.Controls.Add(card, 0, row);
    }

    /// <summary>按实际可用宽度排列卡片，文字变宽后允许行高回缩。</summary>
    private void LayoutAboutCards()
    {
        if (_layingOutAbout || IsDisposed) return;
        _layingOutAbout = true;
        try
        {
            int Scale(int value) => value * DeviceDpi / 96;
            _aboutNavigation.Height = Scale(48);
            foreach (var (page, list) in _aboutLists)
            {
                if (!page.Visible || list.Controls.Count == 0) continue;
                var measurement = (list.ClientSize.Width - list.Padding.Horizontal, DeviceDpi);
                if (_measuredAboutLists.TryGetValue(list, out var previous) && previous == measurement) continue;
                int columns = list.ClientSize.Width >= Scale(960) ? 2 : 1;
                list.SuspendLayout();
                try
                {
                    bool changeColumns = list.ColumnCount != columns;
                    if (changeColumns)
                    {
                        list.ColumnCount = columns;
                        list.ColumnStyles.Clear();
                        for (int column = 0; column < columns; column++)
                            list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
                        list.RowCount = (list.Controls.Count + columns - 1) / columns;
                        list.RowStyles.Clear();
                        for (int row = 0; row < list.RowCount; row++) list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    }
                    int columnWidth = Math.Max(1, (list.ClientSize.Width - list.Padding.Horizontal) / columns);
                    for (int index = 0; index < list.Controls.Count; index++)
                    {
                        var card = (TableLayoutPanel)list.Controls[index];
                        if (changeColumns) list.SetCellPosition(card, new TableLayoutPanelCellPosition(index % columns, index / columns));
                        card.Padding = new Padding(Scale(16), Scale(12), Scale(16), Scale(14));
                        card.Margin = new Padding(0, 0, columns > 1 && index % columns == 0 ? Scale(12) : 0, Scale(12));
                        int textWidth = Math.Max(1, columnWidth - card.Margin.Horizontal - card.Padding.Horizontal);
                        foreach (AntdUI.Label label in card.Controls.OfType<AntdUI.Label>())
                        {
                            label.MaximumSize = new Size(textWidth, 0);
                            label.MinimumSize = new Size(textWidth, 0);
                            // AntdUI's AutoSize measures these labels as one line even
                            // with MaximumSize. Measure wrapping at the final width.
                            Size measured = TextRenderer.MeasureText(label.Text, label.Font,
                                new Size(textWidth, int.MaxValue),
                                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
                            label.Size = new Size(textWidth, Math.Max(label.Font.Height, measured.Height) + Scale(6));
                        }
                    }
                    _measuredAboutLists[list] = measurement;
                }
                finally { list.ResumeLayout(true); }
            }
        }
        finally { _layingOutAbout = false; }
    }

    /// <summary>按当前语言刷新界面文本。</summary>
    public void ApplyLanguage()
    {
        for (int index = 0; index < AboutTabs.Length; index++)
            _aboutNavigation.Items[index].Text = UiLanguage.T(AboutTabs[index]);
        LayoutAboutCards();
    }

    /// <summary>将语义主题颜色应用到当前控件或窗口。</summary>
    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = palette.Surface;
        _aboutPages.BackColor = palette.Surface;
        foreach (var (page, list) in _aboutLists) page.BackColor = list.BackColor = palette.Surface;
        _aboutNavigation.ColorScheme = palette.IsDark ? AntdUI.TAMode.Dark : AntdUI.TAMode.Light;
        _aboutNavigation.BackColor = palette.SurfaceMuted;
        _aboutNavigation.ForeColor = palette.TextPrimary;
        // 按当前语言更新关于页中的标签文本。
        void SetLabels(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (child is AntdUI.Label label)
                {
                    label.ForeColor = palette.TextPrimary;
                    label.BackColor = Color.Transparent;
                }
                SetLabels(child);
            }
        }
        SetLabels(this);
        lblVersion.ForeColor = palette.TextSecondary;
        foreach (TableLayoutPanel card in _aboutCards)
        {
            card.BackColor = palette.SurfaceRaised;
            card.ForeColor = palette.TextPrimary;
        }
    }
}
