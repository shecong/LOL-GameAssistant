using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;

namespace LOL_GameAssistant.BaseViewForm;

public partial class SettingForm
{
    private readonly AntdUI.Switch _wallpaperEnabled = new();
    private readonly AntdUI.Button _choosePoster = new() { Text = "选择 LOL 海报", AutoSize = true };
    private readonly AntdUI.Button _chooseWallpaperFile = new() { Text = "选择本地图片", AutoSize = true };
    private readonly AntdUI.Button _clearWallpaper = new() { Text = "清除图片", AutoSize = true };
    private readonly AntdUI.Label _wallpaperName = new() { Dock = DockStyle.Top, AutoEllipsis = true, Height = 26 };
    private readonly AntdUI.Slider _wallpaperStrength = new()
    {
        MinValue = 10, MaxValue = 100, Value = 30, Dock = DockStyle.Fill,
        Height = 36, AccessibleName = "背景强度", TabStop = true, KeyboardModifyEnabled = true
    };
    private readonly AntdUI.Label _wallpaperStrengthText = new()
    { Dock = DockStyle.Right, Width = 56, TextAlign = ContentAlignment.MiddleCenter };
    private bool _syncingWallpaper;
    private bool _importingWallpaper;

    private WallpaperFiles CreateWallpaperStorage() => new(_settingsStore.GetStoragePath());
    private WallpaperPainter? WindowWallpaper => (FindForm() as GameMain ?? Program.GameMain)?.Wallpaper;

    private void AddWallpaperRows(TableLayoutPanel layout)
    {
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        buttons.Controls.AddRange([_choosePoster, _chooseWallpaperFile, _clearWallpaper]);
        var source = new Panel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top
        };
        source.Controls.Add(_wallpaperName);
        source.Controls.Add(buttons);
        AddSegmentRow(layout, 1, "背景图片：", source);
        AddSegmentRow(layout, 2, "启用背景图：", _wallpaperEnabled);
        var strengthRow = new Panel { Height = 36 };
        strengthRow.Controls.Add(_wallpaperStrength);
        strengthRow.Controls.Add(_wallpaperStrengthText);
        AddSegmentRow(layout, 3, "背景强度：", strengthRow);

        var strengthTimer = new System.Windows.Forms.Timer { Interval = 250 };
        strengthTimer.Tick += (_, _) =>
        {
            strengthTimer.Stop();
            SaveWallpaperStrength();
        };
        Disposed += (_, _) => strengthTimer.Dispose();
        _wallpaperStrength.ValueChanged += (_, _) =>
        {
            if (_syncingWallpaper) return;
            int strength = _wallpaperStrength.Value;
            _wallpaperStrengthText.Text = $"{strength}%";
            WindowWallpaper?.PreviewStrength(strength);
            strengthTimer.Stop();
            strengthTimer.Start();
        };
        _wallpaperStrength.Leave += (_, _) =>
        {
            if (!strengthTimer.Enabled) return;
            strengthTimer.Stop();
            SaveWallpaperStrength();
        };
        _wallpaperEnabled.CheckedChanged += (_, _) =>
        {
            if (!_syncingWallpaper) SaveWallpaperSettings(settings => settings.WallpaperEnabled = _wallpaperEnabled.Checked);
        };
        _clearWallpaper.Click += (_, _) =>
        {
            string oldId = "";
            if (SaveWallpaperSettings(settings =>
            {
                oldId = settings.WallpaperId;
                settings.WallpaperEnabled = false;
                settings.WallpaperId = settings.WallpaperName = "";
            }))
                CreateWallpaperStorage().Remove(oldId);
        };
        _choosePoster.Click += (_, _) => ChooseLolWallpaper();
        _chooseWallpaperFile.Click += async (_, _) => await ChooseLocalWallpaperAsync();
        SyncWallpaperControls();
    }

    private void SaveWallpaperStrength() =>
        SaveWallpaperSettings(settings => settings.WallpaperStrength = _wallpaperStrength.Value);

    private void SyncWallpaperControls()
    {
        _syncingWallpaper = true;
        try
        {
            bool hasImage = !string.IsNullOrEmpty(_config.WallpaperId);
            _wallpaperEnabled.Checked = hasImage && _config.WallpaperEnabled;
            _wallpaperEnabled.Enabled = !_importingWallpaper && hasImage;
            _wallpaperStrength.Value = _config.WallpaperStrength;
            _wallpaperStrengthText.Text = $"{_config.WallpaperStrength}%";
            _wallpaperStrength.Enabled = !_importingWallpaper && _wallpaperEnabled.Checked;
            _clearWallpaper.Enabled = !_importingWallpaper && hasImage;
            _choosePoster.Enabled = _chooseWallpaperFile.Enabled = !_importingWallpaper;
            _wallpaperName.Text = hasImage ? _config.WallpaperName : UiLanguage.T("未选择背景图片");
        }
        finally { _syncingWallpaper = false; }
    }

    private bool SaveWallpaperSettings(Action<AssistantSettings> update, bool reloadImage = false)
    {
        try
        {
            _config = _settingsStore.Update(update);
        }
        catch (Exception error)
        {
            WindowWallpaper?.Apply(_config);
            ReportWallpaperError(error);
            SyncWallpaperControls();
            if (IsApplyingAllFeatureSwitches) throw;
            return false;
        }
        WindowWallpaper?.Apply(_config, reloadImage);
        SyncWallpaperControls();
        return true;
    }

    private void ChooseLolWallpaper()
    {
        using var picker = new WallpaperPosterPickerForm(AppCompositionRoot.ChampionCatalog,
            AppCompositionRoot.ChampionSkinResourceService, AppCompositionRoot.GameAssetService);
        if (picker.ShowDialog(FindForm()) != DialogResult.OK || picker.Poster is not { } image) return;
        SaveWallpaperImage(image, picker.PosterName);
    }

    private async Task ChooseLocalWallpaperAsync()
    {
        using var picker = new OpenFileDialog
        {
            Title = UiLanguage.T("选择本地图片"), Filter = UiLanguage.T("图片文件") + " (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png"
        };
        if (picker.ShowDialog(FindForm()) != DialogResult.OK) return;
        _importingWallpaper = true;
        SyncWallpaperControls();
        try
        {
            string path = picker.FileName;
            using var image = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return WallpaperFiles.Decode(stream);
            }, _lifetime.Token);
            if (!IsDisposed) SaveWallpaperImage(image, Path.GetFileName(path));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!IsDisposed) ReportWallpaperError(error); }
        finally
        {
            _importingWallpaper = false;
            if (!IsDisposed) SyncWallpaperControls();
        }
    }

    private void SaveWallpaperImage(Image image, string name)
    {
        try
        {
            var files = CreateWallpaperStorage();
            string id = files.Save(image);
            string oldId = _config.WallpaperId;
            if (SaveWallpaperSettings(settings =>
            {
                oldId = settings.WallpaperId;
                settings.WallpaperId = id;
                settings.WallpaperName = name;
                settings.WallpaperEnabled = true;
            }, reloadImage: true))
            {
                if (oldId != id) files.Remove(oldId);
            }
            else if (oldId != id) files.Remove(id);
        }
        catch (Exception error) { ReportWallpaperError(error); }
    }

    private void ReportWallpaperError(Exception error)
    {
        RuntimeDiagnostics.WriteException(error);
        if (!IsApplyingAllFeatureSwitches && FindForm() is { } owner)
            UiMessage.error(owner, UiLanguage.T("背景图片操作失败") + " · " + error.Message);
    }
}
