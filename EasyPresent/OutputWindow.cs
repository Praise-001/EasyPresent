using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using EasyPresent.Core;
using EasyPresent.Rendering;

namespace EasyPresent;

/// <summary>
/// The projector window. Borderless, always on top, covers exactly one screen and never steals focus,
/// so keyboard shortcuts keep working on the laptop. If only one screen exists it opens as a normal
/// resizable preview window instead.
/// </summary>
public sealed class OutputWindow : Window
{
    private readonly StageView _view;
    private readonly MonitorInfo _monitor;
    private readonly bool _windowed;

    public OutputWindow(StageState stage, MonitorInfo monitor, bool windowed)
    {
        _monitor = monitor;
        _windowed = windowed;

        Title = "EasyPresent output";
        Background = Brushes.Black;
        ShowInTaskbar = windowed;
        ShowActivated = false;
        Focusable = false;
        UseLayoutRounding = false;

        if (windowed)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Width = 960;
            Height = 540 + 32;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            Cursor = Cursors.None;
            AllowsTransparency = false;
            // On a laptop with only one screen this covers everything: a double-click takes it away, like Esc.
            if (monitor.IsPrimary) MouseDoubleClick += (_, _) => Close();
        }

        _view = new StageView(stage);
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = _view };

        Loaded += (_, _) => Place();
        ContentRendered += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Place), System.Windows.Threading.DispatcherPriority.Background);
        Closed += (_, _) => _view.Detach();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_windowed) return;
        try
        {
            // The projector is not a "program": keep it out of Alt+Tab and the taskbar.
            Monitors.HideFromAltTab(new WindowInteropHelper(this).Handle);
        }
        catch (Exception ex)
        {
            Storage.Log("HideFromAltTab failed: " + ex.Message);
        }
    }

    private void Place()
    {
        if (_windowed) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) Monitors.CoverScreen(hwnd, _monitor, topmost: true);
        }
        catch (Exception ex)
        {
            Storage.Log("Placing output window failed: " + ex.Message);
        }
    }

    // The projector should never take keyboard focus away from the control window.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !_windowed) Close();
    }
}
