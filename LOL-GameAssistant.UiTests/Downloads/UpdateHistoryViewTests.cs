using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.ApplicationInfo;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class UpdateHistoryViewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyNotesAndHistoryOpenOnLatestAndCanSwitchBack(bool withHistory) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            var release = new UpdateRelease(new Version(1, 2, 3), "v1.2.3", "https://example.invalid/", "最新说明")
            {
                History = withHistory ? [new("1.2.3", "最新说明"), new("1.2.2", "上一版说明")] : []
            };
            using var view = new UpdateHistoryView(release);
            using var window = new Form { Size = new(700, 480), Opacity = 0, ShowInTaskbar = false };
            window.Controls.Add(view);
            window.Show();
            System.Windows.Forms.Application.DoEvents();
            var versions = Assert.IsType<AntdUI.Menu>(view.Controls["UpdateHistoryVersions"]);
            var notes = Assert.IsAssignableFrom<Control>(view.Controls["UpdateReleaseNotes"]);
            Assert.Equal(withHistory ? 2 : 1, versions.Items.Count);
            Assert.True(versions.Items[0].Select);
            Assert.Equal("最新说明", notes.Text);
            if (!withHistory) return;
            versions.Select(versions.Items[1], false);
            Assert.Equal("上一版说明", notes.Text);
            Assert.Equal(notes.Text, notes.AccessibleName);
            versions.Select(versions.Items[0], false);
            Assert.Equal("最新说明", notes.Text);
            Assert.Equal("v1.2.3", release.TagName);
        });
}
