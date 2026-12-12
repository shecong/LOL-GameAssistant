using LOL_GameAssistant.Domain.Settings;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using WindowsInput;
using WindowsInput.Events;

namespace LOL_GameAssistant.Helper;

/// <summary>在对局窗口前台执行 ZuAnBot 使用的 WindowsInput 聊天按键序列。</summary>
public sealed class QuickMessageSenderController : IDisposable
{
    private DateTime _lastSentAtUtc = DateTime.MinValue;
    private int _sending;

    /// <summary>初始化 QuickMessageSenderController 的实例状态，并保存传入的依赖或数据。</summary>
    public QuickMessageSenderController(Form owner)
    { }

    /// <summary>测试游戏聊天输入是否能被当前方式打开。</summary>
    public async Task<GameShoutSendResult> TestChatOpenAsync()
    {
        GameShoutSendResult? focusError = await FocusGameAsync();
        if (focusError.HasValue) return focusError.Value;

        try
        {
            await Simulate.Events().Click(KeyCode.Enter).Wait(100).Invoke();
            RuntimeDiagnostics.Report("游戏回车测试", "按键已注入", "WindowsInput 点击 Enter；请目视确认游戏聊天框是否打开");
            return new(true, "已通过 WindowsInput 注入一次回车；请确认聊天框是否打开。");
        }
        catch (Exception ex)
        {
            RuntimeDiagnostics.Report("游戏回车测试", "输入失败", ex.Message);
            return new(false, $"回车测试失败：{ex.Message}");
        }
    }

    /// <summary>将用户选择的消息发送到游戏聊天。</summary>
    public async Task<GameShoutSendResult> SendSelectedToGameAsync(string message, bool sendToAll,
        bool useClipboard, bool perCharacter, int minimumIntervalSeconds, int typingDelayMilliseconds = 0)
    {
        string body = message.Trim();
        if (body.Length == 0 || body.Length > 500)
            return new(false, "短句为空或超过 500 字。");
        if (Volatile.Read(ref _sending) != 0)
            return new(false, "上一条喊话仍在发送，请稍候。");

        int interval = Math.Clamp(minimumIntervalSeconds, 2, 30);
        TimeSpan elapsed = DateTime.UtcNow - _lastSentAtUtc;
        if (elapsed.TotalSeconds < interval)
            return new(false, $"发送冷却中，还需等待 {Math.Max(1, interval - (int)Math.Floor(elapsed.TotalSeconds))} 秒。");

        GameShoutSendResult? focusError = await FocusGameAsync();
        if (focusError.HasValue) return focusError.Value;
        return await SendOnceAsync(body, sendToAll, useClipboard, perCharacter, interval, typingDelayMilliseconds);
    }

    /// <summary>按选中顺序发送多条游戏聊天消息。</summary>
    public Task<GameShoutSendResult> SendSelectedBatchToGameAsync(IReadOnlyList<string> phrases,
        bool sendToAll, bool useClipboard, bool perCharacter, int minimumIntervalSeconds, int typingDelayMilliseconds = 0)
    {
        if (phrases.Count is < 1 or > 10 ||
            phrases.Any(phrase => string.IsNullOrWhiteSpace(phrase) || phrase.Trim().Length > 500))
            return Task.FromResult(new GameShoutSendResult(false, "请选择 1–10 条不超过 500 字的短句。"));
        List<string> messages = phrases.SelectMany(phrase => BuildMessages(phrase.Trim(), perCharacter)).ToList();
        if (messages.Count > 40)
            return Task.FromResult(new GameShoutSendResult(false, "逐字批量发送最多支持 40 字，请减少选中短句。"));
        return SendBatchToGameAsync(messages, sendToAll, useClipboard,
            minimumIntervalSeconds, description: "一键喊话", maximumMessages: 40,
            fastBatch: true, typingDelayMilliseconds: typingDelayMilliseconds);
    }

