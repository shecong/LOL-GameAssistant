using LOL_GameAssistant.BaseViewForm;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class ClientUnlockPageTests
{
    [Theory]
    [InlineData(false, true)]  // Apply succeeded.
    [InlineData(false, false)] // Apply was incomplete.
    [InlineData(true, false)]  // Restore succeeded.
    [InlineData(false, false, true)] // Explicit restore works even with the switch off.
    public void SlowUnlockTasksKeepTheUiResponsiveAndUseTheVerifiedState(bool initiallyPatched, bool patchedAfterToggle,
        bool explicitRestore = false) =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            int uiThread = Environment.CurrentManagedThreadId;
            int checks = 0, toggles = 0;
            var allowCheck = new TaskCompletionSource();
            var allowToggle = new TaskCompletionSource();
            string initialStatus = initiallyPatched ? "已解锁" : "原版";
            bool restoring = initiallyPatched || explicitRestore;
            string result = restoring ? "已还原原版" : patchedAfterToggle ? "已写入补丁" : "有插件包未能写入";
            using var page = DownloadCenterForm.CreateClientUnlockPage(() =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                Interlocked.Increment(ref checks);
                allowCheck.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                return new(initiallyPatched, true, initialStatus);
            }, target =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                Assert.Equal(!restoring, target);
                Interlocked.Increment(ref toggles);
                allowToggle.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                return new(patchedAfterToggle, true, result);
            });
            using var host = new Form { ClientSize = new Size(1000, 650), ShowInTaskbar = false };
            host.Controls.Add(page);
            page.Hide();
            host.Show();
            Assert.Equal(0, Volatile.Read(ref checks));

            try
            {
                page.Show();
                var toggle = Assert.IsType<AntdUI.Switch>(Assert.Single(page.Controls.Find("ClientUnlockSwitch", true)));
                var restore = Assert.IsType<AntdUI.Button>(Assert.Single(page.Controls.Find("ClientUnlockRestore", true)));
                var status = Assert.IsType<AntdUI.Label>(Assert.Single(page.Controls.Find("ClientUnlockStatus", true)));
                PumpUntil(() => Volatile.Read(ref checks) == 1);
                Assert.False(toggle.Enabled);
                // While the check is blocked, navigation still runs and must not start a second check.
                page.Hide();
                page.Show();
                bool uiDispatched = false;
                host.BeginInvoke(() => uiDispatched = true);
                PumpUntil(() => uiDispatched);
                Assert.Equal(1, Volatile.Read(ref checks));
                allowCheck.SetResult();
                PumpUntil(() => toggle.Enabled);
                Assert.Equal(initiallyPatched, toggle.Checked);
                Assert.Equal(initialStatus, status.Text);
                Assert.Equal(0, Volatile.Read(ref toggles));

                void ClickAction()
                {
                    if (explicitRestore) restore.PerformClick();
                    else typeof(AntdUI.Switch).GetMethod("OnClick", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic)!.Invoke(toggle, [EventArgs.Empty]);
                }
                ClickAction();
                PumpUntil(() => Volatile.Read(ref toggles) == 1);
                Assert.False(toggle.Enabled);
                Assert.False(restore.Enabled);
                Assert.Equal(initiallyPatched, toggle.Checked);
                ClickAction();
                page.Hide();
                page.Show();
                allowToggle.SetResult();
                PumpUntil(() => toggle.Enabled);
                Assert.Equal(patchedAfterToggle, toggle.Checked);
                Assert.Equal(result, status.Text);
                Assert.Equal(1, Volatile.Read(ref checks));
                Assert.Equal(1, Volatile.Read(ref toggles));
            }
            finally
            {
                allowCheck.TrySetResult();
                allowToggle.TrySetResult();
            }
        });
}
