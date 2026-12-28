using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using EasyPresent.Core;

namespace EasyPresent;

public partial class App : Application
{
    // The welcome screen stays at least this long, so the animation is seen. A slower start only ever adds to it.
    private const int MinSplashMs = 1300;

    private Mutex _onlyCopy; // kept for as long as the app runs

    protected override void OnStartup(StartupEventArgs e)
    {
        // Two copies open at once would save over each other's songs: show the one that is already open instead.
        _onlyCopy = new Mutex(true, "EasyPresent.OnlyCopy", out bool first);
        if (!first)
        {
            ShowOtherCopy();
            Shutdown();
            return;
        }

        // Errors outside the window's own thread are written down too.
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Storage.Log("Unexpected: " + a.ExceptionObject);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, a) => { Storage.Log("Background: " + a.Exception); a.SetObserved(); };

        // The welcome screen is the first window created, so closing it must not end the app.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Bring the songs and settings across from the old "StageLight" folder (first run only),
        // then apply the saved look (Light / Dark / System) before the window is created.
        Storage.MigrateOldData();
        var saved = Storage.Load<AppSettings>("settings.json");
        ThemeManager.Apply(saved.Appearance);
        base.OnStartup(e);

        var clock = Stopwatch.StartNew();
        var splash = new SplashWindow();
        splash.Show();

        // Background priority: the welcome screen is drawn first, then the main window is built behind it.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            MainWindow main;
            try
            {
                main = new MainWindow();
            }
            catch (Exception ex)
            {
                Storage.Log("Start-up failed: " + ex);
                splash.Close();
                MessageBox.Show("EasyPresent could not start.\n\n" + ex.Message + "\n\nDetails were saved to errors.log in %AppData%\\EasyPresent.",
                    "EasyPresent", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            MainWindow = main;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            splash.SetStatus("Ready");

            int wait = (int)Math.Max(1, MinSplashMs - clock.ElapsedMilliseconds);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wait) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                main.Show();
                splash.Dismiss();
            };
            timer.Start();
        }));
    }

    private static void ShowOtherCopy()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            foreach (var other in Process.GetProcessesByName(me.ProcessName))
            {
                if (other.Id == me.Id || other.MainWindowHandle == IntPtr.Zero) continue;
                if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, 9); // 9 = restore
                SetForegroundWindow(other.MainWindowHandle);
                return;
            }
        }
        catch (Exception ex)
        {
            Storage.Log("Could not show the copy that is already open: " + ex.Message);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    // Any unexpected error is written to %AppData%\EasyPresent\errors.log and the app keeps running,
    // so a small bug never blanks the projector in the middle of a service.
    private void OnUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        Storage.Log(e.Exception.ToString());
        e.Handled = true;
    }
}
