using LOL_GameAssistant.Domain.ApplicationInfo;
using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>按最近约三秒的实际下载量估速；无数据时仍更新，避免卡住时显示旧速度。</summary>
internal sealed class UpdateDownloadMeter : Control
{
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 500 };
    private readonly Queue<(long Time, long Bytes)> _samples = new();
    private UpdateDownloadProgress _progress = new(0, 0, "");
    private string _details = "";

    internal UpdateDownloadMeter()
    {
        Name = "UpdateDownloadMeter";
        Dock = DockStyle.Fill;
        DoubleBuffered = ResizeRedraw = true;
        Visible = false;
        _clock.Tick += (_, _) => Sample();
    }

    internal void Report(UpdateDownloadProgress value)
    {
        _progress = value;
        Visible = true;
        if (value.Downloaded <= 0 || value.Downloaded >= value.Total)
        {
            _clock.Stop();
            _samples.Clear();
            _details = "";
        }
        else if (!_clock.Enabled)
        {
            _samples.Enqueue((Environment.TickCount64, value.Downloaded));
            _details = UiLanguage.IsEnglish ? "Estimating…" : "正在估算速度与剩余时间…";
            _clock.Start();
        }
        Invalidate();
    }

    internal void Reset()
    {
        _clock.Stop();
        _samples.Clear();
        Visible = false;
    }

    private void Sample()
    {
        long now = Environment.TickCount64;
        while (_samples.Count > 1 && now - _samples.Peek().Time > 3000) _samples.Dequeue();
        var first = _samples.Peek();
        long bytes = _progress.Downloaded;
        _samples.Enqueue((now, bytes));
        double speed = (bytes - first.Bytes) * 1000d / Math.Max(1, now - first.Time);
        string rate = speed >= 1048576 ? $"{speed / 1048576:F1} MB/s" : $"{speed / 1024:F1} KB/s";
        string eta = "--:--";
        if (speed > 0)
        {
            double seconds = Math.Ceiling((_progress.Total - bytes) / speed);
            eta = seconds >= 86400 ? "> 24 h" : TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"hh\:mm\:ss" : @"mm\:ss");
        }
        _details = UiLanguage.IsEnglish ? $"{rate}    ETA {eta}" : $"{rate}    剩余 {eta}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var p = UiTheme.Palette;
        var v = _progress;
        var bar = new Rectangle(0, Height / 2 - LogicalToDeviceUnits(4), Width, LogicalToDeviceUnits(8));
        if (bar.Width <= 0 || bar.Height <= 0) return;
        using var track = new SolidBrush(p.Border);
        using var fill = new LinearGradientBrush(bar, Color.FromArgb(37, 115, 238), p.Accent, 0f);
        e.Graphics.FillRectangle(track, bar);
        if (v.Total > 0) e.Graphics.FillRectangle(fill, 0, bar.Y, (int)(Width * (double)v.Downloaded / v.Total), bar.Height);
        var top = new Rectangle(0, 0, Width, bar.Top);
        var bottom = new Rectangle(0, bar.Bottom, Width, Height - bar.Bottom);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, v.Stage, Font, top, p.TextPrimary, flags);
        if (v.Total <= 0) return;
        TextRenderer.DrawText(e.Graphics, $"{v.Percent}%", Font, top, p.Accent, flags | TextFormatFlags.Right);
        TextRenderer.DrawText(e.Graphics, $"{v.Downloaded / 1048576d:F1} / {v.Total / 1048576d:F1} MB", Font, bottom, p.TextSecondary, flags);
        TextRenderer.DrawText(e.Graphics, _details, Font, bottom, p.TextSecondary, flags | TextFormatFlags.Right);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _clock.Dispose();
        base.Dispose(disposing);
    }
}
