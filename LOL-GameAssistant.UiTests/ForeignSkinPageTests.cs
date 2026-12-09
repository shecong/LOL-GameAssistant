using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Domain.Skins;
using Xunit;

namespace LOL_GameAssistant.UiTests;

/// <summary>外服换肤页：启用开关走协调器、失败时回退、通道与目录状态可读。</summary>
public sealed class ForeignSkinPageTests
{
    [Fact]
    public void EnablingSwitchOwnsForeignEngineAndStaysChecked() => MatchListScrollingTests.OnUiThread(() =>
            {
                var engines = new Engines();
                var foreign = new Foreign();
                var settings = new Settings();
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, engines, settings);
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
                var engines = new Engines { FailWith = "foreign_skin_game_running" };
                var foreign = new Foreign();
                var settings = new Settings();
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, engines, settings);
                host.Controls.Add(page); host.Show();

                var toggle = Find<AntdUI.Switch>(page, "ForeignSkinEnabled");
                toggle.Checked = true;

                Assert.False(toggle.Checked);
                Assert.Contains("请先退出对局", Find<AntdUI.Label>(page, "ForeignSkinStatus").Text);
            });

    [Fact]
    public void PageShowsDetectedExecutableAndChannel() => MatchListScrollingTests.OnUiThread(() =>
            {
                var foreign = new Foreign { DetectedPath = @"E:\game\Riot Games\League of Legends\Game\League of Legends.exe" };
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, new Engines(), new Settings());
                host.Controls.Add(page); host.Show();

                Assert.Contains("League of Legends.exe", Find<AntdUI.Label>(page, "ForeignSkinStatus").Text);
                Assert.Equal(0, Find<AntdUI.Select>(page, "ForeignSkinChannel").SelectedIndex);
                Assert.Equal("外服换肤", Heading(page));
            });

    [Fact]
    public void SelectingChannelPersistsThroughService() => MatchListScrollingTests.OnUiThread(() =>
            {
                var foreign = new Foreign();
                using var host = new Form { ClientSize = new Size(1100, 820), ShowInTaskbar = false };
                using var page = new ForeignSkinForm(foreign, new Engines(), new Settings());
                host.Controls.Add(page); host.Show();

                Find<AntdUI.Select>(page, "ForeignSkinChannel").SelectedIndex = (int)SkinInjectionChannel.KernelCallbackTable;

                Assert.Equal(SkinInjectionChannel.KernelCallbackTable, foreign.Channel);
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
            if (enabled && FailWith is { } code) throw new SkinCoreException(code);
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
        public event Action? Changed;
        public bool Enabled { get; private set; }
        public bool Available => DetectedPath.Length > 0;
        public ForeignSkinAvailability Availability => Available ? ForeignSkinAvailability.Available : ForeignSkinAvailability.GamePathMissing;
        public string GamePath => DetectedPath.Length > 0 ? Path.GetDirectoryName(DetectedPath)! : "";
        public ForeignSkinTarget Target => DetectedPath.Length > 0
            ? new ForeignSkinTarget(GamePath, DetectedPath, "16.23.1", true)
            : ForeignSkinTarget.Empty;
        public SkinInjectionChannel Channel { get; private set; } = SkinInjectionChannel.Classic;
        public bool VanguardActive => false;
        public string Status => Available ? "已识别外服客户端。" : "尚未检测到外服客户端。";

        public bool SetGamePath(string path) { Changed?.Invoke(); return Available; }
        public void SetChannel(SkinInjectionChannel channel) { Channel = channel; Changed?.Invoke(); }
        public Task SetEnabledAsync(bool enabled, CancellationToken token = default)
        {
            Enabled = enabled;
            Changed?.Invoke();
            return Task.CompletedTask;
        }
        public Task<SkinCoreReply> GetCatalogAsync(CancellationToken token = default) =>
            Task.FromResult(new SkinCoreReply { Session = "fake", Model = "Ornn", Entries = [] });
        public Task<SkinCoreReply> ApplyAsync(string session, string entryId, CancellationToken token = default) =>
            Task.FromResult(new SkinCoreReply { Session = session, Ok = true, StateVerified = true });
        public Task<SkinCoreReply> RestoreAsync(string session, CancellationToken token = default) =>
            Task.FromResult(new SkinCoreReply { Session = session, Ok = true });
        public void InvalidateSession() { }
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
