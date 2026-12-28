using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace EasyPresent.Core;

/// <summary>
/// Makes small preview pictures of videos using the same thumbnails Windows Explorer shows.
/// Done on one background thread, so the app never freezes while it works.
/// </summary>
public static class Thumbnails
{
    private static readonly BlockingCollection<MediaItem> Queue = new();
    private static readonly object Gate = new();
    private static Thread _worker;

    public static void Request(MediaItem item)
    {
        if (item == null || item.Thumbnail != null || string.IsNullOrWhiteSpace(item.Path)) return;
        lock (Gate)
        {
            if (_worker == null)
            {
                _worker = new Thread(Run) { IsBackground = true, Name = "Thumbnails" };
                _worker.SetApartmentState(ApartmentState.STA); // the Windows shell wants an STA thread
                _worker.Start();
            }
        }
        Queue.Add(item);
    }

    private static void Run()
    {
        var dispatcher = Application.Current?.Dispatcher;
        foreach (var item in Queue.GetConsumingEnumerable())
        {
            try
            {
                BitmapSource bmp = null;
                try { bmp = Load(item.Path); }
                catch (Exception) when (!item.IsImage) { /* Windows does not know this kind of video: try the converter below */ }
                if (bmp == null && !item.IsImage) bmp = FromConverter(item.Path);
                if (bmp != null && dispatcher != null)
                    dispatcher.BeginInvoke(new Action(() => item.Thumbnail = bmp));
            }
            catch (Exception ex)
            {
                Storage.Log("Thumbnail failed for " + item.Path + ": " + ex.Message);
            }
        }
    }

    private static BitmapSource FromConverter(string path)
    {
        var still = VideoConverter.StillFrom(path);
        if (still == null) return null;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(still);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource Load(string path)
    {
        // First ask for a real picture from the video; if Windows can't make one, no picture is shown.
        var hbmp = GetShellImage(path, 240, 135, SIIGBF.BiggerSizeOk | SIIGBF.ThumbnailOnly);
        if (hbmp == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // Thumbnails are opaque: drop the alpha channel so no part of the picture turns see-through.
            var opaque = new FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return opaque;
        }
        finally
        {
            DeleteObject(hbmp);
        }
    }

    private static IntPtr GetShellImage(string path, int w, int h, SIIGBF flags)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
        try
        {
            int hr = factory.GetImage(new SIZE { cx = w, cy = h }, flags, out var hbmp);
            return hr == 0 ? hbmp : IntPtr.Zero;
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    [Flags]
    private enum SIIGBF
    {
        BiggerSizeOk = 0x1,
        ThumbnailOnly = 0x8,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage([In, MarshalAs(UnmanagedType.Struct)] SIZE size, [In] SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr pbc, ref Guid riid, out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
