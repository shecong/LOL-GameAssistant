using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;
using Xunit;

namespace LOL_GameAssistant.UiTests;

/// <summary>外服换肤页：开关走协调器、失败回退、目录状态可读、目录来自客户端皮肤并写入所选皮肤。</summary>
public sealed class ForeignSkinPageTests
{
    [Fact]
    public void EnablingSwitchOwnsForeignEngineAndStaysChecked() => MatchListScrollingTests.OnUiThread(() =>
            {
                var engines = new Engines();
                var foreign = new Foreign();
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, engines, new Settings());
                host.Controls.Add(page); host.Show();

                var toggle = Find<AntdUI.Switch>(page, "ForeignSkinEnabled");
                Assert.False(toggle.Checked);

                toggle.Checked = true;

                Assert.Equal(SkinEngineMode.Foreign, engines.Last);
                Assert.Equal(SkinEngineMode.Foreign, engines.SwitchedTo);
                Assert.True(toggle.Checked);
            });

    [Fact]
    public void FailedEnableRevertsSwitch() => MatchListScrollingTests.OnUiThread(() =>
            {
                var engines = new Engines { FailWith = "请先退出对局，再启用外服换肤。" };
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(new Foreign(), engines, new Settings());
                host.Controls.Add(page); host.Show();

                var toggle = Find<AntdUI.Switch>(page, "ForeignSkinEnabled");
                toggle.Checked = true;

                Assert.False(toggle.Checked);
                Assert.Contains("请先退出对局", Find<AntdUI.Label>(page, "ForeignSkinStatus").Text);
            });

    [Fact]
    public void PageShowsDetectedExecutable() => MatchListScrollingTests.OnUiThread(() =>
            {
                var foreign = new Foreign { DetectedPath = @"E:\game\Riot Games\League of Legends\Game\League of Legends.exe" };
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, new Engines(), new Settings());
                host.Controls.Add(page); host.Show();

                Assert.Contains("League of Legends.exe", Find<AntdUI.Label>(page, "ForeignSkinStatus").Text);
                Assert.Equal("外服换肤", Heading(page));
            });

    [Fact]
    public void CatalogComesFromClientAndAppliesSelectedSkin() => MatchListScrollingTests.OnUiThread(() =>
            {
                var engines = new Engines();
                engines.SelectAsync(SkinEngineMode.Foreign).GetAwaiter().GetResult();
                var foreign = new Foreign
                {
                    DetectedPath = @"E:\game\Riot Games\League of Legends\Game\League of Legends.exe",
                    Catalog = new ForeignSkinCatalog(875, "Sett", "瑟提",
                    [
                        new ForeignSkinCatalogEntry(875000, 0, "瑟提", true),
                        new ForeignSkinCatalogEntry(875001, 1, "至尊 瑟提", false)
                    ])
                };
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, engines, new Settings());
                host.Controls.Add(page); host.Show();

                Find<AntdUI.Button>(page, "ForeignSkinRefresh").PerformClick();
                var skins = Find<AntdUI.Select>(page, "ForeignSkinCatalog");
                Assert.Equal(2, skins.Items.Count);

                skins.SelectedIndex = 1;
                Find<AntdUI.Button>(page, "ForeignSkinApply").PerformClick();
                Assert.Equal(875001, foreign.AppliedSkinId);
                Assert.Equal(875, foreign.AppliedChampionId);
            });

    private static string Heading(Control page) =>
        Descendants(page).OfType<AntdUI.Label>().First(label => label.Text == "外服换肤").Text ?? "";

    private static T Find<T>(Control root, string name) where T : Control =>
        Descendants(root).OfType<T>().Single(control => control.Name == name);

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control nested in Descendants(child)) yield return nested;
        }
    }

    private sealed class Engines : ISkinEngineCoordinator
    {
        public SkinEngineMode Last { get; private set; }
        public SkinEngineMode SwitchedTo { get; private set; }
        public string? FailWith { get; init; }
        private SkinEngineMode _mode = SkinEngineMode.None;

        public event Action? Changed;

        public bool IsEnabled(SkinEngineMode mode) => _mode == mode;

        public Task SetEnabledAsync(SkinEngineMode mode, bool enabled, CancellationToken token = default)
        {
            if (enabled && FailWith is { } message) throw new InvalidOperationException(message);
            Last = mode;
            if (enabled) SwitchedTo = mode;
            _mode = enabled ? mode : SkinEngineMode.None;
            Changed?.Invoke();
            return Task.CompletedTask;
        }

        public Task SelectAsync(SkinEngineMode mode, CancellationToken token = default)
        {
            _mode = mode;
            Changed?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class Foreign : IForeignSkinService
    {
        public string DetectedPath { get; init; } = "";
        public ForeignSkinCatalog? Catalog { get; init; }
        public int AppliedChampionId { get; private set; }
        public int AppliedSkinId { get; private set; }
        public event Action? Changed;
        public bool Enabled { get; private set; }
        public bool Available => DetectedPath.Length > 0;
        public ForeignSkinAvailability Availability => Available ? ForeignSkinAvailability.Available : ForeignSkinAvailability.GamePathMissing;
        public string GamePath => DetectedPath.Length > 0 ? Path.GetDirectoryName(DetectedPath)! : "";
        public ForeignSkinTarget Target => DetectedPath.Length > 0
            ? new ForeignSkinTarget(GamePath, DetectedPath, "16.24.1", true)
            : ForeignSkinTarget.Empty;
        public string Status => Available ? "已识别外服客户端。" : "尚未检测到外服客户端。";
        public string? LastError => null;

        public bool SetGamePath(string path) { Changed?.Invoke(); return Available; }

        public Task SetEnabledAsync(bool enabled, CancellationToken token = default)
        {
            Enabled = enabled;
            Changed?.Invoke();
            return Task.CompletedTask;
        }

        public Task<ForeignSkinCatalog?> ReadCatalogAsync(CancellationToken token = default) => Task.FromResult(Catalog);

        public Task<ClientFeatureResult> ApplyAsync(int championId, int skinId, int chromaId,
            CancellationToken token = default, bool allowWhileRunning = false)
        {
            AppliedChampionId = championId;
            AppliedSkinId = skinId;
            return Task.FromResult(ClientFeatureResult.Success("已写入"));
        }

        public ClientFeatureResult Restore(string reason) => ClientFeatureResult.Success("已还原");
    }

    private sealed class Settings : IApplicationSettingsStore
    {
        public AssistantSettings Value { get; private set; } = new();
        public AssistantSettings Load() => Clone(Value);
        public void Save(AssistantSettings settings) => Value = Clone(settings);
        public AssistantSettings Update(Action<AssistantSettings> update)
        {
            AssistantSettings clone = Clone(Value);
            update(clone);
            clone.Normalize();
            Value = clone;
            return Clone(clone);
        }
        public string GetStoragePath() => "";
        private static AssistantSettings Clone(AssistantSettings source) =>
            Newtonsoft.Json.JsonConvert.DeserializeObject<AssistantSettings>(
                Newtonsoft.Json.JsonConvert.SerializeObject(source))!;
    }
}
