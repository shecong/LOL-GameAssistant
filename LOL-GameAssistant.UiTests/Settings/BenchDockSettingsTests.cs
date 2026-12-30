using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Infrastructure.Settings;
using System.Reflection;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class BenchDockSettingsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lga-bench-settings-");
    private string SettingsPath => Path.Combine(_directory.FullName, "settings.json");
    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void LegacyFileRemainsEmbeddedUntilOptInAndKeepsAutomationAfterRestart()
    {
        const string legacy = """
            {
              "autoSwapAramBench": true,
              "aramBenchPriorityChampions": ["阿狸", "盖伦"],
              "champSelectBenchEnhanced": false,
              "champSelectCompanionFallbackEnabled": false,
              "windowOpacityPercent": 78
            }
            """;
        File.WriteAllText(SettingsPath, legacy);
        var store = new LegacyApplicationSettingsStore(SettingsPath);
        var original = store.Load();
        Assert.Equal("Embedded", original.ChampSelectBenchDock);
        Assert.Equal(500, original.ChampSelectBenchDockOffset);
        Assert.Equal(legacy, File.ReadAllText(SettingsPath));

        store.Update(settings =>
        {
            settings.ChampSelectBenchDock = "Right";
            settings.ChampSelectBenchDockOffset = 824;
        });
        var restored = new LegacyApplicationSettingsStore(SettingsPath).Load();
        Assert.Equal("Right", restored.ChampSelectBenchDock);
        Assert.Equal(824, restored.ChampSelectBenchDockOffset);
        Assert.True(restored.AutoSwapAramBench);
        Assert.Equal(new[] { "阿狸", "盖伦" }, restored.AramBenchPriorityChampions);
        Assert.False(restored.ChampSelectBenchEnhanced);
        Assert.False(restored.ChampSelectCompanionFallbackEnabled);
        Assert.Equal(78, restored.WindowOpacityPercent);
    }

    [Theory]
    [InlineData("Top", null, "Top", 500)]
    [InlineData("Bottom", -5, "Bottom", 0)]
    [InlineData("Left", 1004, "Left", 1000)]
    [InlineData("Unknown", 500, "Embedded", 500)]
    public void PartialDockPreferencesDoNotInvalidateOtherSettings(string side, int? offset, string expectedSide, int expectedOffset)
    {
        File.WriteAllText(SettingsPath, Newtonsoft.Json.JsonConvert.SerializeObject(new
        {
            champSelectBenchDock = side, champSelectBenchDockOffset = offset, windowOpacityPercent = 72
        }));
        var settings = new LegacyApplicationSettingsStore(SettingsPath).Load();
        Assert.Equal(72, settings.WindowOpacityPercent);
        Assert.Equal(expectedSide, settings.ChampSelectBenchDock);
        Assert.Equal(expectedOffset, settings.ChampSelectBenchDockOffset);
    }

    [Fact]
    public void DragSyncAndLanguageRefreshKeepOffsetUntilUserChangesEdge() => MatchListScrollingTests.OnUiThread(() =>
    {
        var store = new LegacyApplicationSettingsStore(SettingsPath);
        using var form = new SettingForm(Service<IGameClientLauncher>((_, _) => ""), store,
            Service<ISettingsSecretProtector>((_, _) => null), Service<IClientFeatureService>((_, _) => null),
            Service<ITclsAccountStore>((method, _) => method.Name == "Load" ? Array.Empty<TclsAccount>() : null));
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        Pump((Task)typeof(SettingForm).GetMethod("LoadCachedSettings", flags)!.Invoke(form, null)!);
        typeof(SettingForm).GetField("_isLoading", flags)!.SetValue(form, false);
        Field<AntdUI.Segmented>(form, "_settingsSegmented").SelectIndex = 4;
        var dock = Field<AntdUI.Select>(form, "_champSelectBenchDock");
        Assert.Equal(0, dock.SelectedIndex);
        Assert.Equal(5, dock.Items.Count);
        bool animation = AntdUI.Config.Animation;
        try
        {
            // 老版本可能留下冲突快捷键，换人位置保存不应被它阻断或改写这些键。
            store.Update(settings =>
            {
                settings.QuickShoutHotkeysEnabled = true;
                settings.QuickShoutCustomHotkey = settings.QuickShoutBuiltInHotkey = "F6";
            });
            dock.SelectedIndex = 1;
            Assert.Equal("Top", store.Load().ChampSelectBenchDock);
            var dragged = store.Update(settings =>
            {
                settings.ChampSelectBenchDock = "Left";
                settings.ChampSelectBenchDockOffset = 316;
            });
            form.SyncBenchDock(dragged);
            form.ApplyLanguage();
            Assert.Equal(3, dock.SelectedIndex);
            Assert.Equal(316, Field<LOL_GameAssistant.Domain.Settings.AssistantSettings>(form, "_config").ChampSelectBenchDockOffset);

            var master = Field<AntdUI.Checkbox>(form, "_champSelectCompanionEnabled");
            master.Checked = false;
            Assert.False(dock.Enabled);
            master.Checked = true;
            Assert.True(dock.Enabled);
            var restored = new LegacyApplicationSettingsStore(SettingsPath).Load();
            Assert.Equal("Left", restored.ChampSelectBenchDock);
            Assert.Equal(316, restored.ChampSelectBenchDockOffset);
            Assert.Equal("F6", restored.QuickShoutCustomHotkey);
            dock.SelectedIndex = 2;
            Assert.Equal("Bottom", store.Load().ChampSelectBenchDock);
            Assert.Equal(500, store.Load().ChampSelectBenchDockOffset);
            dock.SelectedIndex = 0;
            Assert.Equal("Embedded", store.Load().ChampSelectBenchDock);
        }
        finally { AntdUI.Config.Animation = animation; }
    });
}
