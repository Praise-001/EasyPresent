using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EasyPresent.Core;

namespace EasyPresent;

// Bible tab: find a verse by typing part of its words ("Find a line" box under the verse list).
public partial class MainWindow
{
    private DispatcherTimer _searchTimer;
    private bool _searchBusy;

    private void InitBibleSearch()
    {
        BibleSearchList.ItemContainerStyle = CompactItemStyle(3);
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RunBibleSearch();
        };
    }

    private void BibleSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _searchTimer == null) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void BibleSearch_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
            case Key.Down:
                e.Handled = true;
                _searchTimer.Stop();
                RunBibleSearch();
                FocusFirstSearchHit();
                break;
            case Key.Escape:
                e.Handled = true;
                CloseBibleSearch(clearText: true);
                break;
        }
    }

    private void BibleSearchClose_Click(object sender, RoutedEventArgs e) => CloseBibleSearch(clearText: true);

    private void CloseBibleSearch(bool clearText)
    {
        _searchTimer?.Stop();
        BibleSearchPanel.Visibility = Visibility.Collapsed;
        _searchBusy = true;
        BibleSearchList.ItemsSource = null;
        _searchBusy = false;
        if (clearText && BibleSearchBox.Text.Length > 0) BibleSearchBox.Clear();
    }

    /// <summary>Looks for the typed words in the Bible version that is open and lists the verses found.</summary>
    private void RunBibleSearch()
    {
        string text = BibleSearchBox.Text.Trim();
        if (text.Length == 0)
        {
            CloseBibleSearch(clearText: false);
            return;
        }

        BibleSearchPanel.Visibility = Visibility.Visible;
        if (BibleSearch.Normalise(text).Length < 3)
        {
            _searchBusy = true;
            BibleSearchList.ItemsSource = null;
            _searchBusy = false;
            BibleSearchHeader.Text = "KEEP TYPING (AT LEAST 3 LETTERS)";
            return;
        }

        EnsureBibleLoaded();
        if (_bible == null) return;

        var hits = BibleSearch.Find(_bible, text, 150, out bool more);
        _searchBusy = true;
        BibleSearchList.ItemsSource = hits;
        _searchBusy = false;
        BibleSearchHeader.Text = hits.Count == 0
            ? $"NO MATCH IN {_bible.Abbr}. TRY FEWER OR DIFFERENT WORDS"
            : $"{hits.Count}{(more ? "+" : "")} {(hits.Count == 1 ? "MATCH" : "MATCHES")} IN {_bible.Abbr}";
    }

    private void FocusFirstSearchHit()
    {
        if (BibleSearchList.Items.Count == 0) return;
        BibleSearchList.SelectedIndex = 0; // also takes the Book / Chapter / Verse lists to it (the screen is not changed)
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            (BibleSearchList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
        }));
    }

    private void BibleSearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_searchBusy || BibleSearchList.SelectedItem is not BibleHit hit) return;
        GoToHit(hit, live: false);
    }

    private void BibleSearchList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(BibleSearchList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item?.DataContext is BibleHit hit) GoToHit(hit, live: true);
    }

    private void BibleSearchList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && BibleSearchList.SelectedItem is BibleHit hit)
        {
            e.Handled = true;
            GoToHit(hit, live: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseBibleSearch(clearText: true);
        }
    }

    /// <summary>Takes the Bible lists to a found verse, and puts it on the screen when asked.</summary>
    private void GoToHit(BibleHit hit, bool live)
    {
        if (_bible == null) return;
        NavigateBible(hit.BookIndex, hit.Chapter);
        BibleVerseList.SelectedItems.Clear();
        var row = _verseRows.FirstOrDefault(v => v.Number == hit.Verse);
        if (row == null) return;
        BibleVerseList.SelectedItems.Add(row);
        BibleVerseList.ScrollIntoView(row);
        if (live) ShowSelectedVerses();
    }
}
