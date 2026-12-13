using LOL_GameAssistant.BaseViewForm;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

[Collection("Window theme")]
public sealed class ClientUnlockPageTests
{
    [Fact]
    public void PackageStatesDescribeTheOnDiskPatch()
    {
        Assert.Contains("补丁版", DownloadCenterForm.DescribePackageState("patched"));
        Assert.Equal("官方原版", DownloadCenterForm.DescribePackageState("original"));
        Assert.Contains("缺失", DownloadCenterForm.DescribePackageState("missing"));
        Assert.Contains("不匹配", DownloadCenterForm.DescribePackageState("other"));
    }

    /// <summary>
    /// 开关就是磁盘状态：开启写入补丁包，关闭写回官方原版。
    /// 检查/写入都在后台线程跑，进行中重复点击不排队。
    /// </summary>
    [Fact]
    public void ToggleWritesThePatchAndCloseRestoresTheOfficialPackage() =>
        MatchListScrollingTests.OnUiThread(() =>
        {
            int uiThread = Environment.CurrentManagedThreadId;
            int checks = 0, writes = 0, restores = 0;
            var allowCheck = new TaskCompletionSource();
            var allowWrite = new TaskCompletionSource();
            var allowRestore = new TaskCompletionSource();
            using var page = DownloadCenterForm.CreateClientUnlockPage(() =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                Interlocked.Increment(ref checks);
                allowCheck.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                return new(false, true, "初始状态");
            }, target =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                if (target)
                {
                    Interlocked.Increment(ref writes);
                    allowWrite.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                    return new(true, true, "补丁已写入，重启客户端后生效。");
                }
                Interlocked.Increment(ref restores);
                allowRestore.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                return new(false, true, "已写回官方原版，可以重新启动客户端。");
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
                var status = Assert.IsType<AntdUI.Label>(Assert.Single(page.Controls.Find("ClientUnlockStatus", true)));
                PumpUntil(() => Volatile.Read(ref checks) == 1);
                Assert.False(toggle.Enabled);
                // 检查进行中切页不排队第二次检查。
                page.Hide();
                page.Show();
                bool uiDispatched = false;
                host.BeginInvoke(() => uiDispatched = true);
                PumpUntil(() => uiDispatched);
                Assert.Equal(1, Volatile.Read(ref checks));
                allowCheck.SetResult();
                PumpUntil(() => toggle.Enabled);
                Assert.False(toggle.Checked);
                Assert.Equal("初始状态", status.Text);

                void ClickSwitch() => typeof(AntdUI.Switch).GetMethod("OnClick", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!.Invoke(toggle, [EventArgs.Empty]);

                ClickSwitch();
                PumpUntil(() => Volatile.Read(ref writes) == 1);
                Assert.False(toggle.Enabled);
                // 写入进行中重复点击、切页都不会再发一次操作。
                ClickSwitch();
                page.Hide();
                page.Show();
                allowWrite.SetResult();
                PumpUntil(() => toggle.Enabled);
                Assert.Equal(1, Volatile.Read(ref writes));
                Assert.Equal(1, Volatile.Read(ref checks));
                Assert.True(toggle.Checked);
                Assert.Equal("补丁已写入，重启客户端后生效。", status.Text);

                ClickSwitch();
                PumpUntil(() => Volatile.Read(ref restores) == 1);
                Assert.False(toggle.Enabled);
                allowRestore.SetResult();
                PumpUntil(() => toggle.Enabled);
                Assert.Equal(1, Volatile.Read(ref restores));
                Assert.False(toggle.Checked);
                Assert.Equal("已写回官方原版，可以重新启动客户端。", status.Text);
            }
            finally
            {
                allowCheck.TrySetResult();
                allowWrite.TrySetResult();
                allowRestore.TrySetResult();
            }
        });
}
