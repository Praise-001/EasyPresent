using System.Runtime.InteropServices;

namespace EasyPresent.Core;

/// <summary>A physical screen, in real pixels.</summary>
public sealed class MonitorInfo
{
    public string Device { get; init; } = "";
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsPrimary { get; init; }
    public int Number { get; init; }

    public override string ToString() =>
        $"Screen {Number}  ·  {Width}×{Height}{(IsPrimary ? "  ·  this laptop" : "")}";
}

/// <summary>Lists screens with plain Win32 calls (no WinForms dependency).</summary>
public static class Monitors
{
    public static List<MonitorInfo> GetAll()
    {
        var raw = new List<MonitorInfo>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMon, ref mi))
                {
                    raw.Add(new MonitorInfo
                    {
                        Device = mi.szDevice ?? "",
                        X = mi.rcMonitor.Left,
                        Y = mi.rcMonitor.Top,
                        Width = mi.rcMonitor.Right - mi.rcMonitor.Left,
                        Height = mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                        IsPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    });
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Storage.Log("Monitor enumeration failed: " + ex.Message);
        }

        // Primary first, then left-to-right.
        return raw.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.X).ThenBy(m => m.Y)
                  .Select((m, i) => new MonitorInfo
                  {
                      Device = m.Device, X = m.X, Y = m.Y, Width = m.Width, Height = m.Height,
                      IsPrimary = m.IsPrimary, Number = i + 1,
                  }).ToList();
    }

    /// <summary>Moves a window to exactly cover a screen (physical pixels, DPI-proof).</summary>
    public static void CoverScreen(IntPtr hwnd, MonitorInfo m, bool topmost)
    {
        SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_TOP, m.X, m.Y, m.Width, m.Height,
            SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>Keeps a window out of Alt+Tab and stops it from taking focus (used for the projector window).</summary>
    public static void HideFromAltTab(IntPtr hwnd)
    {
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    private static bool _awake;

    /// <summary>While something is showing, neither the screen nor the laptop goes to sleep. Always call it from the window's own thread.</summary>
    public static void KeepAwake(bool on)
    {
        if (_awake == on) return;
        _awake = on;
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
    }

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
