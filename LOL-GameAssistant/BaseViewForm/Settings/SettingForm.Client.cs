using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Helper;
using Microsoft.Win32;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        /// <summary>创建客户端启动及相关功能设置区域。</summary>
        private Control CreateClientSegment()
        {
            var panel = CreateSegmentPanel();
            var layout = CreateSegmentLayout();
            panel.Controls.Add(layout);

            var browse = new AntdUI.Button { Text = "选择安装文件夹", AutoSize = true, Dock = DockStyle.Right };
            browse.Click += (_, _) => BrowseClientExecutable();
            var pathPanel = InputWithAction(_clientPath, browse);

            _launchClientButton.Click += async (_, _) => await StartLeagueClientFromSettingsAsync();

            AddSegmentRow(layout, 0, "安装文件夹：", pathPanel,
                "留空时，打开助手会自动检测并保存 LOL 安装目录。未找到或需要切换安装时，可手动选择文件夹。");
            AddSegmentRow(layout, 1, "自动启动：", _autoLaunchClient,
                "开启后，每次启动助手时尝试启动 LOL 客户端；国服可能需要先在 Riot/WeGame 启动器登录。只在助手启动时执行一次，保存设置不会重复拉起客户端。");
            AddSegmentRow(layout, 2, "操作：", _launchClientButton,
                "按上面的安装目录立即启动客户端，并等待 LCU 连接；成功后会把实际路径写回上面的输入框。");
            AddSegmentRow(layout, 3, "状态：", _clientStatus,
                "上一次启动与连接的结果。");
            AddSegmentRow(layout, 4, "TCLS 账号：", CreateTclsAccountRow());
            AddSegmentRow(layout, 5, "自动登录：", _tclsAutoLogin);
            AddSectionHeader(layout, 6, "应用启动与本地数据");
            AddSegmentRow(layout, 7, "开机自启：", swi_startup);
            AddSegmentRow(layout, 8, "本地缓存：", label_cache_status);
            layout.ResumeLayout(true);
            return panel;
        }

        internal void SyncDetectedClientDirectory(string original, string directory)
        {
            // 输入框离开焦点才保存，异步探测不能覆盖正在编辑的路径。
            if (_clientPath.ContainsFocus || _clientPath.Text != original.Trim()) return;
            _config.GameClientPath = directory;
            _clientPath.Text = directory;
        }

        /// <summary>打开文件选择器，选取客户端启动程序。</summary>
        private void BrowseClientExecutable()
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "选择 LOL 安装文件夹（程序会自动查找国服 TCLS 或 LeagueClient）",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _clientPath.Text = dialog.SelectedPath;
                PersistValue(s => s.GameClientPath = _gameClientLauncher.NormalizeConfiguredDirectory(_clientPath.Text));
            }
        }

        /// <summary>根据设置中的路径启动客户端并展示启动结果。</summary>
        private async Task StartLeagueClientFromSettingsAsync()
        {
            GameClientLaunchResult result;
            _launchClientButton.Enabled = false;
            _clientStatus.ForeColor = Color.DimGray;
            _clientStatus.Text = "正在查找安装目录并启动客户端，请稍候…";
            var progress = new Progress<DiagnosticEntry>(entry =>
            {
                if (IsDisposed || _lifetime.Token.IsCancellationRequested || _launchClientButton.Enabled) return;
                _clientStatus.Text = entry.Detail;
            });
            void OnLaunchProgress(DiagnosticEntry entry)
            {
                if (entry.Component == "TCLS 自动登录")
                    ((IProgress<DiagnosticEntry>)progress).Report(entry);
            }
            RuntimeDiagnostics.Reported += OnLaunchProgress;
            try
            {
                result = await _gameClientLauncher.StartAndVerifyAsync(_clientPath.Text.Trim(), _lifetime.Token);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) _clientStatus.Text = "已取消客户端启动或 TCLS 自动登录。";
                return;
            }
            catch (Exception ex)
            {
                result = new GameClientLaunchResult(false, $"启动验证失败：{ex.Message}");
            }
            finally
            {
                RuntimeDiagnostics.Reported -= OnLaunchProgress;
                if (!IsDisposed) _launchClientButton.Enabled = true;
            }
            if (IsDisposed) return;
            SetClientStatus(result);
            if (result.Started && !string.IsNullOrWhiteSpace(result.ExecutablePath))
            {
                _clientPath.Text = _gameClientLauncher.NormalizeConfiguredDirectory(result.ExecutablePath);
                _config = _settingsStore.Update(settings => settings.GameClientPath = _clientPath.Text);
            }

            if (result.IsReady) LOL_GameAssistant.Helper.UiMessage.success(Program.GameMain, result.Message);
            else if (result.Started) LOL_GameAssistant.Helper.UiMessage.info(Program.GameMain, result.Message);
            else LOL_GameAssistant.Helper.UiMessage.error(Program.GameMain, result.Message);
        }

        /// <summary>更新客户端启动或连接的状态提示。</summary>
        private void SetClientStatus(GameClientLaunchResult result)
        {
            _clientStatus.ForeColor = result.IsReady ? Color.ForestGreen
                : result.Started ? Color.DarkGoldenrod
                : Color.Firebrick;
            _clientStatus.Text = result.Message;
        }

        /// <summary>
        /// 设置/取消开机自启（写入 HKCU Run 注册表）。
        /// </summary>
        internal static void ApplyStartupSetting(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true)
                    ?? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (key == null) return;

                if (enabled)
                    key.SetValue("LOLGameAssistant", $"\"{System.Windows.Forms.Application.ExecutablePath}\"");
                else
                    key.DeleteValue("LOLGameAssistant", false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"设置开机自启失败: {ex.Message}");
            }
        }
    }
}
