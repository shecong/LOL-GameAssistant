using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Infrastructure.Settings;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class LiveClassicSettingsCompatibilityTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lga-classic-settings-");
    private string SettingsPath => Path.Combine(_directory.FullName, "settings.json");
    public void Dispose() => _directory.Delete(recursive: true);

    private const string Legacy = """
        {
          "LiveGameLayout": 0,
          "LiveHistoryFilter": 1,
          "autoRefresh": true,
          "autoRefreshIntervalSeconds": 47,
          "champSelectBenchDock": "Right",
          "champSelectBenchDockOffset": 827
        }
        """;

    private LegacyApplicationSettingsStore Open() => new(SettingsPath);

    private static void CheckSettings(AssistantSettings settings, int rows)
    {
        Assert.Equal(LiveGameLayout.Classic, settings.LiveGameLayout);
        Assert.Equal(LiveHistoryFilter.CurrentMode, settings.LiveHistoryFilter);
        Assert.Equal(rows, settings.LiveClassicHistoryRows);
        Assert.True(settings.AutoRefresh);
        Assert.Equal(47, settings.AutoRefreshIntervalSeconds);
        Assert.Equal("Right", settings.ChampSelectBenchDock);
        Assert.Equal(827, settings.ChampSelectBenchDockOffset);
    }

    [Fact]
    public void ChangingRowsPreservesLegacyPreferencesAcrossRestartsAndOlderWriters()
    {
        File.WriteAllText(SettingsPath, Legacy);
        var store = Open();
        CheckSettings(store.Load(), 5);
        Assert.Equal(Legacy, File.ReadAllText(SettingsPath));

        store.Update(s => s.LiveClassicHistoryRows = 7);
        CheckSettings(Open().Load(), 7);
        Open().Update(s => s.ThemeMode = "Dark");
        CheckSettings(Open().Load(), 7);

        // 旧版保存设置会省略它不认识的行数字段，其他偏好仍应按旧格式读取。
        var json = JObject.Parse(File.ReadAllText(SettingsPath));
        Assert.Equal(0, json.Value<int?>("LiveGameLayout"));
        Assert.Equal(1, json.Value<int?>("LiveHistoryFilter"));
        Assert.Equal(7, json.Value<int?>("liveClassicHistoryRows"));
        Assert.True(json.Remove("liveClassicHistoryRows"));
        File.WriteAllText(SettingsPath, json.ToString());
        var restored = Open().Load();
        CheckSettings(restored, 5);
        Assert.Equal("Dark", restored.ThemeMode);
    }

    [Fact]
    public void DamagedFileFallsBackToPreUpgradeBackupWithFiveRows()
    {
        File.WriteAllText(SettingsPath, Legacy);
        Open().Update(s => s.LiveClassicHistoryRows = 10);
        Assert.Equal(Legacy, File.ReadAllText(SettingsPath + ".bak"));
        File.WriteAllText(SettingsPath, "{");
        CheckSettings(Open().Load(), 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LayoutChangesKeepLegacyShoutFlagIndependentOfSelectedPhrases(bool enabled)
    {
        var legacy = JObject.Parse(Legacy);
        legacy["QuickShoutMultiSelectEnabled"] = enabled;
        string[] phrases = ["D|我去支援，请注意地图。", "C|先回城补给。"];
        legacy["QuickShoutSelectedPhrases"] = JArray.FromObject(phrases);
        File.WriteAllText(SettingsPath, legacy.ToString());

        var store = Open();
        store.Update(s =>
        {
            s.BattleOverlayLayout = BattleOverlayLayout.Compact;
            s.LiveClassicHistoryRows = 7;
        });
        var saved = JObject.Parse(File.ReadAllText(SettingsPath));
        Assert.Equal(enabled, saved.Value<bool?>("QuickShoutMultiSelectEnabled"));
        Assert.Equal(phrases, saved["QuickShoutSelectedPhrases"]!.ToObject<string[]>());

        var restored = Open().Load();
        CheckSettings(restored, 7);
        Assert.Equal(BattleOverlayLayout.Compact, restored.BattleOverlayLayout);
        Assert.Equal(enabled, restored.QuickShoutMultiSelectEnabled);
        Assert.Equal(phrases, restored.QuickShoutSelectedPhrases);
    }

    [Theory]
    [InlineData("\"7\"", 7)]
    [InlineData("\"5 条\"", 5)]
    [InlineData("{\"rows\":7}", 5)]
    [InlineData("[3, 7]", 5)]
    [InlineData("true", 5)]
    [InlineData("-1", 5)]
    [InlineData("7.2", 5)]
    [InlineData("2147483648", 5)]
    public void InvalidRowFieldDoesNotDiscardOtherPreferencesOrRestoreStaleBackup(string value, int expected)
    {
        var current = JObject.Parse(Legacy);
        current.AddFirst(new JProperty("liveClassicHistoryRows", JToken.Parse(value)));
        File.WriteAllText(SettingsPath, current.ToString());
        File.WriteAllText(SettingsPath + ".bak", """{"LiveGameLayout":5,"liveClassicHistoryRows":10}""");

        var store = Open();
        CheckSettings(store.Load(), expected);
        store.Update(s => s.ThemeMode = "Light");
        CheckSettings(Open().Load(), expected);
        var saved = JObject.Parse(File.ReadAllText(SettingsPath));
        Assert.Equal(JTokenType.Integer, saved["liveClassicHistoryRows"]!.Type);
        Assert.Equal(expected, saved.Value<int>("liveClassicHistoryRows"));
    }
}
