using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Settings;
using System.Reflection;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class BattleOverlayLayoutSettingsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lga-battle-settings-");
    private string SettingsPath => Path.Combine(_directory.FullName, "settings.json");
    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void LegacyFileDefaultsToStandardAndOnlyOverlayRefreshesOnLayoutChange()
    {
        const string legacy = """{"battleOverlayEnabled":false,"battleOverlayHotkey":"Ctrl+F10","windowOpacityPercent":78}""";
        File.WriteAllText(SettingsPath, legacy);
        var settings = new LegacyApplicationSettingsStore(SettingsPath).Load();
        Assert.Equal(BattleOverlayLayout.Standard, settings.BattleOverlayLayout);
        Assert.Equal(legacy, File.ReadAllText(SettingsPath));
        var changes = new SettingsCoordinator();
        changes.Observe(settings);

        foreach (var mode in new[] { BattleOverlayLayout.Compact, BattleOverlayLayout.Classic, BattleOverlayLayout.Standard })
        {
            new LegacyApplicationSettingsStore(SettingsPath).Update(s => s.BattleOverlayLayout = mode);
            var restored = new LegacyApplicationSettingsStore(SettingsPath).Load();
            Assert.Equal(mode, restored.BattleOverlayLayout);
            Assert.False(restored.BattleOverlayEnabled);
            Assert.Equal("Ctrl+F10", restored.BattleOverlayHotkey);
            Assert.Equal(78, restored.WindowOpacityPercent);
            Assert.Equal(SettingsChange.Overlays, changes.Observe(restored));
            Assert.Equal(SettingsChange.None, changes.Observe(restored));
        }
    }

    [Theory]
    [InlineData("null", BattleOverlayLayout.Standard)]
    [InlineData("-1", BattleOverlayLayout.Standard)]
    [InlineData("99", BattleOverlayLayout.Standard)]
    [InlineData("1.5", BattleOverlayLayout.Standard)]
    [InlineData("\"future\"", BattleOverlayLayout.Standard)]
    [InlineData("\"Standard, Classic\"", BattleOverlayLayout.Standard)]
    [InlineData("{\"mode\":2}", BattleOverlayLayout.Standard)]
    [InlineData("[1,2]", BattleOverlayLayout.Standard)]
    [InlineData("\"1\"", BattleOverlayLayout.Compact)]
    [InlineData("\"classic\"", BattleOverlayLayout.Classic)]
    public void ReadLayoutInIsolationFromOtherPreferences(string token, BattleOverlayLayout expected)
    {
        File.WriteAllText(SettingsPath, $$"""
            {"battleOverlayLayout":{{token}},"battleOverlayEnabled":false,"battleOverlayHotkey":"Ctrl+F10","windowOpacityPercent":78}
            """);
        var restored = new LegacyApplicationSettingsStore(SettingsPath).Load();
        Assert.Equal(expected, restored.BattleOverlayLayout);
        Assert.False(restored.BattleOverlayEnabled);
        Assert.Equal("Ctrl+F10", restored.BattleOverlayHotkey);
        Assert.Equal(78, restored.WindowOpacityPercent);
    }

    [Fact]
    public void LazySettingsPagePreservesLayoutAcrossTranslationAndSavesDespiteOldHotkeyConflicts() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var store = new LegacyApplicationSettingsStore(SettingsPath);
            store.Update(s =>
            {
                s.BattleOverlayLayout = BattleOverlayLayout.Classic;
                s.BattleOverlayEnabled = false;
                s.BattleOverlayHotkey = "Ctrl+F10";
                s.QuickShoutHotkeysEnabled = true;
                s.QuickShoutCustomHotkey = s.QuickShoutBuiltInHotkey = "F6";
            });
            var language = UiLanguage.Mode;
            var animation = AntdUI.Config.Animation;
            try
            {
                using var form = new SettingForm(Service<IGameClientLauncher>((_, _) => ""), store,
                    Service<ISettingsSecretProtector>((_, _) => null), Service<IClientFeatureService>((_, _) => null),
                    Service<ITclsAccountStore>((method, _) => method.Name == "Load" ? Array.Empty<TclsAccount>() : null));
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                Pump((Task)typeof(SettingForm).GetMethod("LoadCachedSettings", flags)!.Invoke(form, null)!);
                typeof(SettingForm).GetField("_isLoading", flags)!.SetValue(form, false);
                Field<AntdUI.Segmented>(form, "_settingsSegmented").SelectIndex = 4;
                var selector = Field<AntdUI.Segmented>(form, "_battleOverlayLayout");
                Assert.Equal(3, selector.Items.Count);
                Assert.Equal((int)BattleOverlayLayout.Classic, selector.SelectIndex);
                selector.SelectIndex = (int)BattleOverlayLayout.Compact;
                UiLanguage.SetMode("en-US");
                form.ApplyLanguage();
                Assert.Equal((int)BattleOverlayLayout.Compact, selector.SelectIndex);
                Assert.Equal("Compact", selector.Items[selector.SelectIndex].Text);
                var restored = new LegacyApplicationSettingsStore(SettingsPath).Load();
                Assert.Equal(BattleOverlayLayout.Compact, restored.BattleOverlayLayout);
                Assert.False(restored.BattleOverlayEnabled);
                Assert.Equal("Ctrl+F10", restored.BattleOverlayHotkey);
                Assert.Equal("F6", restored.QuickShoutCustomHotkey);
            }
            finally
            {
                UiLanguage.SetMode(language);
                AntdUI.Config.Animation = animation;
            }
        });
}