    /// <summary>按同一游戏内喊话序列依次发送多条短消息。</summary>
    public async Task<GameShoutSendResult> SendBatchToGameAsync(IReadOnlyList<string> messages,
        bool sendToAll, bool useClipboard, int minimumIntervalSeconds, bool requireForeground = false,
        string description = "双方 KDA 汇总", int maximumMessages = 10, bool fastBatch = false,
        Func<Task<GameShoutSendResult>>? afterSend = null, int typingDelayMilliseconds = 0,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (messages.Count == 0 || messages.Count > maximumMessages ||
            messages.Any(string.IsNullOrWhiteSpace))
            return new(false, $"{description}内容为空或消息数量过多。");
        // 热键和界面按钮可能同时触发；只允许一个发送流程注入按键，避免聊天序列交错。
        if (Interlocked.Exchange(ref _sending, 1) != 0)
            return new(false, "另一条游戏内喊话正在发送。");

        try
        {
            int interval = Math.Clamp(minimumIntervalSeconds, 2, 30);
            TimeSpan elapsed = DateTime.UtcNow - _lastSentAtUtc;
            if (elapsed.TotalSeconds < interval)
                await Task.Delay(TimeSpan.FromSeconds(interval - elapsed.TotalSeconds), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // 自动 KDA 只在用户已经切到游戏时发送，避免后台抢焦点和加载画面吞键。
            if (requireForeground && !IsLeagueGameForeground())
                return new(false, "等待游戏窗口进入前台。");
            GameShoutSendResult? focusError = requireForeground ? null : await FocusGameAsync();
            if (focusError.HasValue) return focusError.Value;
            for (int index = 0; index < messages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 每条消息发送前重新检查焦点；用户切到其他程序后立即停止剩余输入。
                if (!IsLeagueGameForeground())
                    return new(false, $"游戏失去前台焦点；{description}已注入 {index}/{messages.Count} 条。", index);
                string text = sendToAll ? "/all " + messages[index] : messages[index];
                GameShoutSendResult result = await SendChatLineAsync(text, useClipboard,
                    fastBatch ? 50 : 100, fastInput: fastBatch, typingDelayMilliseconds: typingDelayMilliseconds);
                if (!result.Succeeded) return result with
                {
                    SentCount = index,
                    Message = $"{result.Message} {description}已注入 {index}/{messages.Count} 条。"
                };
                _lastSentAtUtc = DateTime.UtcNow;
                RuntimeDiagnostics.Report(description + "进度", "按键已注入",
                    $"{index + 1}/{messages.Count} 条；{messages[index].Length} 个字符；游戏端没有送达回执");
                if (index < messages.Count - 1)
                    await Task.Delay(fastBatch ? 250 : interval * 1000, cancellationToken);
            }
            RuntimeDiagnostics.Report(description, "按键已注入",
                $"已通过 WindowsInput 依次注入 {messages.Count} 条；游戏端没有送达回执");
            if (afterSend != null) return await afterSend();
            return new(true, $"已注入{description}（{messages.Count} 条）；请在游戏聊天中确认。", messages.Count);
        }
        finally { Volatile.Write(ref _sending, 0); }
    }

    /// <summary>尝试将游戏窗口切换到前台以接受聊天输入。</summary>
    private async Task<GameShoutSendResult?> FocusGameAsync()
    {
        if (IsLeagueGameForeground()) return null;

        using Process? game = Process.GetProcessesByName("League of Legends")
            .FirstOrDefault(process => process.MainWindowHandle != IntPtr.Zero);
        if (game == null)
            return new GameShoutSendResult(false, "未找到正在运行的英雄联盟对局。");

        SetForegroundWindow(game.MainWindowHandle);
        for (int attempt = 0; attempt < 8 && !IsLeagueGameForeground(); attempt++)
            await Task.Delay(200);
        if (!IsLeagueGameForeground())
            return new GameShoutSendResult(false, "游戏窗口未获得前台焦点；可在游戏内用快捷键喊话。");

        // 按钮切换到全屏游戏后，给游戏一段时间恢复输入焦点。
        await Task.Delay(900);
        return IsLeagueGameForeground()
            ? null
            : new GameShoutSendResult(false, "等待输入焦点时游戏窗口离开前台，未发送。");
    }

    /// <summary>执行一次游戏聊天消息发送。</summary>
    private async Task<GameShoutSendResult> SendOnceAsync(string message, bool sendToAll,
        bool useClipboard, bool perCharacter, int minimumIntervalSeconds, int typingDelayMilliseconds)
    {
        if (Interlocked.Exchange(ref _sending, 1) != 0)
            return new(false, "上一条喊话仍在发送，请稍候。");

        try
        {
            TimeSpan elapsed = DateTime.UtcNow - _lastSentAtUtc;
            if (elapsed.TotalSeconds < minimumIntervalSeconds)
                return new(false, "发送冷却中，请稍候再试。");
            if (!IsLeagueGameForeground())
                return new(false, "英雄联盟对局窗口不在前台，未发送。");

            List<string> messages = BuildMessages(message, perCharacter);
            if (messages.Count == 0)
                return new(false, "短句没有可发送的文字。");
            if (messages.Count > 40)
                return new(false, "逐字发送最多支持 40 字，请缩短短句。");

            for (int index = 0; index < messages.Count; index++)
            {
                if (!IsLeagueGameForeground())
                    return new(false, $"游戏失去前台焦点；已注入 {index} 条，后续未发送。");

                string text = sendToAll ? "/all " + messages[index] : messages[index];
                GameShoutSendResult result = await SendChatLineAsync(text, useClipboard,
                    typingDelayMilliseconds: typingDelayMilliseconds);
                if (!result.Succeeded) return result;
                if (index == 0) _lastSentAtUtc = DateTime.UtcNow;
            }

            RuntimeDiagnostics.Report("快捷消息", "按键已注入",
                $"WindowsInput Enter → 文字 → Enter；{messages.Count} 条；游戏端没有送达回执");
            return new(true, $"已执行 {messages.Count} 次游戏聊天按键序列；请确认聊天内容是否出现。");
        }
        finally
        {
            Volatile.Write(ref _sending, 0);
        }
    }

    /// <summary>根据输入条目组织待发送的消息集合。</summary>
    private static List<string> BuildMessages(string message, bool perCharacter)
    {
        if (!perCharacter) return [message];
        var messages = new List<string>();
        // 按 Unicode 文本元素拆分，保留组合字符及代理对，避免逐字发送破坏字符。
        TextElementEnumerator enumerator = StringInfo.GetTextElementEnumerator(message);
        while (enumerator.MoveNext())
        {
            string character = enumerator.GetTextElement();
            if (!string.IsNullOrWhiteSpace(character)) messages.Add(character);
        }
        return messages;
    }

    /// <summary>打开聊天输入框，输入一行文本并提交。</summary>
    private static async Task<GameShoutSendResult> SendChatLineAsync(string text, bool useClipboard,
        int stepDelayMilliseconds = 100, bool fastInput = false, int typingDelayMilliseconds = 0)
    {
        ClipboardSnapshot originalClipboard = default;
        bool clipboardChanged = false;
        // 长文案仍只提交一次，但给游戏足够的时间处理打开、输入和粘贴事件。
        bool longMessage = !fastInput && text.Length > 80;
        int inputDelay = longMessage ? Math.Max(250, stepDelayMilliseconds) : stepDelayMilliseconds;
        int submitDelay = longMessage ? Math.Max(400, stepDelayMilliseconds) : stepDelayMilliseconds;
        int typingDelay = Math.Clamp(typingDelayMilliseconds, 0, AssistantSettings.MaximumQuickShoutTypingDelayMilliseconds);
        try
        {
            if (useClipboard)
            {
                originalClipboard = CaptureClipboard();
                Clipboard.SetText(text);
                clipboardChanged = true;
                await Simulate.Events()
                    .Click(KeyCode.Enter).Wait(inputDelay)
                    .ClickChord(KeyCode.Control, KeyCode.A).Click(KeyCode.Backspace).Wait(inputDelay)
                    .ClickChord(KeyCode.Control, KeyCode.V).Wait(submitDelay)
                    .Click(KeyCode.Enter).Wait(stepDelayMilliseconds)
                    .Invoke();
            }
            else
            {
                var input = Simulate.Events()
                    .Click(KeyCode.Enter).Wait(inputDelay)
                    .ClickChord(KeyCode.Control, KeyCode.A).Click(KeyCode.Backspace).Wait(inputDelay);
                if (typingDelay > 0)
                {
                    await input.Invoke();
                    TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
                    while (elements.MoveNext())
                    {
                        if (!IsLeagueGameForeground())
                            return new(false, "游戏失去前台焦点，当前消息未提交。");
                        await Simulate.Events().Click(elements.GetTextElement()).Invoke();
                        await Task.Delay(typingDelay);
                    }
                    await Task.Delay(submitDelay);
                    if (!IsLeagueGameForeground())
                        return new(false, "游戏失去前台焦点，当前消息未提交。");
                    await Simulate.Events().Click(KeyCode.Enter).Wait(inputDelay).Invoke();
                }
                else
                {
                    if (longMessage)
                    {
                        // 在同一个聊天输入框内逐个文本元素输入；中途不按回车，也不拆成多条消息。
                        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
                        while (elements.MoveNext()) input.Click(elements.GetTextElement()).Wait(10);
                    }
                    else input.Click(text);
                    await input.Wait(submitDelay).Click(KeyCode.Enter).Wait(inputDelay).Invoke();
                }
            }
            RuntimeDiagnostics.Report("游戏聊天输入", "按键已注入",
                $"正文 {text.Length} 个 UTF-16 字符；方式 {(useClipboard ? "粘贴" : typingDelay > 0 ? $"模拟键盘（{typingDelay} 毫秒/字）" : longMessage ? "缓速输入" : "直接输入")}；整条提交一次；游戏端没有送达回执");
            return new(true, "聊天按键序列已执行。");
        }
        catch (Exception ex)
        {
            Program.GameMain.infoMsg.AddMsg($"游戏内喊话失败：{ex.Message}");
            RuntimeDiagnostics.Report("快捷消息", "输入失败", ex.Message);
            return new(false, $"游戏内喊话失败：{ex.Message}");
        }
        finally
        {
            if (clipboardChanged) RestoreClipboard(originalClipboard, text);
        }
    }

    /// <summary>保存发送操作前的剪贴板内容。</summary>
    private static ClipboardSnapshot CaptureClipboard()
    {
        try
        {
            return Clipboard.ContainsText()
                ? new ClipboardSnapshot(true, Clipboard.GetText())
                : new ClipboardSnapshot(false, null);
        }
        catch (ExternalException)
        {
            return new ClipboardSnapshot(false, null);
        }
    }

    /// <summary>发送完成后恢复原有剪贴板内容。</summary>
    private static void RestoreClipboard(ClipboardSnapshot snapshot, string sentText)
    {
        try
        {
            if (!Clipboard.ContainsText() || !string.Equals(Clipboard.GetText(), sentText, StringComparison.Ordinal)) return;
            if (snapshot.HasText && snapshot.Text != null) Clipboard.SetText(snapshot.Text);
            else Clipboard.Clear();
        }
        catch (ExternalException)
        {
            RuntimeDiagnostics.Report("快捷消息", "按键已注入", "无法恢复原剪贴板内容");
        }
    }

    /// <summary>判断当前前台进程是否为游戏进程。</summary>
    private static bool IsLeagueGameForeground()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return false;
        GetWindowThreadProcessId(window, out uint processId);
        if (processId == 0) return false;
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("League of Legends", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>释放当前对象持有的资源，结束相关事件订阅或后台任务。</summary>
    public void Dispose()
    { }

    /// <summary>游戏聊天发送前保存的剪贴板内容。</summary>
    private readonly record struct ClipboardSnapshot(bool HasText, string? Text);

    /// <summary>读取当前前台窗口的句柄。</summary>
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>请求将目标窗口切换到前台。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    /// <summary>读取窗口所属线程和进程标识。</summary>
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}

/// <summary>游戏喊话操作的状态及可展示说明。</summary>
public readonly record struct GameShoutSendResult(bool Succeeded, string Message, int SentCount = 0);