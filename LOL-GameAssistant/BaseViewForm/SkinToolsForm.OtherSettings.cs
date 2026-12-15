using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Helper;
using Panel = AntdUI.Panel;

namespace LOL_GameAssistant.BaseViewForm;

public sealed partial class SkinToolsForm
{
    private AntdUI.Panel? _otherSettingsCard;
    private readonly AntdUI.Switch _cameraEnabled = new() { Name = "UnlimitedZoomEnabled", Width = 52, Height = 30, AccessibleName = "无限视距" };
    private readonly AntdUI.Switch _visionFallback = new() { Name = "UnlimitedZoomCodeFallback", Width = 52, Height = 30, AccessibleName = "视距代码兜底" };
    private readonly AntdUI.Switch _towerRange = new() { Name = "TowerRangeEnabled", Width = 52, Height = 30, AccessibleName = "防御塔攻击范围" };
    private readonly AntdUI.Switch _attackRange = new() { Name = "HeroAttackRangeEnabled", Width = 52, Height = 30, AccessibleName = "英雄攻击范围" };

    private readonly AntdUI.Label _cameraDistance = new()
    {
        Name = "UnlimitedZoomDistance",
        Dock = DockStyle.Top,
        Height = 48,
        Text = "当前缩放上限：进入对局后读取默认值"
    };

    private decimal _cameraDistanceValue;
    private readonly AntdUI.Label _cameraStatus = new() { Name = "UnlimitedZoomStatus", Dock = DockStyle.Top, Height = 96, TextMultiLine = true };
    private readonly AntdUI.Label _rangeStatus = new() { Name = "RangeStatus", Dock = DockStyle.Top, Height = 72, TextMultiLine = true };
    private bool _rangeBusy, _updatingRange;
    private SkinCoreReply? _rangeReply;
    private bool _visionFallbackActive, _towerRangeActive, _attackRangeActive;
    private long _nextRangeAttempt;
    private readonly AntdUI.Button _cameraRead = new() { Name = "CameraRead", Text = "重新读取视距", Width = 150, Height = 42 };
    private readonly AntdUI.Button _cameraRestore = new() { Name = "CameraRestore", Text = "关闭并恢复视距", Width = 150, Height = 42 };
    private readonly System.Windows.Forms.Timer _cameraWatch = new() { Interval = 100 };
    private readonly IGameOverlayBridge _cameraOverlay;
    private SkinCoreReply? _cameraReply;
    private bool _cameraBusy, _updatingCamera, _cameraActive, _cameraFaulted;
    private long _nextCameraRead;
    private int _cameraWheelRemainder;

