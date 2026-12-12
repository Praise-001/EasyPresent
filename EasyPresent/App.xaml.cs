using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using EasyPresent.Core;

namespace EasyPresent;

public partial class App : Application
{
    // The welcome screen stays at least this long, so the animation is seen. A slower start only ever adds to it.
    private const int MinSplashMs = 1300;

    protected override void OnStartup(StartupEventArgs e)
    {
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

    // Any unexpected error is written to %AppData%\EasyPresent\errors.log and the app keeps running,
    // so a small bug never blanks the projector in the middle of a service.
    private void OnUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        Storage.Log(e.Exception.ToString());
        e.Handled = true;
    }
}
