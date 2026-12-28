using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using EasyPresent.Core;
using EasyPresent.Rendering;

namespace EasyPresent;

// Bible tab: pick a book, chapter and verses and put them on the screen.
public partial class MainWindow
{
    private enum SlideSource { Song, Bible }

    private SlideSource _slideSource = SlideSource.Song;
    private string _passageTitle = "";

    private List<BibleSource> _bibleSources = new();
    private BibleVersion _bible;
    private bool _bibleBusy;
    private readonly ObservableCollection<VerseRow> _verseRows = new();

    // The last few Bibles stay in memory so switching version is instant.
    private readonly Dictionary<string, BibleVersion> _bibleCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _bibleCacheOrder = new();

    // Where the passage in the Slides list comes from (used to show the same verse in another version).
    private int _passageCanon;
    private int _passageChapter = 1;
    private bool _passageWhole;
    private List<VerseRow> _passageRows;
    private BibleBook _passageBook;
    private BibleVersion _passageVersion;
    private DispatcherTimer _rebuildTimer;
    private readonly System.Collections.ObjectModel.ObservableCollection<BibleHistoryEntry> _bibleHistory = new();
    private const int MaxBibleHistory = 40;

    private BibleBook CurrentBook => _bible != null && BibleBookList.SelectedIndex >= 0 && BibleBookList.SelectedIndex < _bible.Books.Count
        ? _bible.Books[BibleBookList.SelectedIndex] : null;

    private int CurrentChapter => BibleChapterList.SelectedItem is int c ? c : 1;

