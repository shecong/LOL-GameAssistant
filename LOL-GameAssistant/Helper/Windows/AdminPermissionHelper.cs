using System.Diagnostics;
using System.Security.Principal;

namespace LOL_GameAssistant.Helper
{
    /// <summary>
    /// 管理员权限辅助类：检查当前是否以管理员身份运行，并支持自动提权重启。
    /// </summary>
    public class AdminPermissionHelper
    {
        /// <summary>
        /// 检查并确保应用程序以管理员权限运行
        /// </summary>
        /// <returns>如果已经是以管理员运行返回true，如果需要重启返回false</returns>
        public static bool EnsureAdminPermission()
        {
            if (IsRunningAsAdministrator())
            {
                return true;
            }

            RestartAsAdministrator();
            return false;
        }

        /// <summary>
        /// 检查当前是否以管理员身份运行
        /// </summary>
        public static bool IsRunningAsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        /// <summary>
        /// 使用管理员权限重新启动应用程序
        /// </summary>
        private static void RestartAsAdministrator()
        {
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    UseShellExecute = true,
                    WorkingDirectory = Environment.CurrentDirectory,
                    FileName = System.Windows.Forms.Application.ExecutablePath,
                    Verb = "runas"
                };

                Process.Start(startInfo);
                System.Windows.Forms.Application.Exit();
            }
            catch (Exception ex)
            {
                AntdUI.Modal.open(new AntdUI.Modal.Config("权限不足",
                    $"需要管理员权限运行此程序。错误: {ex.Message}", AntdUI.TType.Error)
                { CancelText = null });
            }
        }
    }
}