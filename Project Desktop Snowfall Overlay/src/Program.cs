using System;
using System.Threading;
using System.Windows.Forms;
using DesktopSnowfallOverlay.Audio;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Interop;
using DesktopSnowfallOverlay.Overlay;
using DesktopSnowfallOverlay.UI;

namespace DesktopSnowfallOverlay
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\DesktopSnowfallOverlay_Mutex_v1";
        private const string ShowSettingsEventName = @"Local\DesktopSnowfallOverlay_ShowSettings_v1";

        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (var singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (var evt = EventWaitHandle.OpenExisting(ShowSettingsEventName))
                        {
                            evt.Set();
                        }
                    }
                    catch
                    {
                        // Existing instance may be starting up or exiting.
                    }
                    return;
                }

                InitializeDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Application.ThreadException += (s, e) =>
                    AppLogger.LogError("Unhandled UI thread exception.", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                    AppLogger.LogError("Unhandled domain exception.", e.ExceptionObject as Exception);

                bool startMinimized = Array.Exists(args, a =>
                    string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/minimized", StringComparison.OrdinalIgnoreCase));

                AppSettings settings = AppSettings.Load();
                string exePath = Application.ExecutablePath;

                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName))
                using (var overlayHost = new OverlayHost(settings))
                using (var musicPlayer = new BackgroundMusicPlayer(settings))
                using (var controller = new TrayAndSettingsController(settings, overlayHost, musicPlayer, exePath))
                using (var context = new ApplicationContext())
                {
                    overlayHost.Start();
                    musicPlayer.Start();

                    // Listen for secondary launch signal to show settings window
                    RegisteredWaitHandle waitHandle = ThreadPool.RegisterWaitForSingleObject(
                        showEvent,
                        (state, timedOut) =>
                        {
                            if (!timedOut)
                            {
                                try
                                {
                                    var syncCtrl = SynchronizationContext.Current;
                                    // Marshal via Form/Invoke if open, or create a tiny dispatcher
                                    BeginInvokeShowSettings(controller);
                                }
                                catch (Exception ex)
                                {
                                    AppLogger.LogError("Failed to marshal ShowSettings signal.", ex);
                                }
                            }
                        },
                        null,
                        -1,
                        false);

                    // Ensure we have a hidden control or show settings on first launch unless --minimized
                    if (!startMinimized)
                    {
                        controller.ShowSettings();
                    }

                    // Keep a hidden message-only Form handle for safe cross-thread UI marshaling
                    using (var uiMarshaller = new UiDispatcherForm(controller))
                    {
                        _dispatcher = uiMarshaller;
                        Application.Run(context);
                        _dispatcher = null;
                    }

                    waitHandle.Unregister(null);
                }
            }
        }

        private static UiDispatcherForm _dispatcher;

        private static void BeginInvokeShowSettings(TrayAndSettingsController controller)
        {
            var disp = _dispatcher;
            if (disp != null && disp.IsHandleCreated && !disp.IsDisposed)
            {
                disp.BeginInvoke(new Action(controller.ShowSettings));
            }
        }

        private static void InitializeDpiAwareness()
        {
            try
            {
                if (!Win32Native.SetProcessDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    Win32Native.SetProcessDPIAware();
                }
            }
            catch
            {
                try
                {
                    Win32Native.SetProcessDPIAware();
                }
                catch
                {
                    // Fallback gracefully on older OS configurations.
                }
            }
        }

        private sealed class UiDispatcherForm : Form
        {
            public UiDispatcherForm(TrayAndSettingsController controller)
            {
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                Opacity = 0;
                Size = new System.Drawing.Size(1, 1);
                Location = new System.Drawing.Point(-32000, -32000);
                var _ = Handle; // Force handle creation on UI thread without showing
            }
        }
    }
}
