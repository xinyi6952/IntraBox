using System;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using IntraBox.Core;
using Microsoft.Win32;
using IntraBox.Modules.ClipboardHistory;
using IntraBox.Modules.EyeCare;
using IntraBox.Modules.Screenshot;
using IntraBox.Modules.ScreenRuler;

namespace IntraBox
{
    /// <summary>
    /// 应用入口：单实例（Mutex）、初始化配置/托盘、创建主窗口、全局异常兜底。
    /// 再次启动时通知已有实例显示主窗口，本实例直接退出，避免同时开两个进程。
    /// </summary>
    public partial class App : Application
    {
        private const string MutexName = "IntraBox_SingleInstance_Mutex";
        private const string ShowSignalName = "IntraBox_ShowWindow_Event";

        private Mutex _mutex;
        private bool _ownsMutex;
        private EventWaitHandle _showSignal;
        private TrayIconManager _tray;

        /// <summary>托盘气泡通知（文件快速拷贝完成等）。UI 线程调用。</summary>
        public static void ShowTrayBalloon(string title, string text, System.Windows.Forms.ToolTipIcon icon)
        {
            var app = Current as App;
            if (app == null || app._tray == null) return;
            app._tray.ShowBalloon(title, text, icon);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // 单实例检查：必须在 base.OnStartup 之前，避免二次实例做多余初始化
            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            _ownsMutex = createdNew;

            if (!createdNew)
            {
                // 已有实例在运行。管理员二次启动不会提升旧进程权限，不能只唤醒托盘里的非管理员实例。
                if (ProcessIsAdmin())
                {
                    MessageBox.Show(
                        "IntraBox 已经在托盘运行。再次以管理员打开，并不会让已有进程获得管理员权限，Hosts 仍然可能保存失败。\n\n请先右键托盘图标选择退出，再以管理员身份打开 IntraBox。",
                        "IntraBox",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    try
                    {
                        using (var ev = EventWaitHandle.OpenExisting(ShowSignalName))
                            ev.Set();
                    }
                    catch { /* 已有实例可能尚未就绪，忽略 */ }
                }
                Shutdown();
                return;
            }

            base.OnStartup(e);

            // HTTPS：Win10/11 开 TLS 1.2+1.3，Win7 只开到 1.2。WebBrowser：按本机 IE 写文档模式。
            WinCompatHelper.EnableModernTls();
            EnableWebBrowserEmulation();

            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);

            // 全局异常兜底
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            // 加载配置、初始化托盘、创建主窗口（仍用自研托盘，不用 hc:NotifyIcon）
            DataPaths.Initialize();
            ConfigManager.Instance.Load();
            HistoryManager.LoadFromDisk();
            // 一次性迁移旧 key（generator → idgenerator），保证老用户显隐/上次工具/历史不丢
            ConfigManager.Instance.MigrateGeneratorKey();
            ConfigManager.Instance.EnsureNewToolsVisible();
            HistoryManager.MigrateGeneratorKey();
            ThemeManager.Apply(ConfigManager.Instance.Settings.Theme);
            ConfigManager.Instance.EnsureMemorySettings();
            WindowCaption.Hook();
            _tray = new TrayIconManager();
            _tray.Initialize();

            var window = new MainWindow();
            MainWindow = window;
            _tray.ConfirmExit = () => window.PrepareExit();
            WindowRestore.ShowAndRestore(window);
            HotkeyService.Install(window);
            if (HotkeyService.Instance != null)
            {
                HotkeyService.Instance.CaptureRequested += (s, ev) => CaptureOverlayWindow.ShowNew();
                HotkeyService.Instance.RulerRequested += (s, ev) => ScreenRulerOverlayWindow.ShowNew();
                HotkeyService.Instance.LauncherRequested += (s, ev) =>
                    IntraBox.Modules.Launcher.LauncherOverlayWindow.Toggle();
            }
            TryShowWelcome(window);
            window.RestoreLastModule();
            ClipboardMonitor.Start();
            IntraBox.Modules.Todo.TodoReminderService.Start();
            IntraBox.Core.JobFlowScheduler.Start();
            EyeCareService.DeferRestPopup = () => IntraBox.Modules.Todo.TodoReminderService.IsPromptOpen;
            EyeCareService.RestDue += OnEyeCareRestDue;
            EyeCareService.RestDismiss += OnEyeCareRestDismiss;
            EyeCareService.StartFromSettings();
            AppLog.Info("IntraBox 启动 " + AppVersion.Display);

            StartShowWindowListener();
        }

