using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Entity;
using LOL_GameAssistant.Helper;
using Newtonsoft.Json;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class GameKdaHotkeyTests
{
    [Fact]
    public void JungleShortcutRequiresEnablementAndRejectsConflicts()
    {
        var settings = new AssistantSettings();
        Assert.DoesNotContain(QuickShoutHotkeyAction.EnemyJungleRoute, Bindings(settings).Values);
        settings.EnemyJungleRouteEnabled = true;
        Assert.Equal(QuickShoutHotkeyAction.EnemyJungleRoute, Bindings(settings)[Keys.F10]);
        Assert.False(WindowHoldController.HasGameHotkeyConflict(settings));
        settings.EnemyJungleRouteHotkey = "Ctrl+F10";
        Assert.Equal(QuickShoutHotkeyAction.EnemyJungleRoute, Bindings(settings)[Keys.Control | Keys.F10]);
        settings.EnemyJungleRouteHotkey = "F9";
        Assert.True(WindowHoldController.HasGameHotkeyConflict(settings));
        Assert.DoesNotContain(Keys.F9, Bindings(settings).Keys);
        settings.EnemyJungleRouteHotkey = settings.BattleOverlayHotkey;
        settings.BattleOverlayEnabled = true;
        Assert.True(WindowHoldController.HasBattleOverlayHotkeyConflict(settings));
    }

    [Fact]
    public void HomePickerRequiresCoreButDoesNotRequireCyclingHotkeys()
    {
        var settings = new AssistantSettings { SkinCoreEnabled = false, SkinHotkeysEnabled = false };
        Assert.DoesNotContain(QuickShoutHotkeyAction.SkinPicker, Bindings(settings).Values);
        settings.SkinCoreEnabled = true;
        Assert.Equal(QuickShoutHotkeyAction.SkinPicker, Bindings(settings)[Keys.Home]);
        Assert.False(WindowHoldController.HasGameHotkeyConflict(settings));
        settings.SkinPickerHotkey = "Ctrl+F10";
        Assert.Equal(QuickShoutHotkeyAction.SkinPicker, Bindings(settings)[Keys.Control | Keys.F10]);
        Assert.DoesNotContain(Keys.Home, Bindings(settings).Keys);
        settings.SkinPickerHotkey = "Home";
        settings.BattleOverlayEnabled = true; settings.BattleOverlayHotkey = "Home";
        Assert.True(WindowHoldController.HasBattleOverlayHotkeyConflict(settings));
        Assert.True(WindowHoldController.HasGameHotkeyConflict(settings));
    }

    [Fact]
    public void SkinBindingsRequireBothSwitchesAndRejectConflicts()
    {
        var settings = new AssistantSettings { SkinCoreEnabled = true, SkinHotkeysEnabled = true };
        var bindings = Bindings(settings);
        Assert.Equal(QuickShoutHotkeyAction.SkinNext, bindings[Keys.Control | Keys.Alt | Keys.Right]);
        Assert.Equal(QuickShoutHotkeyAction.SkinPrevious, bindings[Keys.Control | Keys.Alt | Keys.Left]);
        Assert.DoesNotContain(Keys.Control | Keys.Alt | Keys.Enter, bindings.Keys);
        settings.SkinCoreEnabled = false; Assert.DoesNotContain(Bindings(settings).Values, value => value >= QuickShoutHotkeyAction.SkinPrevious);
        settings.SkinCoreEnabled = true; settings.SkinNextHotkey = "F9";
        Assert.True(WindowHoldController.HasGameHotkeyConflict(settings)); Assert.DoesNotContain(Bindings(settings).Values, value => value == QuickShoutHotkeyAction.SkinNext);
    }

    [Fact]
    public void NumpadDigitsMapToTenPlayersIndependentlyOfOtherActions()
    {
        var settings = new AssistantSettings { QuickShoutHotkeysEnabled = false, GameKdaHotkeyEnabled = false };
        var bindings = Bindings(settings);
        Assert.Equal(10, bindings.Count);
        for (int slot = 0; slot < 10; slot++)
            Assert.Equal((QuickShoutHotkeyAction)(100 + slot), bindings[slot == 9 ? Keys.NumPad0 : Keys.NumPad1 + slot]);
        Assert.DoesNotContain(Keys.D1, bindings.Keys);
        settings.GameKdaPlayerHotkeysEnabled = false;
        Assert.Empty(Bindings(settings));
    }

    [Fact]
    public void ManualKdaWorksWithAutoAndPhraseHotkeysDisabled()
    {
        var settings = new AssistantSettings { GameKdaAnnouncementEnabled = false, QuickShoutHotkeysEnabled = false, GameKdaPlayerHotkeysEnabled = false };
        Assert.Equal(QuickShoutHotkeyAction.GameKda, Assert.Single(Bindings(settings)).Value);
        Assert.True(Bindings(settings).ContainsKey(Keys.F9));
        settings.GameKdaHotkeyEnabled = false;
        Assert.Empty(Bindings(settings));
    }

    [Theory]
    [InlineData("F6", "Oem3")]
    [InlineData("F9", "F9")]
    public void ConflictingKeysNeverDispatchAnotherAction(string kdaKey, string holdKey)
    {
        var settings = new AssistantSettings { GameKdaHotkey = kdaKey, HoldToTopHotkey = holdKey };
        Assert.True(WindowHoldController.HasGameHotkeyConflict(settings));
        Assert.DoesNotContain(Bindings(settings), pair => pair.Key == Enum.Parse<Keys>(kdaKey));
        Assert.Equal(QuickShoutHotkeyAction.RandomCustom, Bindings(settings)[Keys.F7]);
    }

    [Fact]
    public void CustomKdaKeyCanReuseDisabledPhraseKey()
    {
        var settings = new AssistantSettings { QuickShoutHotkeysEnabled = false, GameKdaHotkey = "F6" };
        Assert.False(WindowHoldController.HasGameHotkeyConflict(settings));
        Assert.Equal(QuickShoutHotkeyAction.GameKda, Bindings(settings)[Keys.F6]);
    }

    [Fact]
    public void OldAndSavedSettingsPreserveHotkeyDefaultsAndCustomization()
    {
        var old = JsonConvert.DeserializeObject<SettingConfig>("{\"gameKdaOnePlayerPerLine\":true,\"gameKdaAnnouncementEnabled\":false}")!;
        Assert.True(old.GameKdaHotkeyEnabled);
        Assert.Equal("F9", old.GameKdaHotkey);
        Assert.True(old.GameKdaOnePlayerPerLine);
        Assert.False(old.GameKdaAnnouncementEnabled);
        Assert.False(old.MayhemAutoScanEnabled);
        var mapper = typeof(WindowHoldController).Assembly.GetType("LOL_GameAssistant.Infrastructure.Settings.LegacySettingsMapper")!;
        var domain = new AssistantSettings { MayhemAutoScanEnabled = true, GameKdaHotkeyEnabled = false, GameKdaHotkey = "F10", GameKdaCustomRemarks = new() { ["Lower"] = "句子一\n句子二 {kda}" } };
        var saved = (SettingConfig)mapper.GetMethod("ToLegacy")!.Invoke(null, [domain])!;
        var restored = JsonConvert.DeserializeObject<SettingConfig>(JsonConvert.SerializeObject(saved))!;
        var result = (AssistantSettings)mapper.GetMethod("ToDomain")!.Invoke(null, [restored])!;
        Assert.True(result.MayhemAutoScanEnabled);
        Assert.False(result.GameKdaHotkeyEnabled);
        Assert.Equal("F10", result.GameKdaHotkey);
        Assert.Equal(domain.GameKdaCustomRemarks["Lower"], result.GameKdaCustomRemarks["Lower"]);
    }

    [Fact]
    public void HotkeyEditorKeepsManualAndAutomaticSettingsIndependent() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var editor = new QuickShoutForm(null!, (_, _, _, _, _) => Task.FromResult(default(GameShoutSendResult)),
                    (_, _, _, _, _) => Task.FromResult(default(GameShoutSendResult)),
                    () => Task.FromResult(default(GameShoutSendResult)), () => { });
                var settings = new AssistantSettings { GameKdaHotkey = "F11", GameKdaHotkeyEnabled = true, GameKdaAnnouncementEnabled = false };
                editor.LoadSettings(settings);
                var saved = new AssistantSettings();
                editor.WriteSettings(saved);
                Assert.True(saved.GameKdaHotkeyEnabled);
                Assert.Equal("F11", saved.GameKdaHotkey);
                Assert.False(saved.GameKdaAnnouncementEnabled);
            });

    private static Dictionary<Keys, QuickShoutHotkeyAction> Bindings(AssistantSettings settings) =>
        (Dictionary<Keys, QuickShoutHotkeyAction>)typeof(WindowHoldController)
            .GetMethod("CreateGameHotkeyBindings", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [settings])!;

    [Theory]
    [InlineData("Ctrl+Shift+K", Keys.Control | Keys.Shift | Keys.K)]
    [InlineData("alt+7", Keys.Alt | Keys.D7)]
    [InlineData("F1", Keys.F1)]
    [InlineData("NumPad5", Keys.NumPad5)]
    public void CustomKeysAndModifiersRoundTrip(string text, Keys expected)
    {
        Assert.True(WindowHoldController.TryParseGameHotkey(text, out Keys key));
        Assert.Equal(expected, key);
        Assert.True(WindowHoldController.TryParseGameHotkey(WindowHoldController.FormatGameHotkey(key), out Keys restored));
        Assert.Equal(key, restored);
    }

    [Theory]
    [InlineData("Ctrl")]
    [InlineData("ControlKey")]
    [InlineData("Ctrl+not-a-key")]
    [InlineData("A+B")]
    public void InvalidShortcutsAreRejected(string text) => Assert.False(WindowHoldController.TryParseGameHotkey(text, out _));

    [Fact]
    public void ModifiedKeyDoesNotConflictWithPlainKey()
    {
        var settings = new AssistantSettings { GameKdaHotkey = "Ctrl+F6" };
        Assert.False(WindowHoldController.HasGameHotkeyConflict(settings));
        Assert.Equal(QuickShoutHotkeyAction.GameKda, Bindings(settings)[Keys.Control | Keys.F6]);
        settings.QuickShoutBuiltInHotkey = "Control+F6";
        Assert.True(WindowHoldController.HasGameHotkeyConflict(settings));
    }
}