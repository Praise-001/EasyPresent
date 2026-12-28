using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EasyPresent.Core;

namespace EasyPresent;

// The moving announcement: the Alert button (Ctrl+E), the box under the live buttons, and its page in the Settings tab.
public partial class MainWindow
{
    private readonly List<Action> _placeSync = new();

    private void InitAlert()
    {
        AlertBox.Text = _settings.Alert.Text;
        SetUpPlaceBox(AlertPlaceBox);
        _stage.Alert.Finished += SyncToggles;
    }

    private void Alert_Click(object sender, RoutedEventArgs e) => ToggleAlert();

    /// <summary>On the screen: take it off. Otherwise open the box to type in, or, when it is open and filled in, show it.</summary>
    private void ToggleAlert()
    {
        if (_stage.Alert.On)
        {
            _stage.Alert.Hide();
        }
        else if (AlertPanel.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(AlertBox.Text))
        {
            AlertPanel.Visibility = Visibility.Visible;
            AlertBox.Focus();
            AlertBox.SelectAll();
        }
        else
        {
            ShowAlert();
        }
        SyncToggles();
    }

    private void AlertShow_Click(object sender, RoutedEventArgs e) => ShowAlert();

    private void AlertClose_Click(object sender, RoutedEventArgs e) => AlertPanel.Visibility = Visibility.Collapsed;

    private void AlertBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ShowAlert();
    }

    private void ShowAlert()
    {
        string text = AlertBox.Text.Trim();
        if (text.Length == 0)
        {
            AlertBox.Focus();
            return;
        }
        _settings.Alert.Text = text;
        MarkSettingsDirty();
        _stage.Alert.Show(text);
        SyncToggles();
        SlideList.Focus(); // so the arrow keys go on turning the slides
    }

    private void AlertLookChanged()
    {
        if (_loading) return;
        MarkSettingsDirty();
        _stage.Alert.Refresh();
    }

    /// <summary>Bottom or top. There are two of these boxes (under the live buttons and in the Settings tab), and they always agree.</summary>
    private void SetUpPlaceBox(ComboBox box)
    {
        var a = _settings.Alert;
        box.ItemsSource = new[] { "Bottom", "Top" };
        box.SelectedItem = a.Place == "Top" ? "Top" : "Bottom";
        _placeSync.Add(() => box.SelectedItem = a.Place);
        box.SelectionChanged += (_, _) =>
        {
            if (_loading || box.SelectedItem is not string place || place == a.Place) return;
            a.Place = place;
            foreach (var sync in _placeSync) sync();
            AlertLookChanged();
        };
    }

    private void BuildAlertPage()
    {
        var a = _settings.Alert;
        var page = AddStylePage("Announcement", "Moving announcement");

        var bar = AddSection(page, "Bar");
        var place = new ComboBox { Width = 180, Height = 32, HorizontalAlignment = HorizontalAlignment.Left };
        SetUpPlaceBox(place);
        AddRow(bar, "Place", place);
        AddSlider(bar, "Height", 4, 16, () => a.Size, v => { a.Size = v; AlertLookChanged(); }, v => v.ToString("0") + "%");
        AddAlertColour(bar, "Bar colour", () => a.BarColor, v => a.BarColor = v);

        var words = AddSection(page, "Words");
        var names = new List<string>(FontNames());
        if (!string.IsNullOrWhiteSpace(a.FontFamily) && !names.Contains(a.FontFamily)) names.Insert(0, a.FontFamily);
        var font = new ComboBox { ItemsSource = names, SelectedItem = a.FontFamily, Height = 32, MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Stretch };
        font.SelectionChanged += (_, _) =>
        {
            if (_loading || font.SelectedItem is not string f) return;
            a.FontFamily = f;
            AlertLookChanged();
        };
        AddRow(words, "Font", font);
        AddRow(words, "Look", MakeChip("Bold", () => a.Bold, v => { a.Bold = v; AlertLookChanged(); }));
        AddAlertColour(words, "Text colour", () => a.TextColor, v => a.TextColor = v);

        var movement = AddSection(page, "Movement");
        AddSlider(movement, "Speed", 1, 10, () => a.Speed, v => { a.Speed = v; AlertLookChanged(); }, v => v.ToString("0.0"));
        var counts = new[] { 0, 1, 2, 3, 5, 10 };
        var times = new ComboBox
        {
            ItemsSource = counts.Select(n => n == 0 ? "Until I turn it off" : n == 1 ? "Once" : n + " times").ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(counts, a.Times)),
            Width = 180,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        times.SelectionChanged += (_, _) =>
        {
            if (_loading || times.SelectedIndex < 0) return;
            a.Times = counts[times.SelectedIndex];
            AlertLookChanged();
        };
        AddRow(movement, "Repeat", times);
    }

    private void AddAlertColour(Panel host, string label, Func<string> get, Action<string> set)
    {
        var button = MakeColour(label, get, v => { set(v); AlertLookChanged(); });
        button.HorizontalAlignment = HorizontalAlignment.Left;
        AddRow(host, label, button);
    }
}
