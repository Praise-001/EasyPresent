using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using EasyPresent.Core;

namespace EasyPresent;

/// <summary>PDF and PowerPoint presentations: every page as a thumbnail, Back / Next, shown full screen.</summary>
public partial class MainWindow
{
    private readonly ObservableCollection<PresentationFile> _presentations = new();
    private readonly ObservableCollection<PageItem> _pages = new();
    private readonly Dictionary<string, BitmapSource> _pageCache = new();
    private readonly Queue<string> _pageCacheOrder = new();

    private bool _presDirty;
    private CancellationTokenSource _presCts;

    // What the Presentations tab is showing (the grid of pages) ...
    private IPageSource _browseSource;
    private PresentationFile _browseFile;

    // ... and what is, or was last, on the projector.
    private IPageSource _liveSource;
    private PresentationFile _liveFile;
    private int _slideIndex = -1;
    private int _renderTicket;

    private void InitPresentations()
    {
        foreach (var p in Storage.Load<PresentationLibrary>("presentations.json").Items
                     .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Path)))
        {
            p.Missing = !File.Exists(p.Path);
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = System.IO.Path.GetFileNameWithoutExtension(p.Path);
            _presentations.Add(p);
        }
        PresList.ItemsSource = _presentations;
        PageList.ItemsSource = _pages;

        // If the projector's size changes, draw the page again at the new size so it stays sharp.
        _stage.StageSizeChanged += () =>
        {
            if (_stage.HasSlide && _liveSource != null) _ = ShowPageAsync(_liveFile, _liveSource, _slideIndex);
        };
        UpdatePresUi();
    }

    // =====================================================================
    // Adding files
    // =====================================================================
    private void AddPres_Click(object sender, RoutedEventArgs e)
    {
        var pattern = string.Join(";", PresentationFile.Extensions.Select(x => "*" + x));
        var dlg = new OpenFileDialog
        {
            Title = "Add PDF or PowerPoint files",
            Multiselect = true,
            Filter = $"PDF and PowerPoint|{pattern}|PDF|*.pdf|PowerPoint|*.pptx;*.ppt;*.ppsx;*.pps|All files|*.*",
        };
        if (dlg.ShowDialog(this) == true) AddPresentationFiles(dlg.FileNames);
    }

    private void Pres_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Pres_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddPresentationFiles(files);
    }

    private void AddPresentationFiles(IEnumerable<string> files)
    {
        PresentationFile firstNew = null;
        int skipped = 0;
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            if (!PresentationFile.Extensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())) { skipped++; continue; }

            var existing = _presentations.FirstOrDefault(p => string.Equals(p.Path, f, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { firstNew ??= existing; continue; }

            var item = new PresentationFile { Path = f, Name = System.IO.Path.GetFileNameWithoutExtension(f) };
            _presentations.Add(item);
            firstNew ??= item;
        }

        if (firstNew != null)
        {
            _presDirty = true;
            RestartSaveTimer();
            PresList.SelectedItem = firstNew; // opens it: every page appears in the grid
            PresList.ScrollIntoView(firstNew);
        }
        if (skipped > 0) PresStatus.Text = $"{skipped} file(s) were not PDF or PowerPoint and were skipped.";
    }

    private void RemovePres_Click(object sender, RoutedEventArgs e)
    {
        if (PresList.SelectedItem is not PresentationFile f) return;
        _presentations.Remove(f);
        _presDirty = true;
        RestartSaveTimer();
        if (ReferenceEquals(_browseFile, f))
        {
            _presCts?.Cancel();
            _pages.Clear();
            _browseFile = null;
            _browseSource = null;
            PresStatus.Text = "Removed from the list (the file itself was not deleted).";
        }
    }

    // =====================================================================
    // Opening a presentation: show all its pages
    // =====================================================================
    private async void PresList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresList.SelectedItem is PresentationFile f) await OpenPresentationAsync(f);
    }

    private async Task OpenPresentationAsync(PresentationFile f)
    {
        _presCts?.Cancel();
        var cts = _presCts = new CancellationTokenSource();
        var ct = cts.Token;

        _pages.Clear();
        _browseFile = null;
        _browseSource = null;
        UpdatePresUi();

        if (!File.Exists(f.Path))
        {
            f.Missing = true;
            PresStatus.Text = "That file could not be found. It may have been moved or deleted.";
            return;
        }
        f.Missing = false;
        PresStatus.Text = $"Opening {f.Name}…";

        IPageSource src;
        try
        {
            src = await PresentationLoader.OpenAsync(f.Path, msg => Dispatcher.Invoke(() =>
            {
                if (!ct.IsCancellationRequested) PresStatus.Text = msg;
            }), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (PresentationException ex)
        {
            if (!ct.IsCancellationRequested) PresStatus.Text = ex.Message;
            return;
        }
        catch (Exception ex)
        {
            Storage.Log("Open presentation failed: " + ex);
            if (!ct.IsCancellationRequested) PresStatus.Text = "Could not open this file: " + ex.Message;
            return;
        }
        if (ct.IsCancellationRequested) return;

        _browseFile = f;
        _browseSource = src;
        if (f.PageCount != src.Count)
        {
            f.PageCount = src.Count;
            _presDirty = true;
            RestartSaveTimer();
        }

        var items = new List<PageItem>();
        for (int i = 0; i < src.Count; i++) items.Add(new PageItem { Index = i });
        foreach (var it in items) _pages.Add(it);
        MarkLivePage();
        UpdatePresUi();
        PresStatus.Text = $"{src.Count} page(s). Click a page to put it on the screen. BACK and NEXT (or the arrow keys) move through the pages.";

        // Small pictures of every page, drawn one after another in the background.
        for (int i = 0; i < items.Count; i++)
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var thumb = await src.RenderAsync(i, 320, 240, ct);
                items[i].Thumbnail = thumb;
                if (i == 0) f.Thumbnail = thumb;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Storage.Log($"Thumbnail for page {i + 1} failed: {ex.Message}");
            }
        }
    }

    // =====================================================================
    // Showing pages on the screen
    // =====================================================================
    private void PageTile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item && item.DataContext is PageItem page && _browseSource != null)
            _ = ShowPageAsync(_browseFile, _browseSource, page.Index);
    }

    private async Task ShowPageAsync(PresentationFile file, IPageSource src, int index)
    {
        if (src == null || index < 0 || index >= src.Count) return;

        // Remember the target straight away so quick, repeated NEXT presses keep counting up.
        _liveFile = file;
        _liveSource = src;
        _slideIndex = index;
        int ticket = ++_renderTicket;

        // Draw the page to fit the screen exactly, with the page's own proportions.
        int w = Math.Max(640, (int)_stage.StageWidth);
        int h = Math.Max(360, (int)_stage.StageHeight);
        try
        {
            var image = await GetPageImageAsync(file, src, index, w, h);
            if (ticket != _renderTicket) return; // the operator already moved on
            _stage.ShowSlide(image);
            MarkLivePage();
            UpdatePresUi();
            Status($"On screen: {file.Name}, page {index + 1} of {src.Count}");
            _ = PrefetchAsync(file, src, index + 1, w, h);
        }
        catch (Exception ex)
        {
            Storage.Log("Show page failed: " + ex);
            if (ticket == _renderTicket) Status("Could not show that page: " + ex.Message);
        }
    }

    private async Task<BitmapSource> GetPageImageAsync(PresentationFile file, IPageSource src, int index, int w, int h)
    {
        string key = $"{file.Path}|{index}|{w}x{h}";
        if (_pageCache.TryGetValue(key, out var hit)) return hit;

        var image = await src.RenderAsync(index, w, h, CancellationToken.None);
        _pageCache[key] = image;
        _pageCacheOrder.Enqueue(key);
        while (_pageCacheOrder.Count > 6) _pageCache.Remove(_pageCacheOrder.Dequeue());
        return image;
    }

    /// <summary>Draws the next page in advance, so NEXT feels instant.</summary>
    private async Task PrefetchAsync(PresentationFile file, IPageSource src, int index, int w, int h)
    {
        if (index >= src.Count) return;
        try { await GetPageImageAsync(file, src, index, w, h); }
        catch { /* not important */ }
    }

    private void PresStep(int delta)
    {
        var src = _liveSource ?? _browseSource;
        var file = _liveSource != null ? _liveFile : _browseFile;
        if (src == null)
        {
            Status("Open a presentation first (Presentations tab).");
            return;
        }
        int index = _liveSource == null ? 0 : _slideIndex + delta;
        index = Math.Clamp(index, 0, src.Count - 1);
        _ = ShowPageAsync(file, src, index);
    }

    private void PresGoTo(bool last)
    {
        var src = _liveSource ?? _browseSource;
        var file = _liveSource != null ? _liveFile : _browseFile;
        if (src == null) return;
        _ = ShowPageAsync(file, src, last ? src.Count - 1 : 0);
    }

    private void PresBack_Click(object sender, RoutedEventArgs e) => PresStep(-1);
    private void PresNext_Click(object sender, RoutedEventArgs e) => PresStep(+1);

    private void PresClose_Click(object sender, RoutedEventArgs e) => CloseSlide();

    /// <summary>Takes the presentation page off the screen and goes back to lyrics and background.</summary>
    private void CloseSlide()
    {
        _renderTicket++; // cancels a page that is still being drawn
        _stage.ClearSlide();
        MarkLivePage();
        UpdatePresUi();
    }

    private void MarkLivePage()
    {
        bool same = _stage.HasSlide && _liveSource != null && ReferenceEquals(_liveSource, _browseSource);
        foreach (var p in _pages) p.IsActive = same && p.Index == _slideIndex;
    }

    private void UpdatePresUi()
    {
        bool onScreen = _stage.HasSlide && _liveSource != null && _liveFile != null;
        string text = onScreen
            ? $"Page {_slideIndex + 1} of {_liveSource.Count}  ·  {_liveFile.Name}"
            : "No slide on screen";
        PresPageText.Text = text;
        RPageText.Text = text;

        bool canStep = (_liveSource ?? _browseSource) != null;
        PresBackBtn.IsEnabled = PresNextBtn.IsEnabled = canStep;
        RBackBtn.IsEnabled = RNextBtn.IsEnabled = canStep;
        RCloseBtn.IsEnabled = onScreen;
    }
}
