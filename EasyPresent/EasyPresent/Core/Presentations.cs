using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EasyPresent.Core;

/// <summary>A PDF or PowerPoint file in the presentations library.</summary>
public sealed class PresentationFile : INotifyPropertyChanged
{
    public static readonly string[] Extensions = { ".pdf", ".pptx", ".ppt", ".ppsx", ".pps" };

    private int _pageCount;
    private ImageSource _thumbnail;

    public string Path { get; set; } = "";
    public string Name { get; set; } = "";

    public int PageCount
    {
        get => _pageCount;
        set
        {
            _pageCount = value;
            Raise(nameof(PageCount));
            Raise(nameof(Subtitle));
        }
    }

    [JsonIgnore] public bool Missing { get; set; }
    [JsonIgnore] public bool IsPdf => System.IO.Path.GetExtension(Path ?? "").Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public string KindLabel => IsPdf ? "PDF" : "PowerPoint";

    [JsonIgnore]
    public string Subtitle =>
        (Missing ? "file not found" : KindLabel) + (PageCount > 0 ? $"  ·  {PageCount} pages" : "");

    [JsonIgnore]
    public ImageSource Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; Raise(nameof(Thumbnail)); }
    }

    public event PropertyChangedEventHandler PropertyChanged;
    private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class PresentationLibrary
{
    public List<PresentationFile> Items { get; set; } = new();
}

/// <summary>One page of the open presentation, shown as a thumbnail.</summary>
public sealed class PageItem : INotifyPropertyChanged
{
    private ImageSource _thumbnail;
    private bool _isActive;

    public int Index { get; init; }
    public string Label => (Index + 1).ToString();

    public ImageSource Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; Raise(nameof(Thumbnail)); }
    }

    /// <summary>True for the page that is on screen right now.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            Raise(nameof(IsActive));
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;
    private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class PresentationException : Exception
{
    public PresentationException(string message) : base(message) { }
}

/// <summary>Anything that can draw the pages of a presentation as pictures.</summary>
public interface IPageSource
{
    int Count { get; }

    /// <summary>
    /// Draws one page scaled to fit inside the given box. The page keeps its own proportions,
    /// so nothing is stretched or squashed.
    /// </summary>
    Task<BitmapSource> RenderAsync(int index, int boxWidth, int boxHeight, CancellationToken ct);
}

/// <summary>PDF pages drawn by the PDF engine built into Windows 10 and 11 (the same one Microsoft Edge uses).</summary>
public sealed class PdfPageSource : IPageSource
{
    private readonly global::Windows.Data.Pdf.PdfDocument _doc;
    private readonly SemaphoreSlim _gate = new(1, 1); // one page is drawn at a time

    private PdfPageSource(global::Windows.Data.Pdf.PdfDocument doc) => _doc = doc;

    public int Count => (int)_doc.PageCount;

    public static async Task<PdfPageSource> OpenAsync(string path)
    {
        try
        {
            var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var doc = await global::Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            if (doc.PageCount == 0) throw new PresentationException("This PDF has no pages.");
            return new PdfPageSource(doc);
        }
        catch (PresentationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Storage.Log("PDF open failed: " + ex);
            throw new PresentationException("This PDF could not be opened. It may be damaged or protected with a password.");
        }
    }

    public async Task<BitmapSource> RenderAsync(int index, int boxWidth, int boxHeight, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var page = _doc.GetPage((uint)index);
            var size = page.Size;
            double scale = Math.Min(boxWidth / size.Width, boxHeight / size.Height);
            uint w = (uint)Math.Max(1, Math.Round(size.Width * scale));
            uint h = (uint)Math.Max(1, Math.Round(size.Height * scale));

            using var ras = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ras, new global::Windows.Data.Pdf.PdfPageRenderOptions
            {
                DestinationWidth = w,
                DestinationHeight = h,
                BackgroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255),
            });

            ras.Seek(0);
            var mem = new MemoryStream();
            using (var read = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(ras))
                await read.CopyToAsync(mem, ct);
            mem.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = mem;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Slides that were already exported as picture files (PowerPoint export).</summary>
public sealed class PngPageSource : IPageSource
{
    private readonly List<string> _files;

    public PngPageSource(List<string> files) => _files = files;

    public int Count => _files.Count;

    public Task<BitmapSource> RenderAsync(int index, int boxWidth, int boxHeight, CancellationToken ct) =>
        Task.Run<BitmapSource>(() =>
        {
            var uri = new Uri(_files[index]);
            var frame = BitmapFrame.Create(uri, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            double nw = frame.PixelWidth, nh = frame.PixelHeight;
            double scale = Math.Min(1.0, Math.Min(boxWidth / nw, boxHeight / nh)); // never enlarge

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = uri;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = (int)Math.Max(1, Math.Round(nw * scale));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }, ct);
}

/// <summary>
/// Opens PDF and PowerPoint files. PDFs are drawn by Windows itself.
/// PowerPoint files are first turned into pictures by Microsoft PowerPoint (exact look, fonts and layout),
/// or by LibreOffice if PowerPoint is not installed. The result is stored in a cache folder so the
/// next time the file opens instantly.
/// </summary>
public static class PresentationLoader
{
    private const int ExportWidth = 2560;

