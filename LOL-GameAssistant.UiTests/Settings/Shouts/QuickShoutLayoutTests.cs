using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Reflection;
using Xunit;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class QuickShoutLayoutTests
{
    [Theory]
    [InlineData(820)]
    [InlineData(980)]
    [InlineData(1440)]
    public void OptionInputsAreVisibleAndAligned(int width) => MatchListScrollingTests.OnUiThread(() =>
            {
                using var host = new Form { ClientSize = new Size(width, 760), StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
                using var editor = CreateEditor();
                if (width == 820) editor.Font = new Font(UiMetrics.FontFamily, 11F, FontStyle.Bold);
                host.Controls.Add(editor);
                UiTheme.SetMode("Dark");
                UiTheme.Apply(host);
                host.Show();
                System.Windows.Forms.Application.DoEvents();
                Assert.DoesNotContain(Children(editor), control => control.Name == "quickShoutToggleOptions");
                var inputs = new[] { "_builtInHotkey", "_customHotkey", "_batchHotkey", "_kdaHotkey" }
                    .Select(name => Field<AntdUI.Input>(editor, name)).ToArray();
                foreach (var input in inputs)
                {
                    Assert.True(input.Visible);
                    Assert.InRange(input.Height, 32, 42);
                    Assert.True(input.Width >= 90);
                    Assert.True(input.Parent!.ClientRectangle.Contains(input.Bounds));
                    Assert.Equal(UiTheme.Palette.TextPrimary, input.ForeColor);
                }
                Assert.Single(inputs.Select(input => input.Left).Distinct());
                var cooldown = Field<AntdUI.InputNumber>(editor, "_minimumInterval");
                var typingDelay = Field<AntdUI.InputNumber>(editor, "_typingDelay");
                var clipboard = Field<AntdUI.Checkbox>(editor, "_useClipboard");
                Assert.True(cooldown.Visible);
                Assert.True(cooldown.Height >= 32);
                Assert.True(cooldown.Parent!.ClientRectangle.Contains(cooldown.Bounds), $"Cooldown {cooldown.Bounds}, parent {cooldown.Parent.ClientRectangle}");
                Assert.True(typingDelay.Parent!.ClientRectangle.Contains(typingDelay.Bounds));
                Assert.True(clipboard.RectangleToScreen(clipboard.ClientRectangle).Bottom <= cooldown.RectangleToScreen(cooldown.ClientRectangle).Top);
                Assert.True(cooldown.RectangleToScreen(cooldown.ClientRectangle).Bottom <= typingDelay.RectangleToScreen(typingDelay.ClientRectangle).Top);
                var phrases = Field<AntdUI.Table>(editor, "_phrases");
                var widthTest = Field<AntdUI.Button>(editor, "_testGameWidth");
                Assert.True(widthTest.Visible);
                Assert.True(widthTest.Parent!.ClientRectangle.Contains(widthTest.Bounds), $"Width test {widthTest.Bounds}, parent {widthTest.Parent.ClientRectangle}");
                Assert.True(phrases.Height >= 180);
                if (width == 1440 || width == 820)
                {
                    using var bitmap = new Bitmap(host.ClientSize.Width, host.ClientSize.Height);
                    editor.DrawToBitmap(bitmap, editor.ClientRectangle);
                    bitmap.Save(Path.Combine(Path.GetTempPath(), $"quick-shout-layout-{width}.png"));
                }
            });

    [Theory]
    [InlineData(1100, 760)]
    [InlineData(820, 560)]
    public void LibraryAndPreviewStaySideBySideAndSettingsAreReachable(int width, int height) => MatchListScrollingTests.OnUiThread(() =>
            {
                using var host = new Form { ClientSize = new Size(width, height), ShowInTaskbar = false };
                using var editor = CreateEditor();
                host.Controls.Add(editor); host.Show(); System.Windows.Forms.Application.DoEvents();
                var phrases = Field<AntdUI.Table>(editor, "_phrases");
                var custom = Field<AntdUI.Input>(editor, "_customPhrases");
                var viewport = Children(editor).OfType<System.Windows.Forms.Panel>().Single(panel => panel.Name == "quickShoutViewport");
                var preview = Field<AntdUI.Input>(editor, "_selectedPhrase");
                var clientSend = Field<AntdUI.Button>(editor, "_clientSend");
                var gameSend = Field<AntdUI.Button>(editor, "_gameSend");
                var hotkey = Field<AntdUI.Input>(editor, "_kdaHotkey");
                var playerHotkeys = Field<AntdUI.Checkbox>(editor, "_playerHotkeysEnabled");
                Rectangle BoundsInEditor(Control control) => editor.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                Assert.Same(phrases.Parent, custom.Parent);
                Assert.Equal(BoundsInEditor(phrases).Top, BoundsInEditor(custom).Top);
                Assert.True(BoundsInEditor(phrases).Right < BoundsInEditor(custom).Left);
                Assert.True(BoundsInEditor(custom).Right < BoundsInEditor(preview).Left);
                Assert.InRange(Math.Abs(phrases.Width - custom.Width), 0, 8);
                Assert.Empty(Children(phrases.Parent!).OfType<AntdUI.Button>());
                Assert.True(phrases.Height >= 180);
                Assert.Same(clientSend.Parent, gameSend.Parent);
                Assert.Same(preview.Parent, gameSend.Parent!.Parent);
                Assert.True(BoundsInEditor(preview).Bottom <= BoundsInEditor(gameSend).Top);
                Assert.True(viewport.RectangleToScreen(viewport.ClientRectangle).Contains(gameSend.RectangleToScreen(gameSend.ClientRectangle)));
                Assert.True(hotkey.Visible);
                Assert.True(playerHotkeys.Visible);
                Assert.False(viewport.HorizontalScroll.Visible);
                if (Environment.GetEnvironmentVariable("QUICK_SHOUT_PREVIEWS") is string folder)
                {
                    Directory.CreateDirectory(folder);
                    using var bitmap = new Bitmap(editor.Width, editor.Height);
                    editor.DrawToBitmap(bitmap, editor.ClientRectangle);
                    bitmap.Save(Path.Combine(folder, $"quick-shout-{width}x{height}.png"));
                }
                Assert.Equal(height == 560, viewport.VerticalScroll.Visible);
                viewport.ScrollControlIntoView(hotkey);
                Assert.True(viewport.RectangleToScreen(viewport.ClientRectangle).Contains(hotkey.RectangleToScreen(hotkey.ClientRectangle)));
            });

    [Fact]
    public void PressingCombinationCapturesAndPersistsIt() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var editor = CreateEditor();
                var input = Field<AntdUI.Input>(editor, "_kdaHotkey");
                var args = new KeyEventArgs(Keys.Control | Keys.Alt | Keys.K);
                typeof(QuickShoutForm).GetMethod("CaptureHotkey", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [input, args]);
                Assert.Equal("Ctrl+Alt+K", input.Text);
                Assert.True(args.SuppressKeyPress);
                var settings = new AssistantSettings();
                editor.WriteSettings(settings);
                Assert.Equal("Ctrl+Alt+K", settings.GameKdaHotkey);
            });

    [Fact]
    public void AntdPhraseRowsToggleMultipleSelectionAndKeepLibraryOrder() => MatchListScrollingTests.OnUiThread(() =>
            {
                using var editor = CreateEditor();
                using var host = new Form { ClientSize = new Size(1100, 780), ShowInTaskbar = false };
                editor.LoadSettings(new AssistantSettings());
                host.Controls.Add(editor); host.Show(); System.Windows.Forms.Application.DoEvents();
                var table = Field<AntdUI.Table>(editor, "_phrases");
                Assert.True(table.MultipleRows);
                table.SelectedIndexs = [];
                void ClickRow(int row)
                {
                    var cell = table.CellRectangle(row, 1);
                    Assert.True(cell.Width > 0 && cell.Height > 0);
                    var args = new MouseEventArgs(MouseButtons.Left, 1, cell.Left + 12, cell.Top + cell.Height / 2, 0);
                    typeof(AntdUI.Table).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(table, [args]);
                    typeof(AntdUI.Table).GetMethod("OnMouseUp", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(table, [args]);
                }
                ClickRow(3); ClickRow(1);
                var saved = new AssistantSettings(); editor.WriteSettings(saved);
                Assert.Equal(["D|我去支援，请注意地图。", "D|准备打龙，麻烦先做视野。"], saved.QuickShoutSelectedPhrases);
                ClickRow(3); editor.WriteSettings(saved);
                Assert.Equal(["D|我去支援，请注意地图。"], saved.QuickShoutSelectedPhrases);
            });

    private static QuickShoutForm CreateEditor() => new(null!, (_, _, _, _, _) => Task.FromResult(default(GameShoutSendResult)),
        (_, _, _, _, _) => Task.FromResult(default(GameShoutSendResult)), () => Task.FromResult(default(GameShoutSendResult)), () => { });

    private static T Field<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static IEnumerable<Control> Children(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Children(child)));
}