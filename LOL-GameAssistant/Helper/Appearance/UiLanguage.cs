using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LOL_GameAssistant.Helper;

/// <summary>Runtime Simplified Chinese, Traditional Chinese and English localization of WinForms controls.</summary>
internal static class UiLanguage
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> English = new(LoadEnglish);
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Reverse = new(BuildReverse);
    private static readonly Lazy<(Dictionary<char, Template[]> ByInitial, Template[] Unprefixed)> Dynamic = new(BuildTemplateIndex);

    private sealed class Template(string source, string translation)
    {
        internal readonly string Prefix = source[..source.IndexOf('{')];
        internal readonly Lazy<(Regex Pattern, string[] Tokens, string Translation)> Matcher =
            new(() => BuildPattern(source, translation));
    }

    private static readonly ConcurrentDictionary<Control, string> Originals = new();
    private static readonly ConcurrentDictionary<ComboBox, string[]> ComboOriginals = new();

    /// <summary>保存控件原始文本和翻译状态，支持语言往返切换。</summary>
    private sealed class TextState(string source, string applied)
    {
        public string Source = source;
        public string Applied = applied;
    }

    private static readonly ConditionalWeakTable<Control, Dictionary<string, TextState>> PropertyOriginals = new();
    private static readonly ConditionalWeakTable<ListViewItem, TextState[]> ListOriginals = new();
    private static readonly ConditionalWeakTable<ColumnHeader, TextState> ColumnOriginals = new();
    private static readonly ConditionalWeakTable<AntdUI.SegmentedItem, TextState> SegmentOriginals = new();

    private static readonly string[] LocalizedProperties =
        ["PlaceholderText", "CheckedText", "UnCheckedText", "PrefixText", "SuffixText", "AccessibleName"];

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> LocalizedPropertyCache = new();

    private static PropertyInfo[] GetLocalizedProperties(Type type) => LocalizedPropertyCache.GetOrAdd(type, key =>
        LocalizedProperties.Select(name => key.GetProperty(name))
            .Where(property => property is { CanRead: true, CanWrite: true } && property.PropertyType == typeof(string))
            .Cast<PropertyInfo>().ToArray());

    private static readonly Lazy<Dictionary<string, string>> Overrides = new(() => new(StringComparer.Ordinal)
    {
        ["玩家画像"] = "Player profile",
        ["启用流量监控"] = "Enable traffic monitoring",
        ["启用运行诊断"] = "Enable runtime diagnostics",
        ["今天暂无消息，向上滚动可加载历史。"] = "No messages today. Scroll up to load history.",
        ["已加载当天消息，向上滚动可查询更早记录。"] = "Today's messages loaded. Scroll up to view earlier messages.",
        ["流量监控与网络管控\n流量监控默认关闭，仅统计开启期间的流量。表格中的“允许联网”开关独立控制访问权限。\n统计 HTTP / WebSocket 正文，不含协议开销；本机通信单独列出，不代表游戏客户端自身的公网流量。"] = "Traffic monitoring and network access\nMonitoring is off by default and counts traffic while enabled. Allow network access switches independently control permissions.\nCounts HTTP / WebSocket payloads, excluding protocol overhead. Local communication is listed separately from the game client's external traffic.",
        ["流量监控已关闭，不统计流量；各模块联网权限仍然生效。"] = "Traffic monitoring is off. Network access permissions still apply.",
        ["运行诊断已开启。状态与诊断日志仅在开启期间记录。"] = "Runtime diagnostics is on. Status and diagnostic logs are recorded while enabled.",
        ["运行诊断默认关闭，不采集状态或写入诊断日志。需要排查问题时再开启。"] = "Runtime diagnostics is off by default. Enable it when troubleshooting to collect status and diagnostic logs.",
        ["对局"] = "Live Game",
        ["对局记录"] = "Match History",
        ["战绩查询"] = "Player Search",
        ["回到顶部"] = "Back to top",
        ["尝试观战"] = "Spectate",
        ["全部英雄"] = "All champions",
        ["全部结果"] = "All results",
        ["重置"] = "Reset",
        ["重开"] = "Remake",
        ["结果"] = "Result",
        ["英雄"] = "Champion",
        ["时长"] = "Duration",
        ["时间"] = "Date",
        ["☆ 收藏"] = "☆ Favorite",
        ["导出战绩"] = "Export matches",
        ["SGP · 摘要优先 / 详情按需"] = "SGP · Details on demand",
        ["好友"] = "Friends",
        ["设置"] = "Settings",
        ["智能建议"] = "Recommendations",
        ["运行诊断"] = "Diagnostics",
        ["客户端工具"] = "Client Tools",
        ["对局自动化"] = "Match Automation",
        ["助手端与数据"] = "Assistant & Data",
        ["外观与窗口"] = "Appearance & Window",
        ["性能模式"] = "Performance mode",
        ["性能模式："] = "Performance mode:",
        ["节能模式"] = "Power saver",
        ["高性能模式"] = "High performance",
        ["提前读取对局战绩，后台接收休息室消息"] = "Preload match data and receive chat in the background",
        ["按需加载对局和聊天，减少后台占用"] = "Load match data and chat on demand",
        ["预加载原画、符文推荐和近期战绩详情"] = "Preload skin art, rune suggestions and recent match details",
        ["原画和详情按需加载，离开 5 分钟后释放部分页面"] = "Load art and details on demand. Free idle pages after 5 min.",
        ["查看对局详情"] = "View match",
        ["双击查看完整对局详情"] = "Double-click for full match details",
        ["双击查看详情"] = "Double-click for details",
        ["等待重新连接"] = "Waiting to reconnect",
        ["等待 LOL 客户端"] = "Waiting for the League client",
        ["登录客户端后显示近期战绩"] = "Sign in to the League client to see recent matches",
        ["开启后按设定间隔刷新对局数据。高性能模式在选人和游戏中可后台刷新，节能模式仅在对局页可见时定时刷新。"] = "Periodically refresh match data. High performance also refreshes in the background during champion select and matches. Power saver only runs the timer while the match page is visible.",
        ["默认开启高性能模式，提前读取对局战绩并在后台接收休息室消息。关闭后使用节能模式，按需加载对局和聊天。"] = "High performance is on by default. It preloads match history and receives Lounge messages in the background. Turn it off to load matches and chat on demand in Power saver.",
        ["游戏路径与资源管理"] = "Game path and resources",
        ["下载中心"] = "Downloads",
        ["有更新"] = "Update available",
        ["前往下载中心"] = "Open Downloads",
        ["助手更新"] = "App Updates",
        ["游戏外换肤资源"] = "File Skin Resources",
        ["Pengu 视觉组件"] = "Pengu Visuals",
        ["Pengu 视觉组件 · 有更新"] = "Pengu Visuals · Update",
        ["Pengu 视觉组件有更新"] = "Pengu Visuals update available",
        ["发现新版 {0}（当前 {1}）。"] = "Update available {0} (installed {1}).",
        ["自动检查 Gitee 更新失败，可手动重试。"] = "Automatic Gitee update check failed. You can retry manually.",
        ["Gitee 发布页"] = "Gitee Releases",
        ["从 Gitee 安装 / 更新"] = "Install / Update from Gitee",
        ["刷新本地版本"] = "Refresh installed version",
        ["检查 Gitee 更新"] = "Check Gitee for Updates",
        ["本次打开的回放"] = "Recent replays",
        ["查看回放"] = "View Replay",
        ["助手下载安装地址"] = "App Installer URL",
        ["更新包下载地址"] = "Update Package URL",
        ["当前安装目录"] = "Current Install Folder",
        ["资源下载地址"] = "Resource Download URL",
        ["资源安装目录"] = "Resource Install Folder",
        ["下载与更新"] = "Download & Update",
        ["下载源"] = "Download source",
        ["资源位置"] = "Resource Locations",
        ["资源维护"] = "Resource Maintenance",
        ["皮肤包保存目录"] = "Skin Pack Output Folder",
        ["皮肤统计：开始生成后显示"] = "Skin counts will appear when generation starts",
        ["炫彩统计：开始生成后显示"] = "Chroma counts will appear when generation starts",
        ["生成皮肤包或清理历史文件。卸载资源不会修改游戏文件。"] = "Generate skin packs or clean up old files. Uninstalling resources does not change game files.",
        ["Gitee Loader 安装包地址"] = "Loader download from Gitee",
        ["Gitee 视觉插件地址"] = "Visual plugin download from Gitee",
        ["Loader 安装目录"] = "Loader Install Folder",
        ["当前 Loader 目录"] = "Current Loader Folder",
        ["视觉插件目录"] = "Visual Plugin Folder",
        ["客户端回放保存目录"] = "Client Replay Folder",
        ["刷新保存目录"] = "Refresh Replay Folder",
        ["卸载助手"] = "Uninstall App",
        ["卸载资源"] = "Uninstall Resources",
        ["卸载视觉插件"] = "Uninstall Visual Plugin",
        ["删除本地回放"] = "Delete Local Replay",
        ["检查独立换肤资源的版本，或导入已下载的 ZIP。"] = "Check for skin resource updates or import a downloaded ZIP.",
        ["输入对局 ID，或从战绩打开回放管理。"] = "Enter a match ID or open a replay from match history.",
        ["背景图片："] = "Background image:",
        ["启用背景图："] = "Use background image:",
        ["背景强度："] = "Background strength:",
        ["背景强度"] = "Background strength",
        ["选择 LOL 海报"] = "Choose LoL artwork",
        ["选择本地图片"] = "Choose local image",
        ["清除图片"] = "Clear image",
        ["未选择背景图片"] = "No background image selected",
        ["图片文件"] = "Image files",
        ["背景图片操作失败"] = "Could not change the background image",
        ["搜索英雄"] = "Search champions",
        ["皮肤海报"] = "Skin artwork",
        ["应用背景"] = "Apply background",
        ["未找到英雄"] = "No champions found",
        ["请选择英雄。读取海报需要连接 LOL 客户端。"] = "Select a champion. Connect to the LoL client to load artwork.",
        ["正在读取皮肤海报…"] = "Finding skin artwork…",
        ["没有读取到海报，请确认 LOL 客户端已连接。"] = "No artwork found. Check that the LoL client is connected.",
        ["默认原画"] = "Default artwork",
        ["正在加载海报…"] = "Loading artwork…",
        ["暂时无法获取这张海报。"] = "Could not load this artwork.",
        ["AI 与推荐"] = "AI & Recommendations",
        ["预选或选择英雄时自动替换符文和装备"] = "Automatically update runes and items when hovering or picking a champion",
        ["符文装备自动配置："] = "Automatic runes and items:",
        ["自动配置默认关闭，仅后台加载推荐。点击“一键选择符文装备”可手动配置；勾选后，在预选、选择或切换英雄时自动应用对应符文和装备。优先复用助手符文页，页面已满时替换当前可编辑页。"] = "Automatic setup is off by default and only preloads recommendations. Click Runes & Items to apply a build manually. Enable automatic setup to apply runes and items when hovering, picking or changing a champion. Reuse an assistant rune page first; if pages are full, replace the current editable page.",
        ["预选、选择或更换英雄时，按英雄、模式和分路自动应用个人方案或 OP.GG 推荐；个人方案未保存装备时补充推荐出装。同一英雄不重复写入，手动调整方案后保留选择。"] = "Apply a personal or OP.GG build for the champion, mode and role when hovering, picking or changing champions. Add recommended items when a personal preset has no items. Avoid repeated writes for the same champion and preserve manual choices.",
        ["选人阶段检测到已选英雄后后台加载 OP.GG 推荐；点击“一键配置”查看方案，不自动弹窗。"] = "Load OP.GG recommendations in the background after selecting a champion. Click Quick Setup to view builds; no automatic popup.",
        ["推荐方案已就绪，点击一键配置查看并应用。"] = "Recommendations are ready. Click Quick Setup to review and apply a build.",
        ["推荐后台加载失败，可点击一键配置重试。"] = "Background loading failed. Click Quick Setup to retry.",
        ["技能冷却计时 · 功能预览"] = "Skill Cooldown Timers · Preview",
        ["敌我召唤师技能冷却计时"] = "Ally and enemy summoner spell cooldown timers",
        ["我方英雄技能冷却计时"] = "Allied champion ability cooldown timers",
        ["敌方英雄技能冷却计时"] = "Enemy champion ability cooldown timers",
        ["召唤师技能："] = "Summoner spells:",
        ["我方英雄："] = "Allied champions:",
        ["敌方英雄："] = "Enemy champions:",
        ["功能状态："] = "Feature status:",
        ["该功能正在测试，即将上线"] = "This feature is being tested and is coming soon",
        ["该功能正在测试，即将上线。当前仅供预览，暂不支持启用。"] = "This feature is being tested and is coming soon. Preview only; it cannot be enabled yet.",
        ["选人时自动使用"] = "Auto apply during champion select",
        ["海克斯大乱斗 · 增幅侧边栏"] = "ARAM Mayhem · Augment Sidebar",
        ["海克斯增幅推荐"] = "Mayhem Augment Recommendations",
        ["开黑"] = "Premade",
        ["英雄选择阶段"] = "Champion Select",
        ["位于大厅"] = "In Lobby",
        ["正在匹配中"] = "Matchmaking",
        ["游戏对局进行中"] = "In Game",
        ["客户端未启动"] = "Client Not Running",
        ["界面语言："] = "Interface language:",
        ["中文"] = "Chinese",
        ["English"] = "English",
        ["保存后立即切换简体中文、繁体中文或英文界面。"] = "Switch immediately between Simplified Chinese, Traditional Chinese and English.",
        ["首页"] = "Home",
        ["喊话"] = "Quick Chat",
        ["开"] = "On",
        ["关"] = "Off",
        ["浅色"] = "Light",
        ["深色"] = "Dark",
        ["跟随系统"] = "Follow System",
        ["蓝方"] = "Blue Team",
        ["红方"] = "Red Team",
        ["单双排"] = "Solo/Duo",
        ["灵活组排"] = "Flex Queue",
        ["负场 -"] = "Losses -",
        ["胜场 -"] = "Wins -",
        ["近期战绩"] = "Recent Matches",
        ["排位信息"] = "Ranked Stats",
        ["玩家信息"] = "Player Profile",
        ["数据状态与当前局势"] = "Data & Current Game",
        ["返回当前玩家"] = "My Profile",
        ["我的战绩"] = "My Matches",
        ["查询玩家"] = "Search Player",
        ["单双排 未排位"] = "Solo/Duo · Unranked",
        ["灵活组排 未排位"] = "Flex · Unranked",
        ["窗口行为"] = "Window Behavior",
        ["置顶说明："] = "Pinning note:",
        ["英雄选择"] = "Champion Select",
        ["匹配与对局"] = "Matchmaking & Games",
        ["我的符文方案"] = "My Rune Presets",
        ["AI 时间线建议"] = "AI Timeline Advice",
        ["自动匹配："] = "Auto queue:",
        ["自动接受："] = "Auto accept:",
        ["对局自动刷新："] = "Auto refresh match:",
        ["自动禁英雄："] = "Auto ban champions:",
        ["自动选英雄："] = "Auto pick champion:",
        ["禁用英雄列表："] = "Ban priority:",
        ["选用英雄列表："] = "Pick priority:"
    });

    private static IReadOnlyDictionary<string, string> BuildReverse()
    {
        var reverse = new Dictionary<string, string>(English.Value.Count + Overrides.Value.Count, StringComparer.Ordinal);
        // Keep the first original for a shared translation, including across both tables.
        foreach (var (source, translation) in English.Value.Concat(Overrides.Value))
            if (!string.IsNullOrWhiteSpace(translation)) reverse.TryAdd(translation, source);
        return reverse;
    }

    private static string _mode = "zh-CN";
    [ThreadStatic] private static bool _updating;
    private static bool _started;

    // Invalidated/Disposed can arrive from different UI threads. Keep the owning
    // thread with each entry so an idle loop never updates another thread's control.
    private static readonly ConcurrentDictionary<Control, int> Dirty = new();

    public static event EventHandler? Changed;

    /// <summary>判断当前界面语言是否为英文。</summary>
    public static bool IsEnglish => _mode == "en-US";

    public static bool IsTraditionalChinese => _mode == "zh-TW";
    public static string Mode => _mode;

    /// <summary>刷新当前对象展示的状态或数据。</summary>
    public static void Refresh() => ApplyOpenForms(true);

    internal static void Refresh(Control root) => Attach(root, true);

    internal static void EnsureAttached(Control root)
    {
        // ControlAdded already wired the tree in a live host. Other languages
        // still need a pass for properties populated by the page's Load event.
        if (_mode != "zh-CN" || !Originals.ContainsKey(root)) Attach(root, true);
    }

    /// <summary>启动当前服务或组件的运行流程。</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        System.Windows.Forms.Application.Idle += ProcessIdle;
        System.Windows.Forms.Application.ApplicationExit += Stop;
    }

    private static void ProcessIdle(object? sender, EventArgs args)
    {
        ApplyOpenForms(false);
        if (Dirty.IsEmpty) return;
        foreach (var (control, threadId) in Dirty.ToArray())
        {
            if (threadId != Environment.CurrentManagedThreadId) continue;
            if (!Dirty.TryRemove(control, out _) || control.IsDisposed || control.Disposing) continue;
            ApplyProperties(control);
            if (control is ComboBox box) ApplyCombo(box);
            if (control is ListView list) ApplyList(list);
        }
    }

    private static void Stop(object? sender, EventArgs args)
    {
        System.Windows.Forms.Application.Idle -= ProcessIdle;
        System.Windows.Forms.Application.ApplicationExit -= Stop;
        Dirty.Clear();
        _started = false;
    }

    /// <summary>切换当前显示模式并通知相关订阅者。</summary>
    public static void SetMode(string? mode)
    {
        string normalized = string.Equals(mode, "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US"
            : string.Equals(mode, "zh-TW", StringComparison.OrdinalIgnoreCase) ? "zh-TW" : "zh-CN";
        if (_mode == normalized) return;
        _mode = normalized;
        ApplyOpenForms(true);
        if (Changed is not { } changed) return;
        foreach (EventHandler handler in changed.GetInvocationList())
        {
            if (handler.Target is not Control control)
            {
                handler(null, EventArgs.Empty);
                continue;
            }

            if (!control.IsHandleCreated || control.IsDisposed || control.Disposing) continue;
            void Notify()
            {
                if (control.IsHandleCreated && !control.IsDisposed && !control.Disposing)
                    handler(null, EventArgs.Empty);
            }

            if (!control.InvokeRequired) Notify();
            else
            {
                try { control.BeginInvoke(Notify); }
                catch (InvalidOperationException) when (control.IsDisposed || !control.IsHandleCreated) { }
            }
        }
    }

    /// <summary>将原始界面文本转换为当前语言的文本。</summary>
    public static string T(string? source)
    {
        if (string.IsNullOrEmpty(source)) return source ?? "";
        if (IsTraditionalChinese)
            return ConvertChinese(source, traditional: true);
        if (!IsEnglish) return source;
        if (Overrides.Value.TryGetValue(source, out string? corrected)) return corrected;
        if (English.Value.TryGetValue(source, out string? exact)) return exact;
        if (source.StartsWith("对局详情 · ", StringComparison.Ordinal))
            return string.Join(" · ", source.Split(" · ").Select(T));
        if (!source.Any(IsChinese)) return source;
        var (byInitial, unprefixed) = Dynamic.Value;
        foreach (var template in byInitial.GetValueOrDefault(source[0], unprefixed))
        {
            if (!source.StartsWith(template.Prefix, StringComparison.Ordinal)) continue;
            var (pattern, tokens, translated) = template.Matcher.Value;
            Match match = pattern.Match(source);
            if (!match.Success) continue;
            string rendered = translated;
            for (int index = 0; index < tokens.Length && index + 1 < match.Groups.Count; index++)
                rendered = rendered.Replace(tokens[index], match.Groups[index + 1].Value,
                    StringComparison.Ordinal);
            return rendered;
        }
        return source;
    }

    /// <summary>翻译包含动态片段的组合文本。</summary>
    private static string TranslateComposite(string source)
    {
        string exact = T(source);
        if (!IsEnglish || exact != source) return exact;
        string[] lines = source.Replace("\r\n", "\n").Split('\n');
        string[] prefixes = ["状态：", "说明：", "阶段：", "模式：", "英雄：", "游戏时间：",
            "当前金币：", "已购装备：", "可见敌方阵容：", "依据：", "来源："];
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            string? prefix = prefixes.FirstOrDefault(item => line.StartsWith(item, StringComparison.Ordinal));
            lines[index] = prefix == null ? T(line) : T(prefix) + T(line[prefix.Length..]);
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>将当前语言设置应用到已打开的窗口。</summary>
    private static void ApplyOpenForms(bool refresh)
    {
        if (_updating) return;
        foreach (Form form in System.Windows.Forms.Application.OpenForms.Cast<Form>().ToArray())
        {
            if (form.IsDisposed || form.Disposing) continue;
            if (form.InvokeRequired)
            {
                if (refresh)
                {
                    try { form.BeginInvoke(() => Attach(form, true)); }
                    catch (InvalidOperationException) when (form.IsDisposed || !form.IsHandleCreated) { }
                }
                continue;
            }
            if (refresh || !Originals.ContainsKey(form)) Attach(form, refresh);
        }
    }

    /// <summary>绑定目标控件或窗口的相关事件。</summary>
    private static void Attach(Control control, bool refresh = false)
    {
        if (control.IsDisposed || control.Disposing) return;
        bool newlyAttached = !Originals.ContainsKey(control);
        if (!newlyAttached && !refresh) return;
        if (newlyAttached)
        {
            Originals[control] = RecoverOriginal(control.Text);
            control.TextChanged += ControlTextChanged;
            if (control is ComboBox or ListView or AntdUI.Segmented || GetLocalizedProperties(control.GetType()).Length > 0)
            {
                int threadId = Environment.CurrentManagedThreadId;
                control.Invalidated += (_, _) =>
                {
                    // Source strings are simplified Chinese. Mode changes explicitly
                    // traverse the tree, so repainting alone needs no translation there.
                    if (!_updating && _mode != "zh-CN" && !control.IsDisposed && !control.Disposing)
                        Dirty.TryAdd(control, threadId);
                };
            }
            control.ControlAdded += (_, args) => { if (args.Control is { } added) Attach(added); };
            control.Disposed += (_, _) =>
            {
                Originals.TryRemove(control, out _);
                Dirty.TryRemove(control, out _);
                if (control is ComboBox combo) ComboOriginals.TryRemove(combo, out _);
            };
        }
        if (newlyAttached || refresh)
        {
            ApplyText(control);
            ApplyProperties(control);
            if (control is ComboBox box) ApplyCombo(box);
            if (control is ListView list) ApplyList(list);
        }
        foreach (Control child in control.Controls) Attach(child, refresh);
    }

    /// <summary>控件文本变化后同步其本地化状态。</summary>
    private static void ControlTextChanged(object? sender, EventArgs args)
    {
        if (_updating || sender is not Control control || control.IsDisposed) return;
        Originals[control] = RecoverOriginal(control.Text);
        ApplyText(control);
    }

    /// <summary>为控件设置当前语言对应的显示文本。</summary>
    private static void ApplyText(Control control)
    {
        if (control is TextBoxBase textBox && !textBox.ReadOnly) return;
        if (control is ComboBox or AntdUI.Input) return;
        if (!Originals.TryGetValue(control, out string? original)) return;
        string desired = control is RichTextBox ? TranslateComposite(original) : T(original);
        if (control.Text == desired) return;
        _updating = true;
        try { control.Text = desired; }
        finally { _updating = false; }
    }

    /// <summary>翻译下拉选择控件中的条目。</summary>
    private static void ApplyCombo(ComboBox box)
    {
        if (!ComboOriginals.TryGetValue(box, out string[]? original) || original.Length != box.Items.Count)
        {
            original = box.Items.Cast<object>().Select(item => RecoverOriginal(item.ToString() ?? "")).ToArray();
            ComboOriginals[box] = original;
        }
        if (box.Items.Count != original.Length) return;
        int selected = box.SelectedIndex;
        _updating = true;
        try
        {
            for (int index = 0; index < original.Length; index++)
                if (box.Items[index] is string && !string.Equals(box.Items[index]?.ToString(), T(original[index]), StringComparison.Ordinal))
                    box.Items[index] = T(original[index]);
            if (selected >= 0 && box.SelectedIndex != selected) box.SelectedIndex = selected;
        }
        finally { _updating = false; }
    }

    /// <summary>翻译控件中除主文本外的相关文字属性。</summary>
    private static void ApplyProperties(Control control)
    {
        if (control is AntdUI.Segmented segmented)
        {
            _updating = true;
            try
            {
                foreach (AntdUI.SegmentedItem item in segmented.Items)
                {
                    var state = SegmentOriginals.GetValue(item, value => new TextState(RecoverOriginal(value.Text ?? ""), value.Text ?? ""));
                    if (item.Text != state.Applied) state.Source = RecoverOriginal(item.Text ?? "");
                    string desired = T(state.Source);
                    if (item.Text != desired) item.Text = desired;
                    state.Applied = desired;
                }
            }
            finally { _updating = false; }
        }
        Dictionary<string, TextState> originals = PropertyOriginals.GetOrCreateValue(control);
        foreach (var property in GetLocalizedProperties(control.GetType()))
        {
            string name = property.Name;
            string current = property.GetValue(control) as string ?? "";
            if (current.Length == 0 && !originals.ContainsKey(name)) continue;
            if (!originals.TryGetValue(name, out TextState? state))
                originals[name] = state = new TextState(RecoverOriginal(current), current);
            else if (current != state.Applied)
                state.Source = RecoverOriginal(current);
            string desired = T(state.Source);
            if (string.Equals(current, desired, StringComparison.Ordinal))
            {
                state.Applied = desired;
                continue;
            }
            try { property.SetValue(control, desired); state.Applied = desired; }
            catch { /* Some third-party controls reject assignments during handle creation. */ }
        }
    }

    /// <summary>翻译列表控件中的显示条目。</summary>
    private static void ApplyList(ListView list)
    {
        foreach (ListViewItem item in list.Items)
        {
            TextState[] states = ListOriginals.GetValue(item,
                value => value.SubItems.Cast<ListViewItem.ListViewSubItem>()
                    .Select(part => new TextState(RecoverOriginal(part.Text), part.Text)).ToArray());
            for (int index = 0; index < states.Length && index < item.SubItems.Count; index++)
            {
                TextState state = states[index];
                if (item.SubItems[index].Text != state.Applied) state.Source = RecoverOriginal(item.SubItems[index].Text);
                string desired = T(state.Source);
                if (item.SubItems[index].Text != desired) item.SubItems[index].Text = desired;
                state.Applied = desired;
            }
        }
        foreach (ColumnHeader column in list.Columns)
        {
            TextState state = ColumnOriginals.GetValue(column,
                value => new TextState(RecoverOriginal(value.Text), value.Text));
            if (column.Text != state.Applied) state.Source = RecoverOriginal(column.Text);
            string desired = T(state.Source);
            if (column.Text != desired) column.Text = desired;
            state.Applied = desired;
        }
    }

    /// <summary>检查文本中是否包含中文字符。</summary>
    private static bool IsChinese(char c) => c is >= '\u3400' and <= '\u9fff';

    /// <summary>从当前文本和已保存状态中恢复原始文案。</summary>
    private static string RecoverOriginal(string? text)
    {
        // Some native/third-party controls return null before their text is initialized.
        // Normalize here so attaching or refreshing any page never uses a null dictionary key.
        if (string.IsNullOrEmpty(text)) return "";
        if (Reverse.Value.TryGetValue(text, out string? original)) return original;
        return IsTraditionalChinese ? ConvertChinese(text, traditional: false) : text;
    }

    // Unicode mapping works without installing a Chinese code page or language pack.
    private static string ConvertChinese(string source, bool traditional)
    {
        if (!source.Any(IsChinese)) return source;
        const uint simplifiedChinese = 0x02000000, traditionalChinese = 0x04000000;
        uint flags = traditional ? traditionalChinese : simplifiedChinese;
        int length = LCMapStringEx("zh-CN", flags, source, source.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (length == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var result = new char[length];
        int written = LCMapStringEx("zh-CN", flags, source, source.Length, result, result.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (written == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return new string(result, 0, written);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int LCMapStringEx(string localeName, uint flags, string source, int sourceLength,
        [Out] char[]? destination, int destinationLength, IntPtr versionInformation, IntPtr reserved, IntPtr sortHandle);

    private static (Dictionary<char, Template[]> ByInitial, Template[] Unprefixed) BuildTemplateIndex()
    {
        var ordered = English.Value.Where(entry => entry.Key.Contains('{') && entry.Key.Any(IsChinese))
            .OrderByDescending(entry => entry.Key.Length)
            .Select(entry => new Template(entry.Key, entry.Value)).ToArray();
        // Templates beginning with a placeholder can match any initial. Keep them
        // interleaved in the original priority order, sharing each lazy matcher.
        var unprefixed = ordered.Where(t => t.Prefix.Length == 0).ToArray();
        var byInitial = ordered.Where(t => t.Prefix.Length != 0).Select(t => t.Prefix[0]).Distinct()
            .ToDictionary(c => c, c => ordered.Where(t => t.Prefix.Length == 0 || t.Prefix[0] == c).ToArray());
        return (byInitial, unprefixed);
    }

    /// <summary>为包含动态片段的文本构建匹配模式。</summary>
    private static (Regex Pattern, string[] Tokens, string Translation) BuildPattern(string source, string translation)
    {
        MatchCollection matches = Regex.Matches(source, @"\{[^{}]+\}");
        var pattern = new System.Text.StringBuilder("^");
        int cursor = 0;
        foreach (Match match in matches)
        {
            pattern.Append(Regex.Escape(source[cursor..match.Index])).Append("(.+?)");
            cursor = match.Index + match.Length;
        }
        pattern.Append(Regex.Escape(source[cursor..])).Append('$');
        return (new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant),
            matches.Select(match => match.Value).ToArray(), translation);
    }

    /// <summary>读取内置英文翻译表。</summary>
    private static IReadOnlyDictionary<string, string> LoadEnglish()
    {
        try
        {
            string file = Path.Combine(AppContext.BaseDirectory, "Resources", "locale-en.json");
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))
                ?? new Dictionary<string, string>();
        }
        catch { return new Dictionary<string, string>(); }
    }
}