    public static async Task<IPageSource> OpenAsync(string path, Action<string> progress, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new PresentationException("That file could not be found. It may have been moved or deleted.");

        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".pdf") return await PdfPageSource.OpenAsync(path);

        // ----- PowerPoint -----
        string dir = CacheDir(path);
        Directory.CreateDirectory(dir);
        string marker = System.IO.Path.Combine(dir, "pages.txt");
        string pdf = System.IO.Path.Combine(dir, "converted.pdf");

        if (File.Exists(marker))
        {
            var cached = Directory.GetFiles(dir, "page-*.png").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            if (cached.Count > 0) return new PngPageSource(cached);
        }
        if (File.Exists(pdf)) return await PdfPageSource.OpenAsync(pdf);

        progress?.Invoke("Converting with Microsoft PowerPoint (only the first time)…");
        var exported = await RunSta(() => ExportWithPowerPoint(path, dir));
        if (exported != null && exported.Count > 0)
        {
            File.WriteAllText(marker, exported.Count.ToString());
            return new PngPageSource(exported);
        }

        ct.ThrowIfCancellationRequested();
        var soffice = FindLibreOffice();
        if (soffice != null)
        {
            progress?.Invoke("Converting with LibreOffice (only the first time)…");
            if (await ConvertWithLibreOffice(soffice, path, dir, pdf, ct))
                return await PdfPageSource.OpenAsync(pdf);
        }

        throw new PresentationException(
            "To show PowerPoint files, EasyPresent needs Microsoft PowerPoint or LibreOffice installed on this laptop. " +
            "Or save the presentation as a PDF from PowerPoint (File > Export > PDF) and add that instead.");
    }

    private static string CacheDir(string path)
    {
        var info = new FileInfo(path);
        var key = $"{path.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)));
        return Storage.PathOf(System.IO.Path.Combine("cache", hash));
    }

    // ------------------------------------------------------------------ Microsoft PowerPoint

    private static List<string> ExportWithPowerPoint(string path, string dir)
    {
        var type = Type.GetTypeFromProgID("PowerPoint.Application");
        if (type == null) return null; // PowerPoint is not installed

        dynamic app = null;
        dynamic pres = null;
        try
        {
            foreach (var old in Directory.GetFiles(dir, "page-*.png")) File.Delete(old);

            app = Activator.CreateInstance(type);
            int openBefore = 0;
            try { openBefore = (int)app.Presentations.Count; } catch { /* ignore */ }

            // read-only, no title window: the file is never changed
            pres = app.Presentations.Open(path, -1, 0, 0);

            double sw = Convert.ToDouble(pres.PageSetup.SlideWidth);
            double sh = Convert.ToDouble(pres.PageSetup.SlideHeight);
            int pw = ExportWidth;
            int ph = (int)Math.Round(ExportWidth * sh / sw);
            int count = (int)pres.Slides.Count;

            var files = new List<string>();
            for (int i = 1; i <= count; i++)
            {
                string file = System.IO.Path.Combine(dir, $"page-{i:000}.png");
                pres.Slides[i].Export(file, "PNG", pw, ph);
                files.Add(file);
            }

            pres.Close();
            pres = null;
            if (openBefore == 0)
            {
                try { app.Quit(); } catch { /* ignore */ }
            }
            return files;
        }
        catch (Exception ex)
        {
            Storage.Log("PowerPoint export failed: " + ex);
            try { pres?.Close(); } catch { /* ignore */ }
            return null;
        }
    }

    private static Task<T> RunSta<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex)
            {
                Storage.Log("Background job failed: " + ex.Message);
                tcs.SetResult(default);
            }
        })
        { IsBackground = true, Name = "PowerPointExport" };
        thread.SetApartmentState(ApartmentState.STA); // PowerPoint's COM interface requires this
        thread.Start();
        return tcs.Task;
    }

    // ------------------------------------------------------------------ LibreOffice

    private static string FindLibreOffice()
    {
        var roots = new[]
        {
            Environment.GetEnvironmentVariable("ProgramFiles"),
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
        };
        foreach (var r in roots.Where(r => !string.IsNullOrEmpty(r)))
        {
            var exe = System.IO.Path.Combine(r, "LibreOffice", "program", "soffice.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    private static async Task<bool> ConvertWithLibreOffice(string soffice, string path, string dir, string targetPdf, CancellationToken ct)
    {
        try
        {
            string profile = System.IO.Path.Combine(dir, "lo-profile"); // private profile: works even if LibreOffice is already open
            var psi = new ProcessStartInfo(soffice)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-env:UserInstallation=" + new Uri(profile + System.IO.Path.DirectorySeparatorChar).AbsoluteUri);
            psi.ArgumentList.Add("--headless");
            psi.ArgumentList.Add("--convert-to");
            psi.ArgumentList.Add("pdf");
            psi.ArgumentList.Add("--outdir");
            psi.ArgumentList.Add(dir);
            psi.ArgumentList.Add(path);

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            await proc.WaitForExitAsync(timeout.Token);

            string produced = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(path) + ".pdf");
            if (!File.Exists(produced)) return false;
            if (File.Exists(targetPdf)) File.Delete(targetPdf);
            File.Move(produced, targetPdf);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Storage.Log("LibreOffice conversion failed: " + ex.Message);
            return false;
        }
    }
}
