using LOL.Companion;
using System.Text.Json;

namespace LOL_GameAssistant.BaseViewForm;

// 菜单是电脑当前界面的投影。手机只选择本页序号，不传路径、皮肤参数、控件名或执行代码。
internal sealed class CompanionSkinPanel(string active)
{
    internal readonly record struct Reply(bool Ok, string Message, string Outcome)
    {
        public static Reply Done(string message, string outcome = "done") => new(true, message, outcome);
        public static Reply Blocked(string message) => new(false, message, "blocked");
        public static Reply Failed(string message) => new(false, message, "failed");
        public static Reply Unknown(string message) => new(false, message, "unknown");
    }

    internal delegate Task<Reply> Operation(string option, CancellationToken token);
    internal sealed record Item(ControlAction Action, Operation Run, int? OpenPage);
    private readonly Dictionary<string, Item> _items = [];
    private readonly Dictionary<string, SkinStatus> _statuses = [];
    private readonly List<object?> _local = [];
    internal string Active { get; } = active;
    internal ControlAction[] Actions => _items.Values.Select(i => i.Action).ToArray();
    internal SkinStatus[] Statuses => _statuses.Values.ToArray();
    internal string Context => JsonSerializer.Serialize(new { Active, _local, Actions });
    internal void Track(object? state) => _local.Add(state);

    internal bool TryGet(ControlCommand command, out Item item)
    {
        if (!_items.TryGetValue(command.Action, out item!) || !item.Action.Enabled) return false;
        return item.Action.Options is { Length: > 0 } choices
            ? choices.Any(o => o.Id == command.Option)
            : command.Option == "";
    }

    internal static string Label(string? text, int limit = 24)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\\') || text.Contains(":/") ||
            text.StartsWith('/') || text.Contains("../")) return "未命名";
        var label = new string(text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(limit).ToArray()).Trim();
        return label.Length == 0 ? "未命名" : label;
    }

    // 只收集可公开的阶段与界面选项。状态栏、后台异常和文件位置均不直接转发。
    internal void Status(string mode, string message, string level = "info") =>
        _statuses[mode] = new(mode, Clip(message, 128), level);

    private static string Clip(string text, int limit)
    {
        var value = new string(text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)).ToArray());
        return value.Length <= limit ? value : value[..(limit - 1)] + "…";
    }

    internal void Add(string id, string label, string? disabled, string hint, Operation run,
        int? open = null, ControlOption[]? options = null)
    {
        var action = new ControlAction(id, label, disabled == null, Clip(disabled ?? hint, 96),
            disabled == null ? options : null);
        _items.Add(id, new(action, run, open));
    }

    internal void Open(string mode, int page, string title, bool initialize) =>
        Add(mode + ".open", initialize ? "载入" + title : "查看电脑页面", null,
            initialize ? "在电脑加载该页面，完成后手机自动更新可用操作" : "切到电脑对应页面，不会改变开关",
            (_, _) => Task.FromResult(Reply.Done(initialize ? "已请求载入" + title + "，等待状态更新" : "已切到电脑端" + title + "页面")),
            open: page);

    // 预览、应用共享同一份分页选项。应用必须携带对应选项，不能沿用电脑控件的默认第一个值。
    internal void Choices<T>(string mode, string title, string? reason, string hint,
        IReadOnlyList<T> list, int requestedPage, Action<int> setPage, Func<T, string> name,
        Func<T, Reply> select, string confirmTitle = "", string? confirmReason = null, string confirmHint = "",
        Func<T, CancellationToken, Task<Reply>>? apply = null)
    {
        const int size = 8;
        int pages = Math.Max(1, (list.Count + size - 1) / size);
        int page = Math.Clamp(requestedPage, 0, pages - 1);
        var entries = list.Skip(page * size).Take(size).ToArray();
        var options = entries.Select((v, i) => new ControlOption("p" + i, Label(name(v)))).ToArray();
        var unavailable = reason ?? (entries.Length == 0 ? "此页没有可用选项" : null);
        T Resolve(string id) => entries[Array.FindIndex(options, o => o.Id == id)];
        Add(mode + ".apply", title, unavailable, (pages > 1 ? $"第 {page + 1} / {pages} 页 · " : "") + hint,
            (id, _) => Task.FromResult(select(Resolve(id))), options: options);
        if (apply != null)
            Add(mode + ".confirm", confirmTitle, unavailable ?? confirmReason, confirmHint,
                (id, token) => apply(Resolve(id), token), options: options);
        if (unavailable != null || pages == 1) return;
        void Navigate(string suffix, string text, int next)
        {
            if (next < 0 || next >= pages) return;
            Add(mode + suffix, text, null, $"共 {list.Count} 项", (_, _) =>
            {
                setPage(next);
                return Task.FromResult(Reply.Done($"已翻到第 {next + 1} 页"));
            });
        }
        Navigate(".previous", "上一页", page - 1);
        Navigate(".next", "下一页", page + 1);
    }
}
