using LOL_GameAssistant.Helper;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>选人页没有内嵌标识时，在客户端旁只读展示当前英雄的已拥有皮肤和炫彩。</summary>
internal sealed class SkinOwnershipPanel : IDisposable
{
    private static readonly Color Background = Color.FromArgb(22, 27, 39);
    private readonly ForegroundProcessNameCache _foreground = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly AntdContentWindow _window = new()
    {
        Text = "已拥有的皮肤与炫彩",
        StartPosition = FormStartPosition.Manual,
        ShowInTaskbar = false,
        EnableHitTest = false,
        ControlBox = false,
        AutoScaleMode = AutoScaleMode.None,
        BackColor = Background,
        Opacity = 0.96
    };
    private string[] _lines = [];
    private int _rows, _first;
    private long _nextPage;
    private bool _shown;

    internal SkinOwnershipPanel()
    {
        AntdWindowChrome.Configure(_window, fitWorkingArea: false, useWallpaper: false);
        _window.HandleCreated += (_, _) =>
        {
            // 仅修改自己的分层窗口，鼠标穿透且不参与激活或 Alt+Tab。
            const int exStyle = -20, noActivate = 0x08000000, transparent = 0x20, toolWindow = 0x80;
            var handle = _window.Handle;
            SetWindowLong(handle, exStyle, GetWindowLong(handle, exStyle) | noActivate | transparent | toolWindow);
            _shown = false;
        };
        _window.Paint += Paint;
        _timer.Tick += (_, _) => Follow();
    }

    internal void Update(IReadOnlyList<string> lines)
    {
        if (_window.IsDisposed) return;
        if (lines.Count == 0)
        {
            _timer.Stop();
            _lines = [];
            Hide();
            return;
        }
        if (!_lines.SequenceEqual(lines))
        {
            _lines = lines.ToArray();
            _rows = 0;
        }
        Follow();
        _timer.Start();
    }

    private void Follow()
    {
        if (_window.IsDisposed || _lines.Length == 0) return;
        var clientWindow = GetForegroundWindow();
        GetWindowThreadProcessId(clientWindow, out int pid);
        if (!string.Equals(_foreground.Get(pid), "LeagueClientUx", StringComparison.OrdinalIgnoreCase) ||
            !ChampSelectCompanionForm.TryGetVisibleClientBounds(clientWindow, out var client) ||
            client.Width < 500 || client.Height < 300)
        {
            Hide();
            return;
        }

        var work = Screen.FromRectangle(client).WorkingArea;
        var companion = System.Windows.Forms.Application.OpenForms.OfType<ChampSelectCompanionForm>()
            .FirstOrDefault(form => form.Visible)?.Bounds ?? Rectangle.Empty;
        var target = FindSpace(Rectangle.Intersect(client, work), work, companion);
        if (target.IsEmpty || (target.IntersectsWith(client) && target.Contains(Cursor.Position)))
        {
            Hide();
            return;
        }

        int rows = (target.Height - Px(34)) / Px(24);
        long now = Environment.TickCount64;
        if (!_shown || _rows != rows)
        {
            _rows = rows;
            _first = 0;
            _nextPage = now + 4500;
            _window.Invalidate();
        }
        else if (_lines.Length > rows && now >= _nextPage)
        {
            _first = _first + rows < _lines.Length ? _first + rows : 0;
            _nextPage = now + 4500;
            _window.Invalidate();
        }
        if (_shown && _window.Bounds == target) return;
        const uint showWithoutActivation = 0x0040 | 0x0010; // SWP_SHOWWINDOW | SWP_NOACTIVATE
        if (SetWindowPos(_window.Handle, new IntPtr(-1), target.X, target.Y, target.Width, target.Height,
                showWithoutActivation)) _shown = true;
        else Hide();
    }

    private int Px(int value) => _window.LogicalToDeviceUnits(value);

    private Rectangle FindSpace(Rectangle client, Rectangle work, Rectangle companion)
    {
        int gap = Px(6), minimum = Px(178), maxWidth = Px(286);
        if (client.Width < minimum + 2 * gap || client.Height < Px(82) + 2 * gap) return Rectangle.Empty;
        int rows = Math.Min(10, _lines.Length);
        int height = Px(34) + rows * Px(24);
        for (int side = 0; side < 2; side++)
        {
            bool right = side == 0;
            int width = Math.Min(maxWidth, (right ? work.Right - client.Right : client.Left - work.Left) - gap);
            if (width < minimum) continue;
            int x = right ? client.Right + gap : client.Left - gap - width;
            var box = new Rectangle(x, client.Top, width, height);
            if (box.IntersectsWith(companion)) box.Y = companion.Bottom + gap;
            int fittingRows = (work.Bottom - box.Top - Px(34)) / Px(24);
            if (fittingRows <= 0) continue;
            box.Height = Px(34) + Math.Min(rows, fittingRows) * Px(24);
            return box;
        }

        // 优先利用上下余量。最大化时收成角落小卡片，指针移近就让出位置。
        int widthInside = Math.Min(client.Width - 2 * gap, maxWidth);
        int below = work.Bottom - client.Bottom, above = client.Top - work.Top;
        int available = (Math.Max(above, below) - gap - Px(34)) / Px(24);
        height = Px(34) + Math.Min(rows, available > 0 ? available : 2) * Px(24);
        int y = available <= 0 ? client.Top + gap : below >= above ? client.Bottom + gap : client.Top - gap - height;
        var result = new Rectangle(client.Right - gap - widthInside, y, widthInside, height);
        if (result.IntersectsWith(companion)) result.X = client.Left + gap;
        return work.Contains(result) && !result.IntersectsWith(companion) ? result : Rectangle.Empty;
    }

    private void Paint(object? sender, PaintEventArgs e)
    {
        e.Graphics.Clear(Background);
        if (_rows <= 0 || _lines.Length == 0) return;
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        int pad = Px(10), row = Px(24);
        var rect = new Rectangle(pad, Px(4), _window.ClientSize.Width - 2 * pad, row);
        string title = UiLanguage.IsEnglish ? "Owned" : UiLanguage.T("已拥有");
        TextRenderer.DrawText(e.Graphics, $"✓ {title}  {_lines.Length}", _window.Font, rect, Color.MediumSpringGreen, flags);
        if (_lines.Length > _rows)
            TextRenderer.DrawText(e.Graphics, $"{_first / _rows + 1}/{(_lines.Length + _rows - 1) / _rows}",
                _window.Font, rect, Color.LightGray, flags | TextFormatFlags.Right);
        for (int i = _first; i < Math.Min(_first + _rows, _lines.Length); i++)
        {
            rect.Y += row;
            TextRenderer.DrawText(e.Graphics, "✓", _window.Font, rect, Color.MediumSpringGreen, flags);
            var label = Rectangle.FromLTRB(rect.Left + Px(18), rect.Top, rect.Right, rect.Bottom);
            TextRenderer.DrawText(e.Graphics, _lines[i], _window.Font, label, Color.White, flags);
        }
    }

    private void Hide()
    {
        if (_shown && _window.IsHandleCreated) ShowWindow(_window.Handle, 0);
        _shown = false;
    }

    public void Dispose()
    {
        _timer.Dispose();
        _window.Dispose();
        _lines = [];
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int style);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
}
