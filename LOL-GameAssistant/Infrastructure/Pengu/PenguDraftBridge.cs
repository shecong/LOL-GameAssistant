using System.Text.Json;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant.Infrastructure.Pengu;

/// <summary>只接收当局的选人界面状态。插件只能请求显示战绩或打开方案窗，不能指定写入内容。</summary>
internal sealed class PenguDraftBridge(Func<string?> pluginsDirectory, PenguDraftConfiguration config)
{
    internal sealed record Status(bool Fallback, int? HoverCellId, long HoverSeq, long BuildSeq, long BuildAt);
    private sealed record DraftReport(string Session, bool RuneReady, bool HoverReady, bool BenchExpected,
        bool BenchReady, int? HoverCellId, long HoverSeq, long BuildSeq, long BuildAt);
    private sealed record RuntimeReport(bool Active, bool Enabled, bool Managed, DateTimeOffset Timestamp, DraftReport? Draft);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private string? _root;
    private PenguVisualSettingsService? _settings;
    private long _renewAt;
    private DateTime _lastWrite;
    private RuntimeReport? _runtime;

    // 在后台跟随当前区域的插件目录。仅在文件变动时解析，不在 UI 线程读写磁盘。
    internal async Task WatchAsync(IProgress<Status> updates, CancellationToken token)
    {
        long unavailableSince = Environment.TickCount64;
        Status? previous = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                DraftReport? report = null;
                try
                {
                    if (now.ToUnixTimeMilliseconds() >= _renewAt) Renew(now.ToUnixTimeMilliseconds(), token);
                    report = ReadReport(now);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException)
                {
                    // 客户端可能正在重写状态文件。保留短暂容错时间，持续失联才恢复原窗口。
                }

                bool ready = report != null && (!config.RuneButton || report.RuneReady) &&
                    (!config.TeamHover || report.HoverReady) &&
                    (!config.Bench || !report.BenchExpected || report.BenchReady);
                if (ready) unavailableSince = Environment.TickCount64;
                bool fallback = !ready && (previous?.Fallback == true || _settings == null ||
                    Environment.TickCount64 - unavailableSince >= 2500);
                var status = new Status(fallback, report?.HoverCellId,
                    config.TeamHover && report != null && (report.HoverReady || report.HoverCellId == null) ? report.HoverSeq : 0,
                    config.RuneButton && report?.RuneReady == true ? report.BuildSeq : 0, report?.BuildAt ?? 0);
                if (status != previous)
                {
                    updates.Report(status);
                    previous = status;
                }
                await Task.Delay(_settings == null ? 500 : 85, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { Clear(); }
    }

    private void Renew(long now, CancellationToken token)
    {
        _renewAt = now + 2000;
        string? root = PluginBridgeLocator.Resolve(pluginsDirectory);
        if (!string.Equals(_root, root, StringComparison.OrdinalIgnoreCase)) Clear();
        if (string.IsNullOrWhiteSpace(root)) return;
        var settings = _settings ?? new PenguVisualSettingsService(() => root);
        if (!settings.PublishDraft(config with { Until = now + 20000 }, token))
        {
            Clear();
            return;
        }
        _root = root;
        _settings = settings;
        _renewAt = now + 8000;
    }

    private DraftReport? ReadReport(DateTimeOffset now)
    {
        if (_root == null) return null;
        var file = new FileInfo(Path.Combine(_root, PenguPluginService.PluginId, "runtime.json"));
        if (!file.Exists || file.Length is <= 0 or > 16384 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return null;
        if (_lastWrite != file.LastWriteTimeUtc)
        {
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _runtime = JsonSerializer.Deserialize<RuntimeReport>(stream, Json);
            _lastWrite = file.LastWriteTimeUtc;
        }
        if (_runtime is not { Active: true, Managed: true, Enabled: true, Draft: { } draft } ||
            draft.Session != config.Session || (now - _runtime.Timestamp).TotalSeconds is < -2 or > 5) return null;
        return draft;
    }

    private void Clear()
    {
        try { _settings?.ClearDraft(config.Session); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        { /* 助手异常退出或清理失败时，插件仍按 until 失效。 */ }
        _root = null;
        _settings = null;
        _runtime = null;
        _lastWrite = default;
    }
}