    private void InitBible()
    {
        _bibleSources = BibleLibrary.Discover();
        var shown = ShownBibles();
        BibleVersionList.ItemsSource = shown;
        BibleVerseList.ItemsSource = _verseRows;

        // Smaller, tighter rows than the standard list items.
        var versionRow = CompactItemStyle(4);
        versionRow.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(BibleSource.FullName))));
        BibleVersionList.ItemContainerStyle = versionRow;
        BibleBookList.ItemContainerStyle = CompactItemStyle(3);
        BibleVerseList.ItemContainerStyle = CompactItemStyle(4);

        // The list of scriptures already put on the screen (kept between sessions).
        foreach (var h in _settings.BibleHistory ?? new List<BibleHistoryEntry>())
            if (h != null && !string.IsNullOrWhiteSpace(h.BookName) && !string.IsNullOrWhiteSpace(h.Range)) _bibleHistory.Add(h);
        BibleHistoryList.ItemsSource = _bibleHistory;
        BibleHistoryList.ItemContainerStyle = CompactItemStyle(3);
        _bibleHistory.CollectionChanged += (_, _) => BibleHistoryEmpty.Visibility = _bibleHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BibleHistoryEmpty.Visibility = _bibleHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        InitBibleSearch();

        _rebuildTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _rebuildTimer.Tick += (_, _) => { _rebuildTimer.Stop(); RebuildPassage(); };

        BibleCountBox.ItemsSource = new[] { 1, 2, 3, 4, 5, 6 };
        BibleCountBox.SelectedItem = Math.Clamp(_settings.BibleVersesPerSlide, 1, 6);
        BibleRefChk.IsChecked = _settings.BibleShowReference;
        BibleVersionChk.IsChecked = _settings.BibleShowVersion;
        BibleNumbersChk.IsChecked = _settings.BibleShowNumbers;

        _bibleBusy = true;
        var pick = shown.FirstOrDefault(b => string.Equals(b.Abbr, _settings.BibleAbbr, StringComparison.OrdinalIgnoreCase))
                   ?? shown.FirstOrDefault(b => b.Abbr == "KJV")
                   ?? shown.FirstOrDefault();
        BibleVersionList.SelectedItem = pick;
        _bibleBusy = false;

        // The Bible text (a few MB) is only read the first time the tab is opened, so the app starts fast.
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, MainTabs)) return;
            if (BibleTab.IsSelected) EnsureBibleLoaded();
        };
    }

    // ------------------------------------------------------------------ which versions are listed

    private bool IsShown(BibleSource b) => !(_settings.HiddenBibles ??= new List<string>()).Contains(b.Abbr, StringComparer.OrdinalIgnoreCase);

    private List<BibleSource> ShownBibles()
    {
        var shown = _bibleSources.Where(IsShown).ToList();
        return shown.Count > 0 ? shown : _bibleSources;
    }

    /// <summary>The Choose button under the version list: a tick for every version.</summary>
    private void BibleChoose_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Top, MaxHeight = 520 };
        var ticks = new List<(BibleSource Source, MenuItem Item)>();
        foreach (var source in _bibleSources)
        {
            var b = source;
            var item = new MenuItem
            {
                Header = new TextBlock { Text = b.FullName == b.Abbr ? b.Abbr : $"{b.Abbr}  ·  {b.FullName}" },
                IsCheckable = true,
                StaysOpenOnClick = true,
                IsChecked = IsShown(b),
            };
            item.Click += (_, _) =>
            {
                if (!item.IsChecked && ticks.Count(t => t.Item.IsChecked) == 0)
                {
                    item.IsChecked = true; // at least one has to stay
                    return;
                }
                _settings.HiddenBibles.RemoveAll(a => string.Equals(a, b.Abbr, StringComparison.OrdinalIgnoreCase));
                if (!item.IsChecked) _settings.HiddenBibles.Add(b.Abbr);
                RefreshBibleList();
            };
            ticks.Add((b, item));
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "Show all" };
        all.Click += (_, _) =>
        {
            _settings.HiddenBibles.Clear();
            RefreshBibleList();
        };
        menu.Items.Add(all);
        menu.IsOpen = true;
    }

    /// <summary>Lists the chosen versions again. When the open one was taken off, the first of the others opens at the same place.</summary>
    private void RefreshBibleList()
    {
        MarkSettingsDirty();
        var open = BibleVersionList.SelectedItem as BibleSource;
        var shown = ShownBibles();
        _bibleBusy = true;
        BibleVersionList.ItemsSource = shown;
        BibleVersionList.SelectedItem = open != null && shown.Contains(open) ? open : null;
        _bibleBusy = false;
        if (BibleVersionList.SelectedItem == null && shown.Count > 0) BibleVersionList.SelectedItem = shown[0];
    }

    private static Style CompactItemStyle(double verticalPadding)
    {
        var baseStyle = Application.Current.TryFindResource("RowItem") as Style;
        var style = new Style(typeof(ListBoxItem), baseStyle);
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, verticalPadding, 8, verticalPadding)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        return style;
    }

    private void EnsureBibleLoaded()
    {
        if (_bible != null) return;
        if (BibleVersionList.SelectedItem is not BibleSource src)
        {
            Status("No Bible files were found. Use Import Bible to add one.");
            return;
        }
        if (!OpenVersion(src)) return;

        int canon = Math.Clamp(_settings.BibleBook, 1, 66);
        int idx = _bible.Books.FindIndex(b => b.Canon == canon);
        NavigateBible(idx < 0 ? 0 : idx, Math.Max(1, _settings.BibleChapter));
    }

    private bool OpenVersion(BibleSource src)
    {
        try
        {
            if (!_bibleCache.TryGetValue(src.Path, out var loaded))
            {
                Mouse.OverrideCursor = Cursors.Wait;
                loaded = BibleLibrary.Load(src.Path);
                _bibleCache[src.Path] = loaded;
                _bibleCacheOrder.Add(src.Path);
                while (_bibleCacheOrder.Count > 3)
                {
                    _bibleCache.Remove(_bibleCacheOrder[0]);
                    _bibleCacheOrder.RemoveAt(0);
                }
            }
            _bible = loaded;
        }
        catch (Exception ex)
        {
            Storage.Log("Could not open Bible " + src.Path + ": " + ex);
            _bible = null;
            Status("Could not open that Bible: " + ex.Message);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        _bibleBusy = true;
        BibleBookList.ItemsSource = _bible.Books;
        _bibleBusy = false;
        _settings.BibleAbbr = src.Abbr;
        MarkSettingsDirty();
        return true;
    }

    private void BibleVersion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_bibleBusy || _loading || BibleVersionList.SelectedItem is not BibleSource src) return;
        if (_bible == null) return; // not opened yet: it loads when the tab is first shown

        int canon = CurrentBook?.Canon ?? 0;
        int chapter = CurrentChapter;
        var picked = BibleVerseList.SelectedItems.Cast<VerseRow>().Select(v => v.Number).ToList();
        if (!OpenVersion(src)) return;

        int idx = canon > 0 ? _bible.Books.FindIndex(b => b.Canon == canon) : -1;
        NavigateBible(idx < 0 ? 0 : idx, chapter);

        // Keep the same verses highlighted in the new version.
        foreach (var row in _verseRows.Where(v => picked.Contains(v.Number))) BibleVerseList.SelectedItems.Add(row);

        if (BibleSearchPanel.Visibility == Visibility.Visible) RunBibleSearch(); // the search is of the open version
    }

    /// <summary>Double-click on a version: if a verse is on the screen, show that same verse in this version.</summary>
    private void BibleVersion_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(BibleVersionList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item == null) return;
        EnsureBibleLoaded();
        ReshowInCurrentVersion();
    }

    private void ReshowInCurrentVersion()
    {
        if (_bible == null) return;
        if (_slideSource != SlideSource.Bible || _liveIndex < 0 || _liveIndex >= _slides.Count)
        {
            // Nothing from the Bible is on the screen: show whatever verses are selected, if any.
            if (BibleVerseList.SelectedItems.Count > 0) ShowSelectedVerses();
            return;
        }

        var wanted = BiblePassage.ParseRange(_slides[_liveIndex].Label);
        int bi = _bible.Books.FindIndex(b => b.Canon > 0 && b.Canon == _passageCanon);
        if (bi < 0 || wanted.Count == 0)
        {
            Status("That book is not in " + _bible.Abbr + ".");
            return;
        }

        NavigateBible(bi, _passageChapter);
        var rows = _verseRows.Where(v => wanted.Contains(v.Number)).ToList();
        if (rows.Count == 0)
        {
            Status($"That verse is not in {_bible.Abbr}.");
            return;
        }

        string asked = BiblePassage.Range(rows.Select(r => r.Number));
        if (_passageWhole) LoadPassage(_verseRows.ToList(), rows[0].Number, live: true, asked); // keep the whole chapter for NEXT
        else LoadPassage(rows, rows[0].Number, live: true, asked);
        foreach (var row in rows) BibleVerseList.SelectedItems.Add(row);
    }

    /// <summary>Selects a book and chapter and lists its verses, without triggering the other list handlers.</summary>
    private void NavigateBible(int bookIndex, int chapter)
    {
        if (_bible == null || _bible.Books.Count == 0) return;
        bookIndex = Math.Clamp(bookIndex, 0, _bible.Books.Count - 1);
        var book = _bible.Books[bookIndex];
        if (book.Chapters.Count == 0) return;
        chapter = Math.Clamp(chapter, 1, book.Chapters.Count);

        _bibleBusy = true;
        try
        {
            BibleBookList.SelectedIndex = bookIndex;
            BibleBookList.ScrollIntoView(book);
            BibleChapterList.ItemsSource = Enumerable.Range(1, book.Chapters.Count).ToList();
            BibleChapterList.SelectedItem = chapter;
            BibleChapterList.ScrollIntoView(chapter);

            _verseRows.Clear();
            var verses = book.Chapters[chapter - 1];
            for (int i = 0; i < verses.Count; i++)
                if (!string.IsNullOrWhiteSpace(verses[i])) _verseRows.Add(new VerseRow { Number = i + 1, Text = verses[i] });
            BibleHeaderText.Text = $"{book.Name} {chapter}  ·  {_bible.Abbr}";
            if (_verseRows.Count > 0) BibleVerseList.ScrollIntoView(_verseRows[0]);
        }
        finally
        {
            _bibleBusy = false;
        }

        if (book.Canon > 0) _settings.BibleBook = book.Canon;
        _settings.BibleChapter = chapter;
        MarkSettingsDirty();
    }

    private void BibleBook_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_bibleBusy || _bible == null || BibleBookList.SelectedIndex < 0) return;
        NavigateBible(BibleBookList.SelectedIndex, 1);
    }

    private void BibleChapter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_bibleBusy || _bible == null || BibleBookList.SelectedIndex < 0 || BibleChapterList.SelectedItem is not int ch) return;
        NavigateBible(BibleBookList.SelectedIndex, ch);
    }

    // ------------------------------------------------------------------ typing a reference

    private void BibleRefBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        GoToReference();
    }

    private void BibleGo_Click(object sender, RoutedEventArgs e) => GoToReference();

    private void GoToReference()
    {
        EnsureBibleLoaded();
        if (_bible == null) return;

        var r = BibleLibrary.ParseReference(BibleRefBox.Text, _bible);
        if (r == null)
        {
            Status("Could not find that place. Try for example:  John 3:16   or   1 Cor 13:4-7   or   Psalm 23");
            return;
        }

        NavigateBible(r.BookIndex, r.Chapter);
        if (r.Verses.Count == 0)
        {
            LoadPassage(_verseRows.ToList(), null, live: false);
            BibleVerseList.Focus();
            return;
        }

        BibleVerseList.SelectedItems.Clear();
        foreach (var row in _verseRows.Where(v => r.Verses.Contains(v.Number))) BibleVerseList.SelectedItems.Add(row);
        ShowSelectedVerses();
    }

    // ------------------------------------------------------------------ putting verses on the screen

    private void BibleShow_Click(object sender, RoutedEventArgs e) => ShowSelectedVerses();

    private void BibleVerse_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(BibleVerseList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item == null) return; // double-click on empty space
        ShowSelectedVerses();
    }

    /// <summary>
    /// One verse selected: the whole chapter goes into the Slides list and that verse goes live, so NEXT carries on reading.
    /// Several verses selected: just those, shown together.
    /// </summary>
    private void ShowSelectedVerses()
    {
        if (_bible == null) return;
        var chosen = BibleVerseList.SelectedItems.Cast<VerseRow>().OrderBy(v => v.Number).ToList();
        if (chosen.Count == 0)
        {
            Status("Click a verse first (or type a place such as John 3:16 and press Enter).");
            return;
        }
        if (chosen.Count == 1) LoadPassage(_verseRows.ToList(), chosen[0].Number, live: true, chosen[0].Number.ToString());
        else LoadPassage(chosen, chosen[0].Number, live: true);
    }

    private void BibleChapterToSlides_Click(object sender, RoutedEventArgs e)
    {
        if (_bible == null) return;
        LoadPassage(_verseRows.ToList(), null, live: false);
    }

    /// <summary>How the slides of a passage are made, from the Bible tab switches and the Scripture tab.</summary>
    private BiblePassage.BuildOptions CurrentBuildOptions()
    {
        var sc = _settings.Scripture;
        return new BiblePassage.BuildOptions
        {
            PerSlide = BibleCountBox.SelectedItem is int n ? n : 1,
            ShowReference = BibleRefChk.IsChecked == true,
            ShowVersion = BibleVersionChk.IsChecked == true,
            ShowNumbers = BibleNumbersChk.IsChecked == true,
            Abbreviate = sc.Abbreviate,
            CompleteReference = sc.CompleteReference,
            BreakOnVerse = sc.BreakOnVerse,
            Fits = MakeFits(),
        };
    }

    /// <summary>Measures a piece of verse text on the projector's screen using the scripture style (for "flow onto more slides").</summary>
    private Func<string, bool> MakeFits()
    {
        var sc = _settings.Scripture;
        if (!sc.AutoFlow || sc.RefOnly) return null;

        var st = sc.Text;
        bool inline = sc.RefLocation == "Inline";
        bool layer = !inline && (BibleRefChk.IsChecked == true || BibleVersionChk.IsChecked == true);
        var (padTop, padBottom) = layer ? _stage.ReserveFor("X") : (0.0, 0.0);
        double w = _stage.StageWidth, h = _stage.StageHeight;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double room = h - 2 * st.Margin - padTop - padBottom;

        return text =>
        {
            if (inline) text += "\nX";
            var lay = TextLayout.Layout(TextLayout.ApplyCase(text, st.Uppercase), st.FontFamily, st.FontSize, st.Bold, st.Italic,
                st.HAlign, st.VAlign, st.Margin, st.LineSpacing, false, w, h, Brushes.White, ppd, padTop, padBottom);
            return lay.Text.Height <= room + 1;
        };
    }

    /// <summary>What goes on the screen for a slide: the text, and the reference (which has its own layer).</summary>
    private (string Text, string Ref) StageTextFor(Slide slide)
    {
        if (_slideSource != SlideSource.Bible) return (slide.Text, "");

        var sc = _settings.Scripture;
        string text = slide.Text;
        string reference = slide.Ref ?? "";
        if (sc.RefOnly) return ("", reference);

        switch (sc.RefLocation)
        {
            case "Inline":
                if (reference.Length > 0) text = text + "\n" + reference;
                reference = "";
                break;
            case "BottomLast":
                if (!slide.IsLast) reference = "";
                break;
        }
        return (text, reference);
    }

    private void LoadPassage(List<VerseRow> rows, int? startVerse, bool live, string asked = null)
    {
        var book = CurrentBook;
        if (book == null || rows.Count == 0) return;

        var slides = BiblePassage.Build(_bible, book, CurrentChapter, rows, CurrentBuildOptions());

        _slideSource = SlideSource.Bible;
        _passageCanon = book.Canon;
        _passageChapter = CurrentChapter;
        _passageWhole = rows.Count == _verseRows.Count;
        _passageRows = rows;
        _passageBook = book;
        _passageVersion = _bible;
        _passageTitle = $"{book.Name} {CurrentChapter} ({_bible.Abbr})";
        _liveSong = null;
        _liveIndex = -1;
        _slides.Clear();
        foreach (var s in slides) _slides.Add(s);

        if (!live)
        {
            SteadyScroll.Show(SlideList, 0);
            return;
        }

        int index = startVerse == null ? 0 : Math.Max(0, slides.FindIndex(s => BiblePassage.ParseRange(s.Label).Contains(startVerse.Value)));
        GoToSlide(Math.Min(index, _slides.Count - 1));

        // What goes in the Recent list is what was asked for: the chosen verse, or the chosen verses together.
        AddBibleHistory(asked ?? BiblePassage.Range(rows.Select(r => r.Number)));
        SlideList.Focus(); // so the arrow keys / NEXT keep reading from here
    }

    // ------------------------------------------------------------------ recent scriptures

    /// <summary>Remembers a scripture you asked for (not each verse that NEXT then moves on to).</summary>
    private void AddBibleHistory(string range)
    {
        if (_passageBook == null || _passageVersion == null || string.IsNullOrWhiteSpace(range)) return;
        var entry = new BibleHistoryEntry
        {
            Abbr = _passageVersion.Abbr,
            BookName = _passageBook.Name,
            Canon = _passageBook.Canon,
            Chapter = _passageChapter,
            Range = range,
        };

        // Showing the same place again just moves it back to the top.
        var same = _bibleHistory.Where(h => h.Key == entry.Key).ToList();
        if (same.Count == 1 && ReferenceEquals(_bibleHistory[0], same[0])) return;
        foreach (var h in same) _bibleHistory.Remove(h);
        _bibleHistory.Insert(0, entry);
        while (_bibleHistory.Count > MaxBibleHistory) _bibleHistory.RemoveAt(_bibleHistory.Count - 1);

        _settings.BibleHistory = _bibleHistory.ToList();
        MarkSettingsDirty();
    }

    private void BibleHistory_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(BibleHistoryList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item?.DataContext is BibleHistoryEntry h) ShowHistoryEntry(h);
    }

    private void BibleHistory_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && BibleHistoryList.SelectedItem is BibleHistoryEntry h)
        {
            e.Handled = true;
            ShowHistoryEntry(h);
        }
        else if (e.Key == Key.Delete && BibleHistoryList.SelectedItem is BibleHistoryEntry gone)
        {
            e.Handled = true;
            _bibleHistory.Remove(gone);
            _settings.BibleHistory = _bibleHistory.ToList();
            MarkSettingsDirty();
        }
    }

    private void BibleHistoryClear_Click(object sender, RoutedEventArgs e)
    {
        _bibleHistory.Clear();
        _settings.BibleHistory = new List<BibleHistoryEntry>();
        MarkSettingsDirty();
    }

    /// <summary>Puts a remembered scripture back on the screen, in the version it was shown in.</summary>
    private void ShowHistoryEntry(BibleHistoryEntry h)
    {
        EnsureBibleLoaded();
        if (_bible == null) return;

        // Same version as before, when it is still installed.
        var src = _bibleSources.FirstOrDefault(s => string.Equals(s.Abbr, h.Abbr, StringComparison.OrdinalIgnoreCase));
        if (src != null && !string.Equals(_bible.Abbr, src.Abbr, StringComparison.OrdinalIgnoreCase))
        {
            if (!OpenVersion(src)) return;
            _bibleBusy = true;
            BibleVersionList.SelectedItem = src;
            _bibleBusy = false;
        }

        int bi = h.Canon > 0
            ? _bible.Books.FindIndex(b => b.Canon == h.Canon)
            : _bible.Books.FindIndex(b => string.Equals(b.Name, h.BookName, StringComparison.OrdinalIgnoreCase));
        if (bi < 0)
        {
            Status($"{h.BookName} is not in {_bible.Abbr}.");
            return;
        }

        NavigateBible(bi, h.Chapter);
        var wanted = BiblePassage.ParseRange(h.Range);
        var rows = _verseRows.Where(v => wanted.Contains(v.Number)).ToList();
        if (rows.Count == 0)
        {
            Status($"{h.Title} is not in {_bible.Abbr}.");
            return;
        }

        BibleVerseList.SelectedItems.Clear();
        foreach (var row in rows) BibleVerseList.SelectedItems.Add(row);
        ShowSelectedVerses();
        if (src == null) Status($"{h.Abbr} is no longer installed, so {h.Title} is shown in {_bible.Abbr}.");
    }

    /// <summary>Asks for the passage in the Slides list to be rebuilt shortly (after the options changed).</summary>
    private void ScheduleRebuild()
    {
        if (_loading || _rebuildTimer == null) return;
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    /// <summary>Rebuilds the slides of the current passage with the current options and keeps the same verse on the screen.</summary>
    private void RebuildPassage()
    {
        if (_slideSource != SlideSource.Bible || _passageRows == null || _passageBook == null || _passageVersion == null) return;

        bool wasLive = _liveIndex >= 0 && _liveIndex < _slides.Count;
        int verse = wasLive ? BiblePassage.ParseRange(_slides[_liveIndex].Label).FirstOrDefault() : 0;

        var slides = BiblePassage.Build(_passageVersion, _passageBook, _passageChapter, _passageRows, CurrentBuildOptions());
        _slides.Clear();
        foreach (var s in slides) _slides.Add(s);
        if (!wasLive || _slides.Count == 0) { _liveIndex = -1; return; }

        int idx = Math.Max(0, slides.FindIndex(s => BiblePassage.ParseRange(s.Label).Contains(verse)));
        if (_stage.TextVisible)
        {
            GoToSlide(idx);
        }
        else
        {
            _liveIndex = idx;
            SlideList.SelectedIndex = idx;
        }
    }

    private void BiblePrevChapter_Click(object sender, RoutedEventArgs e) => StepChapter(-1);
    private void BibleNextChapter_Click(object sender, RoutedEventArgs e) => StepChapter(+1);

    private void StepChapter(int delta)
    {
        EnsureBibleLoaded();
        var book = CurrentBook;
        if (book == null) return;

        int bi = BibleBookList.SelectedIndex;
        int ch = CurrentChapter + delta;
        if (ch < 1)
        {
            if (bi == 0) return;
            bi--;
            ch = _bible.Books[bi].Chapters.Count;
        }
        else if (ch > book.Chapters.Count)
        {
            if (bi >= _bible.Books.Count - 1) return;
            bi++;
            ch = 1;
        }
        NavigateBible(bi, ch);
        LoadPassage(_verseRows.ToList(), null, live: false);
    }

    // ------------------------------------------------------------------ options and importing

    private void BibleCount_Changed(object sender, SelectionChangedEventArgs e) => SaveBibleOptions();
    private void BibleOption_Click(object sender, RoutedEventArgs e) => SaveBibleOptions();

    private void SaveBibleOptions()
    {
        if (_loading || BibleCountBox.SelectedItem is not int n) return;
        _settings.BibleVersesPerSlide = n;
        _settings.BibleShowReference = BibleRefChk.IsChecked == true;
        _settings.BibleShowVersion = BibleVersionChk.IsChecked == true;
        _settings.BibleShowNumbers = BibleNumbersChk.IsChecked == true;
        MarkSettingsDirty();
        ScheduleRebuild();
    }

    private void BibleImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Bible files to add",
            Multiselect = true,
            Filter = "Bible files (*.ewb, *.json, *.xml)|*.ewb;*.json;*.xml;*.zef|All files|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;

        var added = new List<string>();
        var problems = new List<string>();
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (var file in dlg.FileNames)
            {
                try
                {
                    added.Add(BibleLibrary.Import(file).Abbr);
                }
                catch (Exception ex)
                {
                    Storage.Log("Bible import failed for " + file + ": " + ex);
                    problems.Add($"{System.IO.Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (added.Count > 0)
        {
            _bibleSources = BibleLibrary.Discover();
            _settings.HiddenBibles?.RemoveAll(a => added.Contains(a, StringComparer.OrdinalIgnoreCase));
            _bibleBusy = true;
            BibleVersionList.ItemsSource = ShownBibles();
            _bibleBusy = false;
            var pick = _bibleSources.FirstOrDefault(b => b.Abbr == added[^1]);
            if (_bible == null) { BibleVersionList.SelectedItem = pick; EnsureBibleLoaded(); }
            else BibleVersionList.SelectedItem = pick; // loads it and keeps the place you were reading
            Status($"Added: {string.Join(", ", added)}.");
        }
        if (problems.Count > 0)
        {
            MessageBox.Show(this, "These files could not be added:\n\n" + string.Join("\n", problems) +
                "\n\nEasyPresent can read EasyWorship (.ewb), JSON and Zefania XML Bible files.",
                "Import Bible", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
