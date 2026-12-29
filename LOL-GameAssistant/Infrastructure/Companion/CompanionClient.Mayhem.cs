using LOL.Companion;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.GameData;

namespace LOL_GameAssistant.Infrastructure.Companion;

internal sealed partial class CompanionClient
{
    // 只能在电脑上为当前在线连接开启。没有手机命令、持久化授权或后台定时器。
    private CancellationTokenSource? _capture;
    private string? _scanMatch;
    private long _nextScan, _scannedAt;
    private bool _wasDead;
    private CompanionOffer? _detected;

    internal void SetIndependentScan(PeerState displayed, bool enabled)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_state.Peer, displayed) || !displayed.Bound || !displayed.Online ||
                !CompanionSettings.ValidBinding(displayed.BindingId)) return;
            ResetScanLocked();
            _state = _state with { IndependentScan = enabled, ScanNotice = "" };
            RefreshSoonLocked();
        }
    }

    private void ClearCaptureLocked()
    {
        if (_capture != null) _ = _capture.CancelAsync();
        _capture = null;
        _scanMatch = null;
        _nextScan = _scannedAt = 0;
        _wasDead = false;
        _detected = null;
    }

    private void ResetScanLocked()
    {
        ClearCaptureLocked();
        if (_state.IndependentScan) _state = _state with { IndependentScan = false };
    }

    private CompanionSnapshot WithIndependentScanLocked(CompanionSnapshot snapshot, CancellationToken token)
    {
        var data = snapshot.Mayhem;
        var match = snapshot.Phase == "playing" && snapshot.GameSeconds.HasValue ? data?.MatchKey : null;
        if (_scanMatch != match)
        {
            ClearCaptureLocked();
            _scanMatch = match;
        }
        if (match == null || data == null || data.ChampionId <= 0) return snapshot;

        long now = Environment.TickCount64;
        if (data.IsDead == true && !_wasDead) _nextScan = 0;
        _wasDead = data.IsDead == true;
        // 手动扫描优先。短时间内不重复调用共用的本机 OCR 工作进程。
        int left = (_detected?.RemainingSeconds ?? 0) - (int)((now - _scannedAt) / 1000);
        if (_capture == null && now >= _nextScan && data.Offer is not { RemainingSeconds: > 12 })
        {
            _nextScan = now + (data.IsDead == true || snapshot.GameSeconds < 60 || left > 0 ? 4000 : 10000);
            var source = CancellationTokenSource.CreateLinkedTokenSource(token);
            _capture = source;
            _ = Task.Run(() => CaptureOffersAsync(source));
        }
        if (_detected == null || left <= (data.Offer?.RemainingSeconds ?? 0)) return snapshot;
        return snapshot with { Mayhem = data with { Offer = _detected with { RemainingSeconds = left } } };
    }

    private async Task CaptureOffersAsync(CancellationTokenSource source)
    {
        CompanionOffer? result = null;
        string notice = "";
        try
        {
            source.CancelAfter(TimeSpan.FromSeconds(8));
            source.Token.ThrowIfCancellationRequested();
            if (!WindowHoldController.TryGetForegroundGameBounds(out _)) return;
            // 独立取游戏窗口中央卡片区，复用本机名称校正，不改变侧边栏的 LastScan 或校正对象。
            var scanner = new AugmentReviewScanner(new LocalAugmentScanner(), () => AugmentCatalog.GetAll()
                .Where(c => c.Id >= 1000).Select(c => new AugmentCatalogChoice(c.Id, c.Name)).ToArray());
            var scan = await scanner.ScanAsync(source.Token).ConfigureAwait(false);
            if (scan.ModelRecovery != OcrModelRecovery.None)
                notice = "缺少 OCR 模型，请在下载中心补齐后再开启。";
            else result = CompanionMayhemReader.ProjectOffer(scan, DateTimeOffset.MinValue);
        }
        catch (OperationCanceledException) { }
        catch (AugmentScanException e) when (!e.PauseAutomatic) { }
        catch (Exception) { notice = "手机独立识别已暂停，可手动补录或重新开启。"; }
        finally
        {
            lock (_gate)
            {
                if (_capture == source)
                {
                    _capture = null;
                    if (!source.IsCancellationRequested)
                    {
                        bool changed = _detected != null || result != null;
                        _detected = result;
                        _scannedAt = Environment.TickCount64;
                        if (result != null) _nextScan = _scannedAt + 4000;
                        if (notice.Length > 0) _state = _state with { IndependentScan = false, ScanNotice = notice };
                        if (changed) RefreshSoonLocked();
                    }
                }
            }
            source.Dispose();
        }
    }
}
