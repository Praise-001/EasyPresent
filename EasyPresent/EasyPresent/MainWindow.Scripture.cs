using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EasyPresent.Core;

namespace EasyPresent;

/// <summary>Whether a scripture setting needs the slides of the passage to be rebuilt.</summary>
public enum Rb { No, IfFlow, Yes }

// Style > Scripture: the verse text and its reference are styled and placed separately (like EasyWorship's Scripture options).
public partial class MainWindow
{
    private Action _scrRefPosSync;
    private List<string> _fontNamesCache;

    private static readonly (string Key, string Label)[] RefLocations =
    {
        ("Top", "Top of the screen, before the verse"),
        ("Bottom", "Bottom of the screen, after the verse"),
        ("BottomLast", "Bottom, after the last slide of the passage only"),
        ("Inline", "Inside the verse text (as its last line)"),
    };

    private List<string> FontNames() => _fontNamesCache ??= InstalledFonts();

    private void BuildScriptureTab()
    {
        var sc = _settings.Scripture;
        var host = ScripturePanel;

        host.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Hint"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            Margin = new Thickness(0, 0, 0, 10),
            Text = "Scripture has its own look. The verse and its reference are styled and placed separately, " +
                   "so you can put the reference where you like and give it its own colour. Changes show straight away on the preview " +
                   "and are remembered. Put a verse on the screen from the Bible tab to see them.",
        });

        // --- default background ---
        host.Children.Add(Heading("BACKGROUND FOR SCRIPTURE"));
        AddBackgroundPicker(host, scripture: true);

        // --- what to show ---
        host.Children.Add(Heading("WHAT TO SHOW", 14));
        host.Children.Add(Heading("WHAT TO SHOW", 14));
        MirrorCheck(host, "Show reference", BibleRefChk);
        MirrorCheck(host, "Show version name with the reference", BibleVersionChk);
        MirrorCheck(host, "Show verse numbers", BibleNumbersChk);
        AddScrCheck(host, "Show the complete passage in the reference (John 3:16-18 on every slide)", () => sc.CompleteReference, v => sc.CompleteReference = v, Rb.Yes);
        AddScrCheck(host, "Abbreviate book names (Gen, Matt, 1 Cor ...)", () => sc.Abbreviate, v => sc.Abbreviate = v, Rb.Yes);
        AddScrCheck(host, "Start each verse on a new line (when a slide holds several verses)", () => sc.BreakOnVerse, v => sc.BreakOnVerse = v, Rb.Yes);
        AddScrCheck(host, "Flow long verses onto more slides automatically", () => sc.AutoFlow, v => sc.AutoFlow = v, Rb.Yes);
        AddScrCheck(host, "Show the reference only (hide the verse text)", () => sc.RefOnly, v => sc.RefOnly = v, Rb.Yes);

        // --- reference location ---
        host.Children.Add(Heading("REFERENCE LOCATION", 14));
        var loc = new ComboBox
        {
            ItemsSource = RefLocations.Select(l => l.Label).ToList(),
            Width = 340,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(2, 0, 0, 2),
            SelectedIndex = Math.Max(0, Array.FindIndex(RefLocations, l => l.Key == sc.RefLocation)),
        };
        loc.SelectionChanged += (_, _) =>
        {
            if (_loading || loc.SelectedIndex < 0) return;
            string key = RefLocations[loc.SelectedIndex].Key;
            sc.RefLocation = key;
            if (key == "Top") sc.Reference.VAlign = "Top";
            else if (key == "Bottom" || key == "BottomLast") sc.Reference.VAlign = "Bottom";
            _scrRefPosSync?.Invoke();
            ScriptureChanged(Rb.Yes);
        };
        host.Children.Add(loc);
        host.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Hint"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            Margin = new Thickness(2, 0, 0, 0),
            Text = "Choosing a location also sets the reference position below. You can still move it with the position buttons.",
        });

        AddStyleEditor(host, "VERSE TEXT", sc.Text, isRef: false);
        AddStyleEditor(host, "REFERENCE", sc.Reference, isRef: true);
    }

    /// <summary>A checkbox that shows the same switch as one in the Bible tab, so both always agree.</summary>
    private void MirrorCheck(Panel host, string label, CheckBox target)
    {
        var cb = new CheckBox { Content = label, IsChecked = target.IsChecked, Margin = new Thickness(2, 3, 2, 3) };
        cb.Click += (_, _) =>
        {
            target.IsChecked = cb.IsChecked;
            SaveBibleOptions();
        };
        target.Click += (_, _) => cb.IsChecked = target.IsChecked;
        host.Children.Add(cb);
    }

    private void AddScrCheck(Panel host, string label, Func<bool> get, Action<bool> set, Rb rebuild)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Margin = new Thickness(2, 3, 12, 3) };
        cb.Click += (_, _) =>
        {
            set(cb.IsChecked == true);
            ScriptureChanged(rebuild);
        };
        host.Children.Add(cb);
    }

    private void AddScrColour(Panel host, string label, Func<string> get, Action<string> set)
    {
        var btn = new ColorButton { Value = get() };
        btn.ColorChanged += c =>
        {
            set(c);
            ScriptureChanged(Rb.No);
        };
        host.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        host.Children.Add(btn);
        host.Children.Add(new Border { Width = 14 });
    }

    private void AddScrSlider(Panel host, string label, double min, double max, double value, Action<double> set, string format)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

        var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = min, Maximum = max, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        slider.Value = value;
        var val = new TextBlock { Text = value.ToString(format), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(val, 2);
        row.Children.Add(name);
        row.Children.Add(slider);
        row.Children.Add(val);

        slider.ValueChanged += (_, _) =>
        {
            val.Text = slider.Value.ToString(format);
            if (_loading) return;
            set(slider.Value);
            ScriptureChanged(Rb.IfFlow);
        };
        host.Children.Add(row);
    }

    /// <summary>Font, colour, position, outline and shadow for one piece of scripture (the verse, or the reference).</summary>
    private void AddStyleEditor(Panel host, string title, TextStyleSettings s, bool isRef)
    {
        host.Children.Add(Heading(title, 18));

        var names = new List<string>(FontNames());
        if (!string.IsNullOrWhiteSpace(s.FontFamily) && !names.Contains(s.FontFamily)) names.Insert(0, s.FontFamily);
        var fontBox = new ComboBox
        {
            ItemsSource = names,
            SelectedItem = s.FontFamily,
            Width = 300,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(2, 0, 0, 8),
        };
        fontBox.SelectionChanged += (_, _) =>
        {
            if (_loading || fontBox.SelectedItem is not string f) return;
            s.FontFamily = f;
            ScriptureChanged(Rb.IfFlow);
        };
        host.Children.Add(fontBox);

        AddScrSlider(host, "Size", 16, isRef ? 160 : 240, s.FontSize, v => s.FontSize = v, "0");

        var look = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        AddScrCheck(look, "Bold", () => s.Bold, v => s.Bold = v, Rb.IfFlow);
        AddScrCheck(look, "Italic", () => s.Italic, v => s.Italic = v, Rb.IfFlow);
        AddScrCheck(look, "ALL CAPS", () => s.Uppercase, v => s.Uppercase = v, Rb.IfFlow);
        AddScrColour(look, "Colour", () => s.Color, v => s.Color = v);
        host.Children.Add(look);

        // position
        host.Children.Add(new TextBlock { Text = isRef ? "Where the reference sits" : "Where the verse sits", Margin = new Thickness(2, 4, 0, 4) });
        var grid = new UniformGrid { Rows = 3, Columns = 3, Width = 108 };
        var buttons = new List<ToggleButton>();
        Action sync = () =>
        {
            string cur = s.VAlign + "|" + s.HAlign;
            foreach (var b in buttons) b.IsChecked = (string)b.Tag == cur;
        };
        for (int i = 0; i < 9; i++)
        {
            var b = new ToggleButton { Style = (Style)FindResource("GridToggle"), Content = PosArrows[i], Tag = PosNames[i] };
            b.Click += (btn, _) =>
            {
                var parts = ((string)((ToggleButton)btn).Tag).Split('|');
                s.VAlign = parts[0];
                s.HAlign = parts[1];
                sync();
                ScriptureChanged(Rb.IfFlow);
            };
            buttons.Add(b);
            grid.Children.Add(b);
        }
        sync();
        if (isRef) _scrRefPosSync = sync;
        var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        posRow.Children.Add(grid);
        posRow.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(14, 0, 0, 0),
            Width = 260,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Text = isRef
                ? "Top, middle or bottom, and left, centre or right. The verse keeps clear of it."
                : "Top, middle or bottom, and left, centre or right.",
        });
        host.Children.Add(posRow);

        AddScrSlider(host, "Edge margin", 0, 300, s.Margin, v => s.Margin = v, "0");
        AddScrSlider(host, "Line spacing", 0.8, 2, s.LineSpacing, v => s.LineSpacing = v, "0.00");
        AddScrCheck(host, "Shrink to fit the screen automatically", () => s.AutoShrink, v => s.AutoShrink = v, Rb.No);

        // readability
        var outline = new WrapPanel();
        AddScrCheck(outline, "Outline", () => s.OutlineOn, v => s.OutlineOn = v, Rb.No);
        AddScrColour(outline, "Colour", () => s.OutlineColor, v => s.OutlineColor = v);
        outline.Children.Add(MiniSlider(0.5, 12, s.OutlineWidth, v => s.OutlineWidth = v, "Width"));
        host.Children.Add(outline);

        var shadow = new WrapPanel();
        AddScrCheck(shadow, "Shadow", () => s.ShadowOn, v => s.ShadowOn = v, Rb.No);
        AddScrColour(shadow, "Colour", () => s.ShadowColor, v => s.ShadowColor = v);
        shadow.Children.Add(MiniSlider(0, 40, s.ShadowBlur, v => s.ShadowBlur = v, "Softness"));
        host.Children.Add(shadow);
    }

    private FrameworkElement MiniSlider(double min, double max, double value, Action<double> set, string label)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var slider = new Slider { Minimum = min, Maximum = max, Width = 140, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        slider.Value = value;
        slider.ValueChanged += (_, _) =>
        {
            if (_loading) return;
            set(slider.Value);
            ScriptureChanged(Rb.No);
        };
        panel.Children.Add(slider);
        return panel;
    }

    private void ScriptureChanged(Rb rebuild = Rb.No)
    {
        if (_loading) return;
        _stage.NotifyStyleChanged();
        MarkSettingsDirty();
        if (rebuild == Rb.Yes || (rebuild == Rb.IfFlow && _settings.Scripture.AutoFlow)) ScheduleRebuild();
    }
}