        private static void TryShowWelcome(Window window)
        {
            var s = ConfigManager.Instance.Settings;
            if (!s.FirstRun) return;
            var w = new WelcomeWindow();
            w.Owner = window;
            w.ShowDialog();
            s.FirstRun = false;
            ConfigManager.Instance.Save();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // 仅首个实例拥有完整状态，才做保存与释放；二次实例只释放自身句柄
            if (_ownsMutex)
            {
                AppLog.Info("IntraBox 退出");
                ClipboardMonitor.Stop();
                KeepAwakeService.SetEnabled(false);
                EyeCareService.RestDue -= OnEyeCareRestDue;
                EyeCareService.RestDismiss -= OnEyeCareRestDismiss;
                EyeCareService.DeferRestPopup = null;
                CloseEyeCareRest();
                EyeCareService.RestoreForExit();
                HistoryManager.Flush();
                IntraBox.Modules.FileOrganize.FileOrganizeStore.Flush();
                IntraBox.Modules.Todo.TodoStore.Flush();
                IntraBox.Modules.Notes.NoteStore.Flush();
                IntraBox.Modules.Vault.VaultStore.Flush();
                IntraBox.Modules.Launcher.LauncherStore.Flush();
                IntraBox.Modules.Todo.TodoReminderService.Stop();
                IntraBox.Core.JobFlowScheduler.Stop();
                MemoryIdleGuard.Stop();
                ConfigManager.Instance.Save();
                HotkeyService.Uninstall();
                if (_tray != null) { _tray.Dispose(); _tray = null; }
                if (_showSignal != null) { _showSignal.Dispose(); _showSignal = null; }
            }

            if (_mutex != null)
            {
                if (_ownsMutex) _mutex.ReleaseMutex();
                _mutex.Dispose();
                _mutex = null;
            }

            base.OnExit(e);
        }

        /// <summary>显示并激活主窗口（二次启动通知已有实例）。</summary>
        private void ShowMainWindow()
        {
            WindowRestore.ShowAndRestore(MainWindow);
        }

        /// <summary>后台线程等待「显示窗口」信号，收到后切回 UI 线程。</summary>
        private void StartShowWindowListener()
        {
            var t = new Thread(() =>
            {
                while (_showSignal != null)
                {
                    try
                    {
                        if (_showSignal.WaitOne())
                            Dispatcher.Invoke((Action)ShowMainWindow);
                    }
                    catch { break; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private static bool ProcessIsAdmin()
        {
            try
            {
                return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogException(e.Exception);
            var msg = e.Exception.Message;
            if (e.Exception.InnerException != null)
                msg += "\n\n内部错误：" + e.Exception.InnerException.Message;
            MessageBox.Show(
                "发生未处理的异常：\n" + msg,
                "IntraBox",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }

        private static void OnEyeCareRestDue(object sender, EventArgs e)
        {
            EyeCareRestWindow.ShowOnce(false);
        }

        private static void OnEyeCareRestDismiss(object sender, EventArgs e)
        {
            EyeCareRestWindow.CloseIfOpen();
        }

        private static void CloseEyeCareRest()
        {
            EyeCareRestWindow.CloseIfOpen();
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            EyeCareService.RestoreForExit();
            LogException(e.ExceptionObject as Exception);
        }

        /// <summary>将异常链（含内部异常与堆栈）写入数据根 error.log，便于定位。</summary>
        private static void LogException(Exception ex)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====");
            var e = ex;
            while (e != null)
            {
                sb.AppendLine("[" + e.GetType().FullName + "] " + e.Message);
                sb.AppendLine(e.StackTrace);
                sb.AppendLine("---");
                e = e.InnerException;
            }
            LogFileHelper.Append(DataPaths.ErrorLog, sb.ToString());
            AppLog.Exception(ex);
        }

        /// <summary>
        /// WPF WebBrowser 默认按 IE7 渲染。按本机已装 IE 写入 FEATURE_BROWSER_EMULATION。
        /// Win7 只有 IE8/9/10 时不要写 11001。必须在创建任何 WebBrowser 之前调用。
        /// </summary>
        private static void EnableWebBrowserEmulation()
        {
            try
            {
                string exe = AppDomain.CurrentDomain.FriendlyName;
                if (string.IsNullOrEmpty(exe)) return;
                using (var key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION"))
                {
                    if (key == null) return;
                    key.SetValue(exe, WinCompatHelper.ReadBrowserEmulationDword(), RegistryValueKind.DWord);
                }
            }
            catch { /* 写注册表失败时仍可预览，只是表格样式可能较差 */ }
        }
    }
}
