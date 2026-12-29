using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Reflection;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class FeatureSwitchboardTests
{
    // 独立列出应展示的开关，避免数量相同但有选项漏掉或被替换时仍通过。
    private static readonly string[] ExpectedSwitchIds =
    [
        "AutoMatch", "AutoAccept", "AutoBan", "AutoPick", "AutoPickPreselectOnly", "SkipAutoPickOnFill",
        "AutoSwapAramBench", "AutoRefresh", "NotifyOnGameEnd", "AutoHonor", "AutoReturnToLobby",
        "AutoReturnStartMatchmaking", "AutoLaunchGameClient", "TclsAutoLoginEnabled", "LaunchOnStartup",
        "RuntimeDiagnosticsEnabled", "TrafficMonitoringEnabled", "HighPerformanceEnabled", "AntdUiAnimationsEnabled",
        "MinimizeToTray", "HoldToTopOnlyWhenLeagueFocused", "BattleOverlayEnabled", "WallpaperEnabled",
        "ChampSelectKdaAnnouncementEnabled", "GameKdaAnnouncementEnabled", "QuickShoutHotkeysEnabled",
        "GameKdaHotkeyEnabled", "GameKdaPlayerHotkeysEnabled", "GameKdaPremadeAnnouncementEnabled",
        "QuickShoutPerCharacter", "QuickShoutSendToAll", "QuickShoutUseClipboard", "CompositeRatingEnabled",
        "RecommendationEnabled", "DynamicRefreshEnabled", "ShowRecommendationPopup", "RecommendationOverlayEnabled",
        "OpggBuildAssistantEnabled", "AutoApplyRuneBuild", "MayhemOverlayEnabled", "MayhemAutoScanEnabled",
        "EnemyJungleRouteEnabled", "ChampSelectCompanionEnabled", "ChampSelectRuneButtonEnabled",
        "ChampSelectTeamHoverEnabled", "ChampSelectBenchEnhanced", "ChampSelectBenchPriorityHighlight",
        "ChampSelectCompanionFallbackEnabled", "DoNotDisturb", "QuietInGame", "AnnouncePentakills",
        "AnnounceLegendary", "AnnouncePromotions", "PenguVisualsEnabled", "SkinEnabled", "UnlimitedZoomEnabled",
        "UnlimitedZoomCodeFallbackEnabled", "TowerRangeEnabled", "HeroAttackRangeEnabled"
    ];

    [Fact]
    public void GeneralModesStayInSyncBeforeAndAfterOpeningTheirPages() => MatchListScrollingTests.OnUiThread(() =>
    {
        var store = new TestStore();
        using var settings = CreateSettings(store);
        Pump((Task)typeof(SettingForm).GetMethod("LoadCachedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null)!);
        typeof(SettingForm).GetField("_isLoading", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, false);
        var navigation = FieldOf<AntdUI.Segmented>(settings, "_settingsSegmented");
        navigation.SelectIndex = 7;
        var performance = Find<AntdUI.Switch>(settings, "feature_HighPerformanceEnabled");
        var animations = Find<AntdUI.Switch>(settings, "feature_AntdUiAnimationsEnabled");
        var composite = Find<AntdUI.Switch>(settings, "feature_CompositeRatingEnabled");
        Assert.True(performance.Checked && animations.Checked && composite.Checked);
        Assert.Equal(0, store.Writes);
        bool originalAnimation = AntdUI.Config.Animation;
        try
        {
            performance.Checked = false;
            animations.Checked = false;
            composite.Checked = false;
            Assert.False(store.Load().HighPerformanceEnabled);
            Assert.False(store.Load().AntdUiAnimationsEnabled);
            Assert.True(store.Load().UseTraditionalKdaRating);
            Assert.Equal(3, store.Writes);

            navigation.SelectIndex = 2;
            var performanceMode = FieldOf<AntdUI.Segmented>(settings, "_performanceMode");
            var animationMode = FieldOf<AntdUI.Switch>(settings, "_antdUiAnimations");
            Assert.Equal(0, performanceMode.SelectIndex);
            Assert.False(animationMode.Checked);
            performanceMode.SelectIndex = 1;
            animationMode.Checked = true;
            navigation.SelectIndex = 4;
            var ratingMode = FieldOf<AntdUI.Segmented>(settings, "_ratingMode");
            Assert.Equal(1, ratingMode.SelectIndex);
            ratingMode.SelectIndex = 0;
            navigation.SelectIndex = 7;
            Assert.True(performance.Checked && animations.Checked && composite.Checked);
            Assert.Equal(6, store.Writes);

            store.Reject = true;
            performance.Checked = false;
            composite.Checked = false;
            Assert.True(performance.Checked && composite.Checked);
            Assert.Equal(1, performanceMode.SelectIndex);
            Assert.Equal(0, ratingMode.SelectIndex);
        }
        finally { AntdUI.Config.Animation = originalAnimation; }
    });

    [Fact]
    public void CentralSwitchesSynchronizeWithoutSavingUnrelatedDrafts() => MatchListScrollingTests.OnUiThread(() =>
    {
        var store = new TestStore();
        using var settings = CreateSettings(store);
        // Use cached hydration without a live client, registry changes, or process-wide runtime state.
        var load = (Task)typeof(SettingForm).GetMethod("LoadCachedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null)!;
        Pump(load);
        typeof(SettingForm).GetField("_isLoading", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, false);
        Assert.Equal(0, store.Writes);
        var navigation = FieldOf<AntdUI.Segmented>(settings, "_settingsSegmented");
        navigation.SelectIndex = 3;
        var shout = Children(settings).OfType<QuickShoutForm>().Single();
        FieldOf<AntdUI.Input>(shout, "_customPhrases").Text = "词库草稿";
        FieldOf<AntdUI.Input>(settings, "_apiKey").Text = "密钥草稿";

        navigation.SelectIndex = 7;
        var match = Find<AntdUI.Switch>(settings, "feature_AutoAccept");
        var clipboard = Find<AntdUI.Switch>(settings, "feature_QuickShoutUseClipboard");
        match.Checked = true;
        clipboard.Checked = true;
        Assert.Equal(2, store.Writes);
        Assert.True(store.Load().AutoAccept);
        Assert.True(store.Load().QuickShoutUseClipboard);
        Assert.True(FieldOf<AntdUI.Switch>(settings, "swi_gametrue").Checked);
        Assert.True(FieldOf<AntdUI.Checkbox>(shout, "_useClipboard").Checked);
        Assert.False(FieldOf<AntdUI.InputNumber>(shout, "_typingDelay").Enabled);
        Assert.Equal("词库草稿", FieldOf<AntdUI.Input>(shout, "_customPhrases").Text);
        Assert.Empty(store.Load().QuickMessageCustomPhrases);
        Assert.Empty(store.Load().Ai.EncryptedApiKey);

        navigation.SelectIndex = 0;
        FieldOf<AntdUI.Switch>(settings, "swi_gametrue").Checked = false;
        navigation.SelectIndex = 3;
        FieldOf<AntdUI.Checkbox>(shout, "_useClipboard").Checked = false;
        navigation.SelectIndex = 7;
        Assert.False(match.Checked);
        Assert.False(clipboard.Checked);
        Assert.Equal(4, store.Writes);

        store.Reject = true;
        match.Checked = true;
        clipboard.Checked = true;
        Assert.False(match.Checked);
        Assert.False(clipboard.Checked);
        Assert.False(store.Load().AutoAccept);
        Assert.False(store.Load().QuickShoutUseClipboard);
    });

    [Fact]
    public void LinkedOptionsFollowParentsFromEitherPageAndRestoreSavedPreferences() => MatchListScrollingTests.OnUiThread(() =>
    {
        var store = new TestStore();
        store.Save(new AssistantSettings
        {
            AutoPickPreselectOnly = true, AutoReturnStartMatchmaking = true,
            ChampSelectKdaAnnouncementEnabled = false, GameKdaAnnouncementEnabled = false,
            GameKdaHotkeyEnabled = false, GameKdaPlayerHotkeysEnabled = false,
            Ai = new() { RecommendationEnabled = false, DynamicRefreshEnabled = true, RecommendationOverlayEnabled = true }
        });
        using var settings = CreateSettings(store);
        Pump((Task)typeof(SettingForm).GetMethod("LoadCachedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null)!);
        typeof(SettingForm).GetField("_isLoading", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, false);
        var navigation = FieldOf<AntdUI.Segmented>(settings, "_settingsSegmented");
        navigation.SelectIndex = 7;
        AntdUI.Switch Toggle(string id) => Find<AntdUI.Switch>(settings, "feature_" + id);

        var preselect = Toggle("AutoPickPreselectOnly");
        var skipFill = Toggle("SkipAutoPickOnFill");
        Assert.False(preselect.Enabled || preselect.Checked);
        Assert.False(skipFill.Enabled || skipFill.Checked);
        Toggle("AutoPick").Checked = true;
        Assert.True(preselect.Enabled && preselect.Checked && skipFill.Enabled && skipFill.Checked);
        navigation.SelectIndex = 0;
        Assert.True(FieldOf<AntdUI.Switch>(settings, "_preselectOnly").Enabled);
        FieldOf<AntdUI.Switch>(settings, "swi_xyx").Checked = false;
        Assert.False(FieldOf<AntdUI.Switch>(settings, "_preselectOnly").Enabled);
        Assert.True(store.Load().AutoPickPreselectOnly);

        navigation.SelectIndex = 7;
        Assert.False(preselect.Enabled || preselect.Checked);
        var resume = Toggle("AutoReturnStartMatchmaking");
        Assert.False(resume.Enabled || resume.Checked);
        Toggle("AutoReturnToLobby").Checked = true;
        Assert.True(resume.Enabled && resume.Checked);
        Toggle("AutoReturnToLobby").Checked = false;
        Assert.False(resume.Enabled || resume.Checked);
        Assert.True(store.Load().AutoReturnStartMatchmaking);

        var refresh = Toggle("DynamicRefreshEnabled");
        var popup = Toggle("ShowRecommendationPopup");
        var overlay = Toggle("RecommendationOverlayEnabled");
        Assert.All(new[] { refresh, popup, overlay }, child => Assert.False(child.Enabled || child.Checked));
        Toggle("RecommendationEnabled").Checked = true;
        Assert.All(new[] { refresh, popup, overlay }, child => Assert.True(child.Enabled && child.Checked));
        Assert.False(store.Load().Ai.ShowRecommendationPopup); // Legacy values are not rewritten on load.
        int before = store.Writes;
        popup.Checked = false;
        Assert.False(overlay.Checked);
        Assert.False(store.Load().Ai.ShowRecommendationPopup || store.Load().Ai.RecommendationOverlayEnabled);
        Assert.Equal(before + 1, store.Writes);

        navigation.SelectIndex = 4;
        var originalOverlay = FieldOf<AntdUI.Checkbox>(settings, "_overlayEnabled");
        originalOverlay.Checked = true;
        Assert.True(FieldOf<AntdUI.Checkbox>(settings, "_showPopup").Checked);
        Assert.True(store.Load().Ai.ShowRecommendationPopup && store.Load().Ai.RecommendationOverlayEnabled);
        navigation.SelectIndex = 7;
        Assert.True(popup.Checked && overlay.Checked);
        store.Reject = true;
        overlay.Checked = false;
        Assert.True(popup.Checked && overlay.Checked);
        store.Reject = false;

        var premade = Toggle("GameKdaPremadeAnnouncementEnabled");
        Assert.False(premade.Enabled || premade.Checked);
        Toggle("GameKdaAnnouncementEnabled").Checked = true;
        Toggle("ChampSelectKdaAnnouncementEnabled").Checked = true;
        Toggle("GameKdaAnnouncementEnabled").Checked = false;
        Assert.True(premade.Enabled && premade.Checked);
        Toggle("ChampSelectKdaAnnouncementEnabled").Checked = false;
        Assert.False(premade.Enabled || premade.Checked);
        Assert.True(store.Load().GameKdaPremadeAnnouncementEnabled);

        var draft = Toggle("ChampSelectCompanionEnabled");
        var bench = Toggle("ChampSelectBenchEnhanced");
        var highlight = Toggle("ChampSelectBenchPriorityHighlight");
        var draftOptions = new[] { Toggle("ChampSelectRuneButtonEnabled"), Toggle("ChampSelectTeamHoverEnabled"),
            bench, highlight, Toggle("ChampSelectCompanionFallbackEnabled") };
        draft.Checked = false;
        Assert.All(draftOptions, child => Assert.False(child.Enabled || child.Checked));
        draft.Checked = true;
        Assert.All(draftOptions, child => Assert.True(child.Enabled && child.Checked));
        bench.Checked = false;
        Assert.False(highlight.Enabled || highlight.Checked);
        Assert.True(store.Load().ChampSelectBenchPriorityHighlight);
        bench.Checked = true;
        Assert.True(highlight.Enabled && highlight.Checked);
    });

    [Fact]
    public void BulkActionsEnableParentsFirstAndClearInactivePreferencesOnDisable() => MatchListScrollingTests.OnUiThread(() =>
    {
        bool parent = false, child = true;
        using var page = new FeatureSwitchboard(
        [
            new("test",
            [
                new("parent", "Parent", "", () => parent, v => parent = v),
                new("child", "Child", "", () => child, v => child = v, Prerequisite: () => parent)
            ])
        ]);
        page.RefreshState();
        var childToggle = Find<AntdUI.Switch>(page, "feature_child");
        Assert.False(childToggle.Enabled || childToggle.Checked);
        Assert.Equal(1, page.ApplyAllAsync(false).GetAwaiter().GetResult().Changed);
        Assert.False(child);
        Assert.Equal(2, page.ApplyAllAsync(true).GetAwaiter().GetResult().Changed);
        Assert.True(childToggle.Enabled && childToggle.Checked);
        Assert.Equal(2, page.ApplyAllAsync(false).GetAwaiter().GetResult().Changed);
        Assert.False(parent || child || childToggle.Enabled || childToggle.Checked);
    });

    [Theory]
    [InlineData(760, "Light", false)]
    [InlineData(1594, "Dark", true)]
    public void CardsReflowAndFilterWithoutChangingSettings(int width, string theme, bool twoColumns) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            string oldTheme = UiTheme.Mode, oldLanguage = UiLanguage.Mode;
            UiTheme.SetMode(theme);
            UiLanguage.SetMode("zh-CN");
            try
            {
                var store = new TestStore();
                using var settings = CreateSettings(store);
                using var host = new Form { ClientSize = new Size(width, 780), Opacity = 0, ShowInTaskbar = false };
                settings.Dock = DockStyle.Fill;
                host.Controls.Add(settings);
                host.Show();
                FieldOf<AntdUI.Segmented>(settings, "_settingsSegmented").SelectIndex = 7;
                System.Windows.Forms.Application.DoEvents();
                var page = Find<FeatureSwitchboard>(settings, "generalSettingsDashboard");
                UiTheme.Apply(settings);
                var switches = Children(page).OfType<AntdUI.Switch>().ToArray();
                var expected = ExpectedSwitchIds.Select(id => "feature_" + id)
                    .Concat(NetworkTrafficService.Modules.Select(module => $"feature_Network_{module.Module}"));
                Assert.Equal(expected.Order(StringComparer.Ordinal), switches.Select(toggle => toggle.Name).Order(StringComparer.Ordinal));
                Assert.Equal(switches.Length, switches.Select(toggle => toggle.Name).Distinct().Count());
                Assert.False(Find<AntdUI.Switch>(page, "feature_MayhemAutoScanEnabled").Checked);
                Assert.All(switches, toggle => Assert.False(string.IsNullOrWhiteSpace(toggle.AccessibleDescription)));
                Assert.False(Find<AntdUI.Switch>(page, "feature_TclsAutoLoginEnabled").Enabled);
                Assert.True(Find<AntdUI.Button>(page, "featureEnableAll").Visible);
                Assert.True(Find<AntdUI.Button>(page, "featureDisableAll").Visible);
                var required = NetworkTrafficService.Modules.Where(module => module.AlwaysEnabled).ToArray();
                Assert.Equal(5, required.Length);
                Assert.All(required, module =>
                {
                    var toggle = Find<AntdUI.Switch>(page, $"feature_Network_{module.Module}");
                    Assert.True(toggle.Checked);
                    Assert.False(toggle.Enabled);
                    Assert.False(toggle.TabStop);
                    Assert.Contains("基础功能，始终开启", toggle.AccessibleDescription);
                });
                Assert.True(Find<AntdUI.Switch>(page, "feature_Network_ClientRpc").Enabled);
                var scroll = Find<Panel>(page, "featureCards");
                Assert.True(scroll.VerticalScroll.Visible);
                var cards = scroll.Controls.OfType<AntdUI.Panel>().Where(c => c.Visible).ToArray();
                Assert.Equal(twoColumns ? 2 : 1, cards.Select(c => c.Left).Distinct().Count());
                foreach (var card in cards)
                    foreach (Control row in card.Controls.OfType<TableLayoutPanel>())
                        Assert.True(card.ClientRectangle.Contains(row.Bounds));
                if (Environment.GetEnvironmentVariable("ANTD_UI_PREVIEWS") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    using var image = new Bitmap(settings.Width, settings.Height);
                    settings.DrawToBitmap(image, settings.ClientRectangle);
                    image.Save(Path.Combine(folder, $"feature-switchboard-{width}-{theme}.png"));
                }

                var query = Find<AntdUI.Input>(page, "featureSearch");
                var filter = Find<AntdUI.Select>(page, "featureStatusFilter");
                query.Text = "基础功能，始终开启";
                Assert.All(required, module => Assert.True(Find<AntdUI.Switch>(page, $"feature_Network_{module.Module}").Visible));
                Assert.False(Find<AntdUI.Switch>(page, "feature_Network_ClientRpc").Visible);
                if (twoColumns && Environment.GetEnvironmentVariable("ANTD_UI_PREVIEWS") is { Length: > 0 } previewFolder)
                {
                    using var image = new Bitmap(settings.Width, settings.Height);
                    settings.DrawToBitmap(image, settings.ClientRectangle);
                    image.Save(Path.Combine(previewFolder, "feature-switchboard-required.png"));
                }
                query.Text = "匹配确认";
                Assert.True(Find<AntdUI.Switch>(page, "feature_AutoAccept").Visible);
                Assert.False(Find<AntdUI.Switch>(page, "feature_AutoMatch").Visible);
                filter.SelectedIndex = 1;
                Assert.False(Find<AntdUI.Switch>(page, "feature_AutoAccept").Visible);
                filter.SelectedIndex = 2;
                Assert.True(Find<AntdUI.Switch>(page, "feature_AutoAccept").Visible);
                UiLanguage.SetMode("en-US");
                settings.ApplyLanguage();
                var sections = FieldOf<AntdUI.Segmented>(settings, "_settingsSegmented").Items;
                Assert.Equal("Client visuals", sections[6].Text);
                Assert.Equal("General management", sections[7].Text);
                query.Text = "ready check";
                Assert.True(Find<AntdUI.Switch>(page, "feature_AutoAccept").Visible);
                Assert.False(Find<AntdUI.Switch>(page, "feature_AutoMatch").Visible);
                Assert.Equal(2, filter.SelectedIndex);
                Assert.Equal(0, store.Writes);
            }
            finally { UiTheme.SetMode(oldTheme); UiLanguage.SetMode(oldLanguage); }
        });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SwitchingAtMidPageKeepsViewportInPlace(int filter) => MatchListScrollingTests.OnUiThread(() =>
    {
        var values = Enumerable.Repeat(true, 72).ToArray();
        using var page = new FeatureSwitchboard(Enumerable.Range(0, 12)
            .Select(group => new FeatureSwitchboard.Group($"Group {group}", Enumerable.Range(group * 6, 6)
                .Select(i => new FeatureSwitchboard.Entry($"test{i}", $"Option {i}", "Details",
                    () => values[i], v => values[i] = v)).ToArray())).ToArray());
        using var host = new Form { ClientSize = new Size(815, 575), Opacity = 0, ShowInTaskbar = false };
        page.Dock = DockStyle.Fill;
        host.Controls.Add(page);
        host.Show();
        Find<AntdUI.Select>(page, "featureStatusFilter").SelectedIndex = filter;
        var scroll = Find<Panel>(page, "featureCards");
        var toggle = Find<AntdUI.Switch>(page, "feature_test27");
        scroll.ScrollControlIntoView(toggle);
        toggle.Focus();
        System.Windows.Forms.Application.DoEvents();
        int before = -scroll.AutoScrollPosition.Y;
        Assert.InRange(before, 500, scroll.DisplayRectangle.Height - scroll.ClientSize.Height - 200);
        toggle.Checked = false;
        System.Windows.Forms.Application.DoEvents();
        Assert.False(values[27]);
        Assert.Equal(before, -scroll.AutoScrollPosition.Y);
        if (filter == 0) Assert.True(toggle.Focused);
        else Assert.False(toggle.Visible);
    });

    [Fact]
    public void BulkActionsIgnoreFiltersAndSkipUnavailableOrUnchangedSwitches() => MatchListScrollingTests.OnUiThread(() =>
    {
        bool a = false, b = false, alreadyOn = true;
        int unavailableWrites = 0, linkClicks = 0, alreadyOnWrites = 0;
        using var page = new FeatureSwitchboard(
        [
            new("test",
            [
                new("a", "A", "first", () => a, v => a = v),
                new("b", "B", "second", () => b, null, WriteAsync: v => { b = v; return Task.CompletedTask; }),
                new("alreadyOn", "On", "initially on", () => alreadyOn, v => { alreadyOnWrites++; alreadyOn = v; }),
                new("unavailable", "Unavailable", "", () => false, _ => unavailableWrites++, () => false),
                new("required", "Required", "", () => true, null),
                new("rejected", "Rejected", "", () => false, _ => throw new IOException("test refusal")),
                new("detail", "Details", "", null, null, Open: () => linkClicks++)
            ])
        ]);
        Find<AntdUI.Input>(page, "featureSearch").Text = "not found";
        Find<AntdUI.Select>(page, "featureStatusFilter").SelectedIndex = 1;
        var on = page.ApplyAllAsync(true).GetAwaiter().GetResult();
        Assert.True(a && b && alreadyOn);
        Assert.Equal(2, on.Changed);
        Assert.Equal(1, on.Skipped);
        Assert.Contains("test refusal", Assert.Single(on.Failed));
        Assert.Equal(0, alreadyOnWrites);
        var off = page.ApplyAllAsync(false).GetAwaiter().GetResult();
        Assert.False(a || b || alreadyOn);
        Assert.Equal(3, off.Changed);
        Assert.Equal(1, off.Skipped);
        Assert.Empty(off.Failed);
        Assert.Equal(0, unavailableWrites + linkClicks);
        var protectedSwitch = Find<AntdUI.Switch>(page, "feature_required");
        Assert.True(protectedSwitch.Checked);
        Assert.False(protectedSwitch.Enabled);
    });

    [Fact]
    public void PenguSwitchDoesNotInstallOrOverwriteOtherVisualSettings() => MatchListScrollingTests.OnUiThread(() =>
    {
        using var folder = new TemporaryDirectory();
        Directory.CreateDirectory(folder.Path);
        var visual = new LOL_GameAssistant.Infrastructure.Pengu.PenguVisualSettingsService(() => folder.Path);
        visual.Save(new() { Enabled = true, ShowBadges = false, TierMode = "arena" });
        bool installed = false;
        var plugin = Service<IPenguPluginService>((method, _) => method.Name switch
        {
            "get_PluginsDirectory" => folder.Path,
            "Inspect" => new PenguPluginStatus(installed, installed, false, ""),
            _ => throw new InvalidOperationException("Unexpected Pengu operation: " + method.Name)
        });
        using var settings = CreateSettings(new(), plugin);
        var load = (Task)typeof(SettingForm).GetMethod("LoadCachedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null)!;
        Pump(load);
        typeof(SettingForm).GetField("_isLoading", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, false);
        FieldOf<AntdUI.Segmented>(settings, "_settingsSegmented").SelectIndex = 7;
        var page = Find<FeatureSwitchboard>(settings, "generalSettingsDashboard");
        var toggle = Find<AntdUI.Switch>(page, "feature_PenguVisualsEnabled");
        Assert.False(toggle.Enabled);

        installed = true;
        page.RefreshState();
        Assert.True(toggle.Enabled && toggle.Checked);
        toggle.Checked = false;
        Assert.False(visual.Read().Enabled);
        Assert.False(visual.Read().ShowBadges);
        Assert.Equal("arena", visual.Read().TierMode);
        visual.Save(visual.Read() with { Enabled = true });
        page.RefreshState();
        Assert.True(toggle.Checked);
    });

    private static SettingForm CreateSettings(TestStore store, IPenguPluginService? plugin = null) => new(
        Service<IGameClientLauncher>((_, _) => ""), store,
        Service<ISettingsSecretProtector>((_, _) => null), Service<IClientFeatureService>((_, _) => null),
        Service<ITclsAccountStore>((method, _) => method.Name == "Load" ? Array.Empty<LOL_GameAssistant.Domain.LeagueClient.TclsAccount>() : null),
        penguPlugin: plugin);

    private static IEnumerable<Control> Children(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Children(child)));

    private static T FieldOf<T>(object source, string field) =>
        (T)source.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;

    private static T Find<T>(Control root, string name) where T : Control =>
        Children(root).OfType<T>().Single(control => control.Name == name);

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("feature-switchboard-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class TestStore : IApplicationSettingsStore
    {
        private AssistantSettings _latest = new();
        public int Writes { get; private set; }
        public bool Reject { get; set; }
        public AssistantSettings Load() => _latest.Copy();
        public void Save(AssistantSettings settings)
        {
            if (Reject) throw new IOException("test write refusal");
            _latest = settings.Copy();
            Writes++;
        }
        public string GetStoragePath() => "test-settings.json";
    }
}
