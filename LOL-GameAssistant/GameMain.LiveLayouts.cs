using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant;

public partial class GameMain
{
    private readonly AntdUI.Select _liveLayoutSelector = new()
    {
        Name = "liveLayoutSelector",
        List = true,
        DropDownArrow = true,
        AccessibleName = "对局布局",
        Radius = 6,
        Font = new Font(UiMetrics.FontFamily, 9)
    };

    private static readonly LiveGameLayout[] LayoutOptions = [LiveGameLayout.Classic, LiveGameLayout.PanoramicCards];
    private bool _restoringLiveLayout;

    private void ConfigureLiveLayoutSelector()
    {
        _liveLayoutSelector.Items.AddRange(new object[] {
            "布局：经典卡片", "布局：双排全景"
        });
        var preferences = _settingsStore.Load();
        var stored = preferences.LiveGameLayout;
        _liveLayoutSelector.SelectedIndex = Array.IndexOf(LayoutOptions, Enum.IsDefined(stored) ? stored : LiveGameLayout.PanoramicCards);
        liveGameForm.SetDisplayLayout(LayoutOptions[_liveLayoutSelector.SelectedIndex]);
        var settingsButton = new AntdUI.Button
        {
            Name = "liveGameSettings",
            Text = "设置",
            AccessibleName = "对局设置",
            Width = 76,
            Dock = DockStyle.Right,
            Radius = 6
        };
        settingsButton.Click += (_, _) =>
        {
            var current = _settingsStore.Load();
            using var dialog = new LiveGameSettingsForm(current.LiveHistoryFilter, filter =>
            {
                _settingsStore.Update(settings => settings.LiveHistoryFilter = filter);
                liveGameForm.SetHistoryFilter(filter);
            }, current.LiveClassicHistoryRows, rows =>
            {
                var latest = _settingsStore.Update(settings => settings.LiveClassicHistoryRows = rows);
                liveGameForm.SetClassicHistoryRows(latest.LiveClassicHistoryRows);
            });
            dialog.ShowDialog(this);
        };
        liveGameForm.SetHistoryFilter(preferences.LiveHistoryFilter);
        liveGameForm.SetClassicHistoryRows(preferences.LiveClassicHistoryRows);
        liveGameForm.AttachLayoutSelector(_liveLayoutSelector, settingsButton);
        _liveLayoutSelector.SelectedIndexChanged += (_, _) =>
        {
            if (_restoringLiveLayout || _liveLayoutSelector.SelectedIndex < 0) return;
            var previous = liveGameForm.DisplayLayout;
            try
            {
                var latest = _settingsStore.Update(settings => settings.LiveGameLayout = LayoutOptions[_liveLayoutSelector.SelectedIndex]);
                liveGameForm.SetDisplayLayout(latest.LiveGameLayout);
            }
            catch (Exception error)
            {
                _restoringLiveLayout = true;
                try { _liveLayoutSelector.SelectedIndex = Array.IndexOf(LayoutOptions, previous); }
                finally { _restoringLiveLayout = false; }
                RuntimeDiagnostics.WriteException(error);
                UiMessage.error(this, $"布局切换失败：{error.Message}");
            }
        };
        _liveLayoutSelector.BackColor = UiTheme.Palette.SurfaceRaised;
        _liveLayoutSelector.ForeColor = UiTheme.Palette.TextPrimary;
        _liveLayoutSelector.Visible = IsLiveGameTabActive;
        tabs1.SelectedIndexChanged += (_, _) => _liveLayoutSelector.Visible = IsLiveGameTabActive;
    }
}