    private Control CreateOtherSettingsPage()
    {
        var page = new Panel
        {
            Name = "OtherSkinSettingsPage",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(12),
            Visible = false
        };
        _otherSettingsCard = new AntdUI.Panel
        {
            Dock = DockStyle.Top,
            Height = 780,
            Radius = 14,
            Padding = new Padding(24),
            BorderWidth = 1
        };
        var cameraRow = MakeOtherRow("无限视距", _cameraEnabled);
        var fallbackRow = MakeOtherRow("视距代码兜底（实验性）", _visionFallback);
        var towerRow = MakeOtherRow("防御塔攻击范围", _towerRange);
        var attackRow = MakeOtherRow("英雄攻击范围", _attackRange);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 64,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true
        };
        buttons.Controls.AddRange([_cameraRead, _cameraRestore]);
        _surfaceRows.AddRange([cameraRow, buttons, fallbackRow, towerRow, attackRow]);
        _otherSettingsCard.Controls.Add(_cameraStatus);
        _otherSettingsCard.Controls.Add(_rangeStatus);
        _otherSettingsCard.Controls.Add(attackRow);
        _otherSettingsCard.Controls.Add(towerRow);
        _otherSettingsCard.Controls.Add(fallbackRow);
        _otherSettingsCard.Controls.Add(buttons);
        _otherSettingsCard.Controls.Add(new AntdUI.Label
        {
            Dock = DockStyle.Top,
            Height = 96,
            TextMultiLine = true,
            Text = "无限视距：写入相机缩放上限和实际镜头距离，滚轮每格 18（600–1700），中键恢复游戏默认视距。\n代码兜底：数据写入不可用时，用 AOB 签名翻转视距分支（实验性）。\n防御塔/英雄攻击范围：调用游戏原生攻击范围显示，关闭即恢复原字节。"
        });
        _otherSettingsCard.Controls.Add(_cameraDistance);
        _otherSettingsCard.Controls.Add(cameraRow);
        _otherSettingsCard.Controls.Add(new AntdUI.Label
        {
            Text = "其他设置",
            Dock = DockStyle.Top,
            Height = 48,
            Font = new Font(UiMetrics.FontFamily, 16, FontStyle.Bold)
        });
        page.Controls.Add(_otherSettingsCard);
        _cameraRead.Click += async (_, _) => { _cameraFaulted = false; await RunCameraAsync(0); };
        _cameraRestore.Click += async (_, _) => await SetCameraEnabledAsync(false);
        _cameraEnabled.CheckedChanged += async (_, _) =>
        {
            if (!_updatingCamera) await SetCameraEnabledAsync(_cameraEnabled.Checked);
        };
        _visionFallback.CheckedChanged += async (_, _) => { if (!_updatingRange) await SetRangeFeatureAsync("vision-fallback", _visionFallback.Checked); };
        _towerRange.CheckedChanged += async (_, _) => { if (!_updatingRange) await SetRangeFeatureAsync("tower-range", _towerRange.Checked); };
        _attackRange.CheckedChanged += async (_, _) => { if (!_updatingRange) await SetRangeFeatureAsync("attack-range", _attackRange.Checked); };
        return page;
    }

    private static FlowLayoutPanel MakeOtherRow(string text, Control toggle)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, WrapContents = false };
        row.Controls.Add(new AntdUI.Label { Text = text, Width = 220, Height = 32 });
        row.Controls.Add(toggle);
        return row;
    }

    private void InitializeCameraAutomation()
    {
        var settings = _settings.Load();
        SetCameraToggle(settings.UnlimitedZoomEnabled);
        _cameraStatus.Text = settings.UnlimitedZoomEnabled ? "已开启，进入对局后以当前视距为起点。" : "可在游戏前开启无限视距。";
        SetRangeToggles();
        UpdateRangeStatus();
        _cameraWatch.Tick += async (_, _) => await PollCameraAsync();
        UpdateCameraWatch();
    }

    private bool RangePending => _visionFallback.Checked != _visionFallbackActive ||
        _towerRange.Checked != _towerRangeActive || _attackRange.Checked != _attackRangeActive;

    private void UpdateCameraWatch()
    {
        if (_disposing) return;
        bool camera = _cameraEnabled.Checked && !_cameraFaulted;
        _cameraWatch.Interval = camera ? 100 : 2000;
        _cameraWatch.Enabled = _inProgress && _core.Enabled && _pageRequests != null && (camera || RangePending);
    }

    private void UpdateCameraButtons()
    {
        bool idle = !_disposing && !_cameraBusy && !_busy && !_refreshing;
        bool ready = idle && _inProgress && _core.Enabled && _pageRequests != null;
        _cameraEnabled.Enabled = idle;
        _cameraRead.Enabled = ready;
        _cameraRestore.Enabled = idle && (_cameraEnabled.Checked || _cameraActive);
        if (_inProgress && _core.Enabled && _cameraEnabled.Checked && _cameraReply != null && !_cameraFaulted)
            _cameraOverlay.PublishPanel(new(GameOverlayPanelKind.Camera));
        else
        {
            _cameraOverlay.HidePanel(GameOverlayPanelKind.Camera);
            _cameraOverlay.ReadCameraWheel();
            _cameraOverlay.ReadCameraReset();
            _cameraWheelRemainder = 0;
        }
        UpdateRangeButtons();
        UpdateCameraWatch();
    }

    private void SetCameraToggle(bool enabled)
    {
        _updatingCamera = true;
        try { _cameraEnabled.Checked = enabled; }
        finally { _updatingCamera = false; }
    }

    internal async Task SetCameraEnabledAsync(bool enabled)
    {
        if (_disposing || _cameraBusy || _busy || _refreshing) { SetCameraToggle(_settings.Load().UnlimitedZoomEnabled); return; }
        bool previous = _settings.Load().UnlimitedZoomEnabled;
        try
        {
            _settings.Update(settings =>
            {
                settings.UnlimitedZoomEnabled = enabled;
                if (enabled) settings.SkinCoreEnabled = true;
            });
            SetCameraToggle(enabled);
            _cameraFaulted = false;
            if (enabled && !_cameraActive) _cameraReply = null;
            if (enabled && !_enabled.Checked) _enabled.Checked = true;
            if (_inProgress && _core.Enabled) await RunCameraAsync(0);
            else _cameraStatus.Text = enabled ? "已开启，进入对局后以当前视距为起点。" : "已关闭，下一局不会启用。";
        }
        catch (Exception error)
        {
            SetCameraToggle(previous);
            _cameraStatus.Text = "视距设置保存失败：" + error.Message;
        }
        finally { UpdateButtons(); }
    }

    private void ResetCameraSelection()
    {
        _cameraReply = null; _cameraActive = false; _cameraFaulted = false; _nextCameraRead = 0;
        _cameraWheelRemainder = 0;
        _cameraDistance.Text = "当前缩放上限：进入对局后读取";
        _cameraOverlay.ReadCameraWheel();
        _cameraStatus.Text = _cameraEnabled.Checked ? "已开启，等待下一局自动连接。" : "可在游戏前开启无限视距。";
        _rangeReply = null;
        _visionFallbackActive = _towerRangeActive = _attackRangeActive = false;
        UpdateRangeStatus();
    }

    internal async Task PollCameraAsync()
    {
        if (RangePending && _inProgress && _core.Enabled && !_rangeBusy && _pageRequests != null) await EnsureRangeStateAsync();
        if (_disposing || !_inProgress || !_core.Enabled || !_cameraEnabled.Checked || _cameraFaulted ||
            _cameraBusy || _busy || _refreshing || _pageRequests == null) return;
        if (_cameraReply == null)
        {
            if (Environment.TickCount64 < _nextCameraRead) return;
            _nextCameraRead = Environment.TickCount64 + 2000;
            await RunCameraAsync(0);
            return;
        }
        if (_cameraOverlay.ReadCameraReset())
        {
            await RestoreDefaultCameraAsync();
            return;
        }
        await AdjustCameraWheelAsync(_cameraOverlay.ReadCameraWheel());
    }

    internal async Task RestoreDefaultCameraAsync()
    {
        if (_disposing || !_cameraEnabled.Checked || _cameraFaulted || _cameraReply == null || !_inProgress || !_core.Enabled ||
            _cameraBusy || _busy || _refreshing || _pageRequests == null) return;
        _cameraWheelRemainder = 0;
        _cameraOverlay.ReadCameraWheel();
        long revision = Interlocked.Read(ref _revision);
        var token = _pageRequests.Token;
        _cameraBusy = true; UpdateButtons();
        try
        {
            var result = await _core.RestoreCameraAsync(_cameraReply.Session, token);
            if (_disposing || revision != Interlocked.Read(ref _revision)) return;
            if (!result.StateVerified || result.CameraViewDistance != result.CameraDefaultViewDistance || result.CameraViewTarget != result.CameraDefaultViewDistance)
                throw new SkinCoreException("camera_view_write_not_verified", true);
            _cameraReply = result; _cameraDistanceValue = (decimal)result.CameraDistance;
            _cameraActive = true;
            _cameraDistance.Text = $"当前缩放上限：{result.CameraDistance:0.##}";
            _cameraStatus.Text = $"已恢复游戏默认视距 {result.CameraDefaultViewDistance:0.##}，无限视距仍开启。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_disposing || revision != Interlocked.Read(ref _revision)) return;
            _cameraFaulted = true;
            _cameraStatus.Text = "当前视距调整未确认：" + error.Message + "。请重新读取后再操作。";
        }
        finally { _cameraBusy = false; if (!_disposing) UpdateButtons(); }
    }

    internal async Task AdjustCameraWheelAsync(int delta)
    {
        if (!_cameraEnabled.Checked || _cameraFaulted || _cameraReply == null || !_inProgress || !_core.Enabled) return;
        _cameraWheelRemainder += Math.Clamp(delta, -12000, 12000);
        if (_cameraBusy || _busy || _refreshing) return;
        int steps = _cameraWheelRemainder / 120;
        _cameraWheelRemainder %= 120;
        if (steps == 0) return;
        decimal target = Math.Clamp(_cameraDistanceValue - steps * 18, 600, 1700);
        if (target == _cameraDistanceValue) return;
        _cameraDistanceValue = target;
        await RunCameraAsync(1);
    }

    private async Task RunCameraAsync(int action)
    {
        if (_disposing || !_inProgress || !_core.Enabled || _busy || _refreshing || _cameraBusy || _pageRequests == null) return;
        long revision = Interlocked.Read(ref _revision);
        var token = _pageRequests.Token;
        _cameraBusy = true; UpdateButtons();
        try
        {
            bool enabled = _cameraEnabled.Checked;
            bool restore = !enabled && _cameraActive && _cameraReply != null;
            var result = restore
                ? await _core.EndCameraAsync(_cameraReply!.Session, token)
                : enabled && !_cameraActive ? await _core.BeginCameraAsync(token) : await _core.GetCameraAsync(token);
            if (_disposing || revision != Interlocked.Read(ref _revision)) return;
            if (!result.StateVerified) throw new SkinCoreException("camera_write_not_verified", true);
            if (enabled && _cameraActive && _cameraReply?.Session != result.Session)
            {
                _cameraActive = false;
                _cameraReply = null;
                return;
            }
            _cameraActive = enabled;
            _cameraReply = result;
            if (enabled && action == 1 && (float)_cameraDistanceValue != result.CameraDistance)
                result = await _core.SetCameraAsync(result.Session, (float)_cameraDistanceValue, token);
            if (_disposing || revision != Interlocked.Read(ref _revision)) return;
            if (!result.StateVerified) throw new SkinCoreException("camera_write_not_verified", true);
            _cameraReply = result; _cameraDistanceValue = (decimal)result.CameraDistance;
            _cameraDistance.Text = $"当前缩放上限：{result.CameraDistance:0.##}";
            _cameraStatus.Text = enabled
                ? $"已开启 · 当前缩放上限 {result.CameraDistance:0.##}，滚轮平缓调节，中键恢复游戏默认视距。"
                : restore ? $"已关闭，已恢复开启前的视距 {result.CameraViewDistance:0.##} 和缩放上限。"
                    : "已关闭。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_disposing || revision != Interlocked.Read(ref _revision)) return;
            // Loading may precede camera availability; the 2s poll retries automatically.
            _cameraFaulted = error is not SkinCoreException
            {
                Code: "camera_unavailable" or "camera_view_unavailable" or "game_window_not_found" or "game_window_not_ready"
                    or "core_response_timeout" or "request_expired" or "host_response_timeout"
            };
            _cameraStatus.Text = _cameraFaulted
                ? "视距操作未完成：" + error.Message + "。可重新读取后重试。"
                : "游戏加载中，等待核心就绪后自动连接视距…";
        }
        finally { _cameraBusy = false; if (!_disposing) UpdateButtons(); }
    }

    private void SetRangeToggles()
    {
        var settings = _settings.Load();
        _updatingRange = true;
        try
        {
            _visionFallback.Checked = settings.UnlimitedZoomCodeFallbackEnabled;
            _towerRange.Checked = settings.TowerRangeEnabled;
            _attackRange.Checked = settings.HeroAttackRangeEnabled;
        }
        finally { _updatingRange = false; }
    }

    private void UpdateRangeStatus()
    {
        var settings = _settings.Load();
        bool any = settings.UnlimitedZoomCodeFallbackEnabled || settings.TowerRangeEnabled || settings.HeroAttackRangeEnabled;
        _rangeStatus.Text = any
            ? "范围功能已配置：进入对局后自动应用；关闭即恢复原字节。"
            : "代码兜底与攻击范围默认关闭，可在对局中随时切换。";
    }

    private void ApplyRangeState(SkinCoreReply reply)
    {
        _visionFallbackActive = reply.VisionFallback == true;
        _towerRangeActive = reply.TowerRange == true;
        _attackRangeActive = reply.AttackRange == true;
    }

    private void UpdateRangeButtons()
    {
        bool idle = !_disposing && !_rangeBusy && !_busy && !_refreshing;
        _visionFallback.Enabled = idle;
        _towerRange.Enabled = idle;
        _attackRange.Enabled = idle;
    }

    internal async Task SetRangeFeatureAsync(string feature, bool enabled)
    {
        if (_disposing || _rangeBusy || _busy || _refreshing) { SetRangeToggles(); return; }
        try
        {
            _settings.Update(settings =>
            {
                switch (feature)
                {
                    case "vision-fallback": settings.UnlimitedZoomCodeFallbackEnabled = enabled; break;
                    case "tower-range": settings.TowerRangeEnabled = enabled; break;
                    case "attack-range": settings.HeroAttackRangeEnabled = enabled; break;
                }
                if (enabled) settings.SkinCoreEnabled = true;
            });
            SetRangeToggles();
            if (enabled && !_enabled.Checked) _enabled.Checked = true;
            if (_inProgress && _core.Enabled && _pageRequests != null)
            {
                _rangeBusy = true; UpdateButtons();
                try
                {
                    var token = _pageRequests.Token;
                    var reply = feature switch
                    {
                        "vision-fallback" => await _core.SetVisionFallbackAsync(enabled, token),
                        "tower-range" => await _core.SetTowerRangeAsync(enabled, token),
                        "attack-range" => await _core.SetAttackRangeAsync(enabled, token),
                        _ => throw new SkinCoreException("invalid_range_feature")
                    };
                    _rangeReply = reply;
                    ApplyRangeState(reply);
                    _rangeStatus.Text = enabled ? "已开启。" : "已关闭。";
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    SetRangeToggles();
                    _rangeStatus.Text = "范围功能应用失败：" + error.Message;
                }
                finally { _rangeBusy = false; }
            }
            else _rangeStatus.Text = enabled ? "已开启，进入对局后生效。" : "已关闭。";
        }
        catch (Exception error)
        {
            SetRangeToggles();
            _rangeStatus.Text = "范围设置保存失败：" + error.Message;
        }
        finally { UpdateButtons(); }
    }

    private async Task EnsureRangeStateAsync()
    {
        if (_disposing || _rangeBusy || !_inProgress || !_core.Enabled || _pageRequests == null) return;
        if (Environment.TickCount64 < _nextRangeAttempt) return;
        var settings = _settings.Load();
        bool wantFallback = settings.UnlimitedZoomCodeFallbackEnabled;
        bool wantTower = settings.TowerRangeEnabled;
        bool wantAttack = settings.HeroAttackRangeEnabled;
        if (wantFallback == _visionFallbackActive && wantTower == _towerRangeActive && wantAttack == _attackRangeActive) return;
        _nextRangeAttempt = Environment.TickCount64 + 2000;
        _rangeBusy = true;
        try
        {
            var token = _pageRequests.Token;
            SkinCoreReply? reply = null;
            if (wantFallback != _visionFallbackActive) reply = await _core.SetVisionFallbackAsync(wantFallback, token);
            if (wantTower != _towerRangeActive) reply = await _core.SetTowerRangeAsync(wantTower, token);
            if (wantAttack != _attackRangeActive) reply = await _core.SetAttackRangeAsync(wantAttack, token);
            if (reply != null) { _rangeReply = reply; ApplyRangeState(reply); }
            _rangeStatus.Text = "范围功能已同步。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _rangeStatus.Text = "范围功能同步失败：" + error.Message; }
        finally { _rangeBusy = false; UpdateButtons(); }
    }
}
