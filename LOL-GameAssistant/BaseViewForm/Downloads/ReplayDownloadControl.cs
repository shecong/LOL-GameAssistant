using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.LeagueClient;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class ReplayDownloadControl : UserControl, IThemeAware
{
    private readonly IClientFeatureService _features;
    private readonly long _gameId;
    private readonly UiRequestScope _requests = new();
    private readonly AntdUI.Label _status = new() { Dock = DockStyle.Fill, TextMultiLine = true, Padding = new Padding(22), Text = "正在读取回放元数据…" };
    private readonly AntdUI.Button _download = new() { Text = "请求下载", AutoSize = true, Enabled = false };
    private readonly AntdUI.Button _watch = new() { Text = "观看回放", AutoSize = true, Enabled = false };
    private readonly AntdUI.Progress _progress = new() { Dock = DockStyle.Top, Height = 12, Visible = false, UseSystemText = false, Animation = 0 };
    private readonly AntdUI.Button _remove = new() { Name = "ReplayUninstall", Text = "删除本地回放", AutoSize = true, Height = 38, Enabled = false, Type = AntdUI.TTypeMini.Error };
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 2500 };
    private bool _busy, _loaded, _replayDownloading;
    private readonly Func<string?>? _directory;
    private string? _localFile;
    private DateTimeOffset _pollUntil;

    internal ReplayDownloadControl(long gameId, IClientFeatureService features, Func<string?>? directory = null)
    {
        _features = features;
        _gameId = gameId;
        _directory = directory;
        Dock = DockStyle.Fill;
        var refresh = new AntdUI.Button { Text = "刷新状态", AutoSize = true, Height = 38 };
        var buttons = DownloadCenterForm.Actions(_download, _watch, refresh);
        if (directory != null) buttons.Controls.Add(_remove);
        _remove.Click += async (_, _) => await DeleteAsync();
        _download.Height = _watch.Height = 38;
        _download.Type = AntdUI.TTypeMini.Primary;
        _download.Name = "ReplayRequestDownload";
        _watch.Name = "ReplayWatch";
        _status.Name = "ReplayDownloadStatus";
        _status.Dock = DockStyle.Top;
        _status.Height = 78;
        _status.Padding = Padding.Empty;
        Controls.AddRange([_progress, _status, buttons]);
        refresh.Click += async (_, _) => await StartPollingAsync();
        _download.Click += async (_, _) => await ExecuteAsync(false); _watch.Click += async (_, _) => await ExecuteAsync(true);
        _poll.Tick += async (_, _) => { if (DateTimeOffset.UtcNow >= _pollUntil || !Visible) _poll.Stop(); else await RefreshAsync(); };
        Load += async (_, _) => { _loaded = true; await StartPollingAsync(); };
        VisibleChanged += async (_, _) => { if (_loaded && Visible) await StartPollingAsync(); };
        Disposed += (_, _) => { _poll.Dispose(); _requests.Dispose(); }; UiTheme.Apply(this);
    }

    private Task StartPollingAsync()
    {
        _pollUntil = DateTimeOffset.UtcNow.AddMinutes(3);
        return RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_busy || IsDisposed) return; _busy = true;
        try
        {
            var state = await _features.GetReplayStateAsync(_gameId, _requests.Token);
            if (IsDisposed) return;
            _status.Text = state.Message;
            _progress.Visible = state.State == ReplayAvailability.Downloading && state.Progress.HasValue;
            _progress.Value = (float)Math.Clamp((state.Progress ?? 0) / 100, 0, 1);
            _replayDownloading = state.State == ReplayAvailability.Downloading;
            RefreshLocalFile();
            _watch.Enabled = state.State == ReplayAvailability.Ready;
            _download.Enabled = state.State is ReplayAvailability.Downloadable or ReplayAvailability.Unknown;
            if (state.State == ReplayAvailability.Downloading && DateTimeOffset.UtcNow < _pollUntil) _poll.Start(); else _poll.Stop();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!IsDisposed) { _download.Enabled = true; _watch.Enabled = false; _status.Text = "状态读取失败：" + e.Message; RefreshLocalFile(); } }
        finally { _busy = false; if (!IsDisposed) _remove.Enabled = _localFile != null; }
    }

    internal void RefreshLocalFile()
    {
        _localFile = null;
        try { if (!_replayDownloading && _directory?.Invoke() is { } directory) _localFile = LocalReplayFiles.Find(directory, _gameId); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        _remove.Enabled = !_busy && _localFile != null;
    }

    private async Task DeleteAsync()
    {
        if (_busy || _directory?.Invoke() is not { } directory || _localFile is not { } file ||
            !DownloadLocationControl.Confirm(this, "删除本地回放", $"将 {Path.GetFileName(file)} 移入回收站？") || _localFile != file || _replayDownloading) return;
        _busy = true;
        _download.Enabled = _watch.Enabled = _remove.Enabled = false;
        bool removed = false;
        try
        {
            LocalReplayFiles.Recycle(directory, _gameId, file);
            removed = true;
            await _features.RescanLocalReplaysAsync(_requests.Token);
        }
        catch (OperationCanceledException) when (_requests.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!IsDisposed && FindForm() is { } owner)
                UiMessage.warn(owner, removed ? "已删除回放，但客户端未刷新：" + error.Message : "未能删除回放：" + error.Message);
        }
        finally { _busy = false; }
        if (!IsDisposed) await RefreshAsync();
    }

    private async Task ExecuteAsync(bool watch)
    {
        if (_busy || IsDisposed) return;
        _busy = true;
        bool canDownload = _download.Enabled;
        bool canWatch = _watch.Enabled;
        _download.Enabled = _watch.Enabled = _remove.Enabled = false;
        try
        {
            var result = watch ? await _features.WatchReplayAsync(_gameId, _requests.Token) : await _features.DownloadReplayAsync(_gameId, _requests.Token);
            if (IsDisposed) return;
            _status.Text = result.Message;
            if (!result.Succeeded)
            {
                _download.Enabled = canDownload;
                _watch.Enabled = canWatch;
                RefreshLocalFile();
                return;
            }
            _pollUntil = DateTimeOffset.UtcNow.AddMinutes(3); _busy = false; await RefreshAsync();
            if (!watch && !IsDisposed) _poll.Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!IsDisposed) { _status.Text = e.Message; _download.Enabled = canDownload; _watch.Enabled = canWatch; RefreshLocalFile(); } }
        finally { _busy = false; if (!IsDisposed) _remove.Enabled = _localFile != null && !_replayDownloading; }
    }

    public void ApplyTheme(ThemePalette p)
    { _status.ForeColor = p.TextPrimary; }
}