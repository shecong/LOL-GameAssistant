using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class ReplayDownloadsPage : UserControl
{
    private readonly IClientFeatureService _features;
    private readonly AntdUI.Input _gameId = new() { Name = "ReplayDownloadGameId", Width = 168, Height = 38, PlaceholderText = "对局 ID" };
    private readonly AntdUI.Select _recent = new() { Name = "ReplayDownloadRecent", Width = 174, Height = 38, List = true, DropDownArrow = true, PlaceholderText = "本次打开的回放" };
    private readonly AntdUI.Label _hint = new() { Dock = DockStyle.Top, Height = 48, TextMultiLine = true, Text = "输入对局 ID，或从战绩打开回放管理。" };
    private readonly UiRequestScope _requests = new();
    private readonly DownloadLocationControl _location = new("ReplayInstallLocation", "客户端回放保存目录", directory: true);
    private string? _directory;
    private ReplayDownloadControl? _current;
    private long _selected;

    internal ReplayDownloadsPage(IClientFeatureService features)
    {
        _features = features;
        var open = new AntdUI.Button { Name = "ReplayDownloadOpen", Text = "查看回放", AutoSize = true, Height = 38 };
        var help = new AntdUI.Label { Dock = DockStyle.Top, Height = 36, TextMultiLine = true, Text = "下载来源为 LOL 客户端，可在客户端设置的「回放」中更改保存目录。" };
        var folder = new AntdUI.Button { Text = "刷新保存目录", AutoSize = true, Height = 38 };
        Controls.AddRange([_location, help, _hint, DownloadCenterForm.Actions(_gameId, open, _recent, folder)]);
        DownloadCenterForm.WrapDownloadText(help, 36);
        DownloadCenterForm.FitDownloadViewport(this, () => _current is null ? 0 : 190);
        _location.SetLocation(null, "正在读取 LOL 客户端的回放目录…");
        Load += async (_, _) => await ReadDirectoryAsync();
        folder.Click += async (_, _) => await ReadDirectoryAsync();
        Disposed += (_, _) => _requests.Dispose();
        open.Click += (_, _) => OpenGame();
        _gameId.KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            OpenGame();
        };
        _recent.SelectedIndexChanged += (_, _) =>
        {
            if (_recent.SelectedIndex >= 0 && _recent.Items[_recent.SelectedIndex] is string text && long.TryParse(text, out long gameId))
                SelectGame(gameId);
        };
    }

    private async Task ReadDirectoryAsync()
    {
        using var request = _requests.Begin();
        try
        {
            var path = await _features.GetReplayDirectoryAsync(request.Token);
            if (!request.IsCurrent) return;
            _directory = path;
            _location.SetLocation(path, "未能读取保存目录，请登录 LOL 客户端后刷新。");
            _current?.RefreshLocalFile();
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCurrent) return;
            _directory = null;
            _location.SetLocation(null, "回放目录读取失败：" + error.Message);
            _current?.RefreshLocalFile();
        }
    }

    private void OpenGame()
    {
        if (long.TryParse(_gameId.Text, out long id) && id > 0) SelectGame(id);
        else _hint.Text = "请输入有效的对局 ID。";
    }

    internal void SelectGame(long gameId)
    {
        string text = gameId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _gameId.Text = text;
        _hint.Text = $"对局 {text} · 回放由 LOL 客户端下载";
        if (_selected == gameId) return;
        _selected = gameId;
        if (!_recent.Items.Cast<object>().Any(item => Equals(item, text))) _recent.Items.Add(text);
        _current?.Dispose();
        _current = new ReplayDownloadControl(gameId, _features, () => _directory);
        Controls.Add(_current);
        _current.BringToFront();
        UiTheme.Apply(_current);
        DownloadCenterForm.ApplySurface(_current, UiTheme.Palette);
        UiLanguage.Refresh(_current);
    }
}
