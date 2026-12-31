using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.GameData;
using LOL_GameAssistant.Infrastructure.Skins;

namespace LOL_GameAssistant
{
    /// <summary>程序入口：配置应用启动环境与生命周期。</summary>
    internal static class Program
    {
        public static GameMain GameMain { get; private set; } = null!;

        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        private static void Main(string[] args)
        {
            // OCR 进程必须在提权和单实例检查前分流，否则会要求正在运行的助手退出。
            if (GameOcrWorker.TryRunWorker(args, out int workerExitCode))
            {
                Environment.ExitCode = workerExitCode;
                return;
            }
            try { RunAssistant(); }
            finally { GameOcrClient.Shutdown(); }
        }

        private static void RunAssistant()
        {
            // Complete elevation before acquiring the instance lock or creating any windows.
            using (new StartupDiagnostics("权限检查"))
                if (!AdminPermissionHelper.EnsureAdminPermission()) return;
            if (Bootstrap.RuntimeCopyBootstrap.RelaunchIfNeeded()) return;
            using var processStartup = new StartupDiagnostics("主窗口就绪前");
            TaskbarApplicationIdentity.InitializeProcess();
            ApplicationConfiguration.Initialize();
            if (!UpdateInstaller.TryBeginStartup(out var confirmation, out string startupError))
            {
                // 更新器已有进度和错误提示。此时弹出阻塞窗口会占用主程序，妨碍替换和回滚。
                if (Infrastructure.ApplicationInfo.UpdateRecovery.IsLocked(RuntimeIdentity.InstallRoot)) return;
                AntdUI.Modal.open(new AntdUI.Modal.Config("更新恢复",
                    startupError, AntdUI.TType.Warn)
                { CancelText = null });
                return;
            }
            using var startupConfirmation = confirmation;

            int replaceRequested = 0;
            using var singleInstance = SingleInstanceCoordinator.StartOrReplace(() =>
            {
                Interlocked.Exchange(ref replaceRequested, 1);
                if (GameMain is { IsHandleCreated: true, IsDisposed: false } main)
                {
                    try { main.BeginInvoke(new Action(System.Windows.Forms.Application.Exit)); }
                    catch (InvalidOperationException) { }
                }
            }, requestReplacement: confirmation == null && !Environment.GetCommandLineArgs().Contains("--update-rollback"));
            if (singleInstance == null)
            {
                // 更新器只等待本次启动的进程，禁止在此期间替换其他安装的实例。
                if (confirmation != null) return;
                AntdUI.Modal.open(new AntdUI.Modal.Config(RuntimeIdentity.DisplayName,
                    "前一个实例未能在 15 秒内退出，请手动关闭后重试。", AntdUI.TType.Warn)
                { CancelText = null });
                return;
            }
            if (Volatile.Read(ref replaceRequested) != 0) return;

            // 设置全局异常处理
            System.Windows.Forms.Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            System.Windows.Forms.Application.ThreadException += Application_ThreadException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

            // Apply the saved palette before any page or native handle is created.
            // Otherwise dark-mode startup first paints the default light surfaces.
            Domain.Settings.AssistantSettings startupSettings;
            using (new StartupDiagnostics("服务与设置"))
                startupSettings = Bootstrap.AppCompositionRoot.ApplicationSettingsStore.Load();
            RuntimeDiagnostics.SetEnabled(startupSettings.RuntimeDiagnosticsEnabled);
            NetworkTrafficService.Shared.SetMonitoringEnabled(startupSettings.TrafficMonitoringEnabled);
            RuntimeDiagnostics.Report("启动环境", "运行中", $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} | 进程 {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}");
            RuntimeDiagnostics.ReportStartup();
            UiTheme.SetMode(startupSettings.ThemeMode);
            AntdUI.Config.Animation = startupSettings.AntdUiAnimationsEnabled;
            AntdUI.Config.IsDark = UiTheme.Palette.IsDark;
            UiLanguage.SetMode(startupSettings.LanguageMode);
            Bootstrap.AppCompositionRoot.SkinIntentAutoApply.Start();
            using (new StartupDiagnostics("创建主窗口")) GameMain = new GameMain();
            using var ownershipBadges = Bootstrap.AppCompositionRoot.StartSkinOwnershipBadges(GameMain);
            // A replacement request may arrive while the main window is being created.
            GameMain.Shown += (_, _) =>
            {
                if (Volatile.Read(ref replaceRequested) != 0)
                {
                    System.Windows.Forms.Application.Exit();
                    return;
                }
                // Shown 后再经过一次消息循环，确认主窗口初始化和绘制已经完成。
                GameMain.BeginInvoke(new Action(() =>
                {
                    processStartup.Dispose();
                    if (Volatile.Read(ref replaceRequested) == 0 && !GameMain.IsDisposed)
                        startupConfirmation?.Set();
                }));
                GameMain.ScheduleStartupMaintenance();
            };
            if (Volatile.Read(ref replaceRequested) != 0)
            {
                GameMain.Dispose();
                Bootstrap.AppCompositionRoot.GameOverlay.Dispose();
                return;
            }
            UiLanguage.Start();

            Bootstrap.AppCompositionRoot.RankBorderLoading.Start();
            try { System.Windows.Forms.Application.Run(GameMain); }
            finally { Bootstrap.AppCompositionRoot.GameOverlay.Dispose(); RuntimeDiagnostics.FlushOnExit(); }
        }

        // UI线程异常处理
        private static void Application_ThreadException(object sender, ThreadExceptionEventArgs e)
        {
            HandleException(e.Exception);
        }

        // 非UI线程异常处理
        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                HandleException(ex);
            }
        }

        /// <summary>记录未处理异常，并提供用户可见的错误提示。</summary>
        private static void HandleException(Exception ex)
        {
            try
            {
                RuntimeDiagnostics.Report("应用", "未处理异常", ex.Message);
                // 用相对路径时，开机自启（注册表 Run 项没有工作目录，CWD 是 System32）
                // 会写失败；而这里本身就在异常处理路径上，再抛一次会直接把进程带崩。
                RuntimeDiagnostics.WriteException(ex);
            }
            catch
            {
                // 日志写不进去也不能影响后续处理
            }

            try
            {
                GameMain?.infoMsg.AddMsg($"{ex.Message}");
            }
            catch
            {
                // 日志窗口不可用时忽略
            }

            // 显示友好错误信息
            try
            {
                if (GameMain is { IsDisposed: false } main)
                    LOL_GameAssistant.Helper.UiMessage.error(main, $"程序发生错误: {ex.Message}\n请查看日志文件获取详细信息。");
            }
            catch
            {
                // 提示失败（例如窗口句柄已耗尽）时忽略，避免异常处理器自身再抛
            }
            // 可以选择是否退出应用
            // Application.Exit();
        }
    }
}
