using LOL_GameAssistant.Helper;
using System.Diagnostics;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class DownloadLocationControl : UserControl
{
    private readonly AntdUI.Label _label = new() { Dock = DockStyle.Top, Height = 22 };
    private readonly AntdUI.Input _value = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly AntdUI.Button _open = new() { Dock = DockStyle.Right, Width = 66, Text = "打开", Enabled = false };
    private readonly AntdUI.Button _copy = new() { Dock = DockStyle.Right, Width = 66, Text = "复制", Enabled = false };
    private readonly bool _directory;
    private string? _location;

    internal DownloadLocationControl(string name, string label, bool directory = false)
    {
        Name = name;
        Dock = DockStyle.Top;
        Height = 62;
        _label.Text = label;
        _value.Name = name + "Value";
        _open.Name = name + "Open";
        _copy.Name = name + "Copy";
        _directory = directory;
        var row = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, 4) };
        row.Controls.AddRange([_value, _copy, _open]);
        Controls.AddRange([row, _label]);
        _copy.Click += (_, _) =>
        {
            if (_location == null) return;
            try { Clipboard.SetText(_location); }
            catch (Exception error) { if (FindForm() is { } owner) UiMessage.error(owner, error.Message); }
        };
        _open.Click += (_, _) => Open(this, _location);
    }

    internal void SetLocation(string? location, string? fallback = null)
    {
        bool valid = _directory
            ? !string.IsNullOrWhiteSpace(location) && Path.IsPathFullyQualified(location)
            : Uri.TryCreate(location, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")
                && string.IsNullOrEmpty(uri.UserInfo);
        _location = valid ? location : null;
        _value.Text = _location ?? fallback ?? "暂无地址";
        _copy.Enabled = _location != null;
        _open.Enabled = _location != null && (!_directory || Directory.Exists(_location));
    }

    internal static void Open(Control origin, string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception error) { if (origin.FindForm() is { } owner) UiMessage.error(owner, "无法打开：" + error.Message); }
    }

    internal static bool Confirm(Control origin, string title, string body) =>
        origin.FindForm() is { } owner &&
        AntdUI.Modal.open(new AntdUI.Modal.Config(owner, title, body, AntdUI.TType.Warn)
        {
            OkText = "确认",
            CancelText = "取消"
        }) == DialogResult.OK;
}
