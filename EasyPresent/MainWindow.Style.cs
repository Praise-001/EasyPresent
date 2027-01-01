using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EasyPresent.Core;

namespace EasyPresent;

// Settings tab: a list of short pages at the side, and the building blocks (rows, sliders, ticks) every page is made of.
// The scripture pages are in MainWindow.Scripture.cs.
public partial class MainWindow
{
    private const double LabelWidth = 130;

    private static readonly string[] PosNames = { "Top|Left", "Top|Center", "Top|Right", "Middle|Left", "Middle|Center", "Middle|Right", "Bottom|Left", "Bottom|Center", "Bottom|Right" };
    private static readonly string[] PosArrows = { "↖", "↑", "↗", "←", "●", "→", "↙", "↓", "↘" };

    private List<string> _fontNames;

    private List<string> FontNames() => _fontNames ??=
        Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Settings from older versions had one fade for everything: give scripture its own copy of it.</summary>
    private void TidyTransitions()
    {
        var song = _settings.Style;
        var verse = _settings.Scripture.Text;
        if (verse.Transition == null)
        {
            verse.FadeOn = song.FadeOn;
            verse.FadeMs = song.FadeMs;
            verse.Transition = song.Transition;
        }
        foreach (var s in new[] { song, verse })
        {
            s.Transition = Transitions.Of(s);
            s.FadeOn = s.Transition != "Cut";
        }
    }

    // =====================================================================
    // The pages
    // =====================================================================
    private void BuildStyleTab()
    {
        AddNavGroup("Songs");
        BuildSongPages();
        AddNavGroup("Scripture");
        BuildScripturePages();
        AddNavGroup("Effects");
        BuildAlertPage();
        BuildGlitchPage();
        BuildBlackPage();
        AddNavGroup("App");
        BuildLinkPage();
        BuildAppearancePage();
        BuildAboutPage();
        StyleNav.SelectedIndex = 1; // the first page, under the first heading
    }

    private void StyleNav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (ListBoxItem item in StyleNav.Items)
            if (item.Tag is FrameworkElement page)
                page.Visibility = ReferenceEquals(item, StyleNav.SelectedItem) ? Visibility.Visible : Visibility.Collapsed;
        StyleScroll.ScrollToTop();
    }

    private void SongStyleChanged(Rb rebuild = Rb.No)
    {
        if (_loading) return;
        _stage.NotifyStyleChanged();
        MarkSettingsDirty();
    }

    private void BuildSongPages()
    {
        BuildTextSections(AddStylePage("Text", "Song text"), _settings.Style, SongStyleChanged);

        AddTransitionSection(AddStylePage("Transition", "Song transition"), _settings.Style, scripture: false);
        var bg = AddSection(AddStylePage("Background", "Song background"), "Default background");
        AddBackgroundPicker(bg, scripture: false);
        AddTick(bg, "Hide the words when I choose a picture", () => _settings.ImageHidesText, v =>
        {
            _settings.ImageHidesText = v;
            MarkSettingsDirty();
        });
    }

    private void BuildBlackPage()
    {
        var card = AddSection(AddStylePage("Fade to black"), "Black button");
        AddSlider(card, "Duration", 100, 3000, () => _settings.BlackMs, v =>
        {
            _settings.BlackMs = v;
            _stage.BlackMs = (int)v;
            MarkSettingsDirty();
        }, Seconds);
    }

    private void BuildAppearancePage()
    {
        var card = AddSection(AddStylePage("Appearance"), "Colours of this window");
        var row = new WrapPanel();
        foreach (var (mode, label) in new[] { ("Light", "Light"), ("Dark", "Dark"), ("System", "Same as Windows") })
        {
            var choice = new RadioButton
            {
                Style = Look("Segment"),
                Content = label,
                GroupName = "Appearance",
                IsChecked = ThemeManager.Mode == mode,
            };
            choice.Click += (_, _) =>
            {
                ThemeManager.Apply(mode);
                _settings.Appearance = mode;
                MarkSettingsDirty();
            };
            row.Children.Add(choice);
        }
        AddRow(card, "Theme", row);
    }

    // =====================================================================
    // Parts used by the song pages and the scripture pages alike
    // =====================================================================

    /// <summary>Which transition, and how long it takes. Songs and scripture each have their own.</summary>
    private void AddTransitionSection(Panel page, TextStyleSettings s, bool scripture)
    {
        var card = AddSection(page, scripture ? "Transition between verses" : "Transition between slides");

        var kinds = new ComboBox
        {
            ItemsSource = Transitions.All,
            DisplayMemberPath = "Label",
            SelectedValuePath = "Key",
            Width = 180,
            Height = 32,
            Margin = new Thickness(0, 2, 8, 2),
        };
        kinds.SelectedValue = s.Transition;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(kinds);
        row.Children.Add(MakeButton("Preview", () =>
        {
            if (_output != null) Status("Stop presenting first, so the audience does not see the preview.");
            else if (!_stage.ReplayTransition(scripture)) Status(scripture ? "Show a verse first." : "Show a song slide first.");
        }, "Btn"));
        AddRow(card, "Effect", row);

        var duration = AddSlider(card, "Duration", 100, 3000, () => s.FadeMs, v =>
        {
            s.FadeMs = v;
            MarkSettingsDirty();
        }, Seconds);
        duration.IsEnabled = s.Transition != "Cut";
        duration.Opacity = duration.IsEnabled ? 1 : 0.4;

        kinds.SelectionChanged += (_, _) =>
        {
            if (_loading || kinds.SelectedValue is not string key) return;
            s.Transition = key;
            s.FadeOn = key != "Cut";
            duration.IsEnabled = s.FadeOn;
            duration.Opacity = s.FadeOn ? 1 : 0.4;
            MarkSettingsDirty();
        };
    }

    /// <summary>Font, position and readability of one piece of text. Returns an action that re-reads the position buttons.</summary>
    private Action BuildTextSections(Panel page, TextStyleSettings s, Action<Rb> changed)
    {
        // --- font ---
        var font = AddSection(page, "Font");
        var names = new List<string>(FontNames());
        if (!string.IsNullOrWhiteSpace(s.FontFamily) && !names.Contains(s.FontFamily)) names.Insert(0, s.FontFamily);
        var fontBox = new ComboBox { ItemsSource = names, SelectedItem = s.FontFamily, Height = 32, MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Stretch };
        fontBox.SelectionChanged += (_, _) =>
        {
            if (_loading || fontBox.SelectedItem is not string f) return;
            s.FontFamily = f;
            changed(Rb.IfFlow);
        };
        AddRow(font, "Font", fontBox);
        AddSlider(font, "Size", 16, 260, () => s.FontSize, v => { s.FontSize = v; changed(Rb.IfFlow); }, Whole);

        var look = new WrapPanel();
        look.Children.Add(MakeChip("Bold", () => s.Bold, v => { s.Bold = v; changed(Rb.IfFlow); }));
        look.Children.Add(MakeChip("Italic", () => s.Italic, v => { s.Italic = v; changed(Rb.IfFlow); }));
        look.Children.Add(MakeChip("ALL CAPS", () => s.Uppercase, v => { s.Uppercase = v; changed(Rb.IfFlow); }));
        look.Children.Add(MakeColour("Text colour", () => s.Color, v => { s.Color = v; changed(Rb.No); }));
        AddRow(font, "Look", look);

        // --- position ---
        var place = AddSection(page, "Position");
        var grid = new UniformGrid { Rows = 3, Columns = 3, Width = 114, HorizontalAlignment = HorizontalAlignment.Left };
        var buttons = new List<ToggleButton>();
        Action sync = () =>
        {
            string now = s.VAlign + "|" + s.HAlign;
            foreach (var b in buttons) b.IsChecked = (string)b.Tag == now;
        };
        for (int i = 0; i < 9; i++)
        {
            string where = PosNames[i];
            var b = new ToggleButton { Style = Look("GridToggle"), Content = PosArrows[i], Tag = where, ToolTip = where.Replace("|", ", ").Replace("Center", "Centre") };
            b.Click += (_, _) =>
            {
                var parts = where.Split('|');
                s.VAlign = parts[0];
                s.HAlign = parts[1];
                sync();
                changed(Rb.IfFlow);
            };
            buttons.Add(b);
            grid.Children.Add(b);
        }
        sync();
        AddRow(place, "On the screen", grid);
        AddSlider(place, "Edge margin", 0, 400, () => s.Margin, v => { s.Margin = v; changed(Rb.IfFlow); }, Whole);
        AddSlider(place, "Line spacing", 0.8, 2, () => s.LineSpacing, v => { s.LineSpacing = v; changed(Rb.IfFlow); }, TwoPlaces);
        AddTick(place, "Shrink long text to fit the screen", () => s.AutoShrink, v => { s.AutoShrink = v; changed(Rb.No); });

        // --- readability ---
        var read = AddSection(page, "Outline and shadow");
        AddSliderWith(read, MakeTick("Outline", () => s.OutlineOn, v => { s.OutlineOn = v; changed(Rb.No); }),
            MakeColour("Outline colour", () => s.OutlineColor, v => { s.OutlineColor = v; changed(Rb.No); }),
            0.5, 12, () => s.OutlineWidth, v => { s.OutlineWidth = v; changed(Rb.No); }, Whole, null);
        AddSliderWith(read, MakeTick("Shadow", () => s.ShadowOn, v => { s.ShadowOn = v; changed(Rb.No); }),
            MakeColour("Shadow colour", () => s.ShadowColor, v => { s.ShadowColor = v; changed(Rb.No); }),
            0, 40, () => s.ShadowBlur, v => { s.ShadowBlur = v; changed(Rb.No); }, Whole, null);
        return sync;
    }

    // =====================================================================
    // Glitch page
    // =====================================================================
    private void RefreshGlitchControls()
    {
        bool was = _loading;
        _loading = true;
        foreach (var r in _glitchRefresh) r();
        _loading = was;
    }

    private void GlitchChanged(bool layout = false)
    {
        if (_loading) return;
        _stage.NotifyGlitchSettingsChanged(layout);
        MarkSettingsDirty();
    }

    private void BuildGlitchPage()
    {
        var g = _settings.Glitch;
        var page = AddStylePage("Glitch");

        var colours = AddSection(page, "Colours");
        AddGlitchColour(colours, "Background", () => g.Bg, v => g.Bg = v);
        AddGlitchColour(colours, "Text", () => g.Primary, v => g.Primary = v);
        AddGlitchColour(colours, "Glitch", () => g.Secondary, v => g.Secondary = v);
        AddGlitchColour(colours, "Glow", () => g.Accent, v => g.Accent = v);
        AddRow(colours, "", MakeButton("Take from the background", ColorsFromVideoFrame, "Btn"));

        var strength = AddSection(page, "Strength");
        AddGlitchStrength(strength, "Frequency", g.Freq);
        AddGlitchStrength(strength, "Colour split", g.Aberration);
        AddGlitchStrength(strength, "Slice shift", g.Slice);
        AddGlitchStrength(strength, "Scanlines", g.Scanlines);
        AddGlitchStrength(strength, "Grain", g.Noise);
        AddGlitchStrength(strength, "Edges and glow", g.Vignette);

        var options = AddSection(page, "Options");
        AddGlitchTick(options, "VHS tracking band", () => g.VhsTracking, v => g.VhsTracking = v, false);
        AddGlitchTick(options, "Shake the background video", () => g.ShakeVideo, v => g.ShakeVideo = v, false);
        AddGlitchTick(options, "Repeat: the words leave and come back", () => g.AutoCycle, v => g.AutoCycle = v, false);

        const string same = "Same as the songs";
        var font = AddSection(page, "Font");
        var fonts = new List<string>(FontNames());
        fonts.Insert(0, same);
        if (!string.IsNullOrWhiteSpace(g.FontFamily) && !fonts.Contains(g.FontFamily)) fonts.Add(g.FontFamily);
        var fontBox = new ComboBox { ItemsSource = fonts, Height = 32, MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Stretch };
        Action loadFont = () => fontBox.SelectedItem = string.IsNullOrWhiteSpace(g.FontFamily) ? same : g.FontFamily;
        loadFont();
        fontBox.SelectionChanged += (_, _) =>
        {
            if (_loading || fontBox.SelectedItem is not string f) return;
            g.FontFamily = f == same ? "" : f;
            GlitchChanged(true);
        };
        _glitchRefresh.Add(loadFont);
        AddRow(font, "Font", fontBox);
        AddSlider(font, "Size", 0.5, 2, () => g.SizeScale, v => { g.SizeScale = v; GlitchChanged(true); }, v => v.ToString("0.00") + "×", _glitchRefresh);
        AddGlitchTick(font, "ALL CAPS", () => g.Uppercase, v => g.Uppercase = v, true);
    }

    private void AddGlitchColour(Panel host, string label, Func<string> get, Action<string> set)
    {
        var button = MakeColour(label, get, v => { set(v); GlitchChanged(); });
        button.HorizontalAlignment = HorizontalAlignment.Left;
        _glitchRefresh.Add(() => button.Value = get());
        AddRow(host, label, button);
    }

    private void AddGlitchTick(Panel host, string label, Func<bool> get, Action<bool> set, bool layout)
    {
        var tick = MakeTick(label, get, v => { set(v); GlitchChanged(layout); });
        _glitchRefresh.Add(() => tick.IsChecked = get());
        host.Children.Add(tick);
    }

    private void AddGlitchStrength(Panel host, string label, VfxParam p)
    {
        var tick = MakeTick(label, () => p.Enabled, v => { p.Enabled = v; GlitchChanged(); });
        _glitchRefresh.Add(() => tick.IsChecked = p.Enabled);
        AddSliderWith(host, tick, null, 0, 100, () => p.Value, v => { p.Value = v; GlitchChanged(); }, Whole, _glitchRefresh);
    }

    // =====================================================================
    // Building blocks: every page uses only these, so they all line up
    // =====================================================================
    private Style Look(string key) => (Style)FindResource(key);

    private static string Whole(double v) => ((int)Math.Round(v)).ToString();
    private static string TwoPlaces(double v) => v.ToString("0.00");
    private static string Seconds(double ms) => (ms / 1000).ToString("0.00") + " s";

    private void AddNavGroup(string title) =>
        StyleNav.Items.Add(new ListBoxItem { Content = title, Style = Look("NavGroup") });

    /// <summary>A page of the Settings tab: its name in the list at the side, and its title when that needs to say more.</summary>
    private StackPanel AddStylePage(string name, string title = null)
    {
        var page = new StackPanel { Visibility = Visibility.Collapsed };
        page.Children.Add(new TextBlock { Text = title ?? name, Style = Look("PageTitle") });
        StyleHost.Children.Add(page);
        StyleNav.Items.Add(new ListBoxItem { Content = name, Tag = page });
        return page;
    }

    private StackPanel AddSection(Panel page, string title)
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, Style = Look("SectionTitle"), Margin = new Thickness(0, 0, 0, 8) });
        page.Children.Add(new Border { Style = Look("Card"), Child = body });
        return body;
    }

    private static Grid RowGrid(params GridLength[] widths)
    {
        var row = new Grid { MinHeight = 36 };
        foreach (var w in widths) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return row;
    }

    private static void Place(Grid row, UIElement e, int column)
    {
        Grid.SetColumn(e, column);
        row.Children.Add(e);
    }

    /// <summary>A label on the left and anything on the right.</summary>
    private void AddRow(Panel host, string label, UIElement control)
    {
        var row = RowGrid(new GridLength(LabelWidth), new GridLength(1, GridUnitType.Star));
        Place(row, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, 0);
        if (control is FrameworkElement f) f.VerticalAlignment = VerticalAlignment.Center;
        Place(row, control, 1);
        host.Children.Add(row);
    }

    private Grid AddSlider(Panel host, string label, double min, double max, Func<double> get, Action<double> set,
        Func<double, string> show, List<Action> refresh = null) =>
        AddSliderWith(host, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, null, min, max, get, set, show, refresh);

    /// <summary>A label (or tick) on the left, an optional colour, a slider, and its value on the right.</summary>
    private Grid AddSliderWith(Panel host, FrameworkElement label, FrameworkElement extra, double min, double max, Func<double> get, Action<double> set,
        Func<double, string> show, List<Action> refresh)
    {
        var row = RowGrid(new GridLength(LabelWidth), GridLength.Auto, new GridLength(1, GridUnitType.Star), new GridLength(56));
        var slider = new Slider { Minimum = min, Maximum = max, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        slider.Value = get();
        var value = new TextBlock
        {
            Text = show(slider.Value),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        slider.ValueChanged += (_, _) =>
        {
            value.Text = show(slider.Value);
            if (!_loading) set(slider.Value);
        };
        refresh?.Add(() => slider.Value = get());

        Place(row, label, 0);
        if (extra != null)
        {
            extra.VerticalAlignment = VerticalAlignment.Center;
            Place(row, extra, 1);
        }
        Place(row, slider, 2);
        Place(row, value, 3);
        host.Children.Add(row);
        return row;
    }

    private void AddTick(Panel host, string label, Func<bool> get, Action<bool> set) => host.Children.Add(MakeTick(label, get, set));

    private CheckBox MakeTick(string label, Func<bool> get, Action<bool> set) => MakeBox("Check", label, get, set);
    private CheckBox MakeChip(string label, Func<bool> get, Action<bool> set) => MakeBox("Chip", label, get, set);

    private CheckBox MakeBox(string look, string label, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Style = Look(look), Content = label, IsChecked = get() };
        box.Click += (_, _) => set(box.IsChecked == true);
        return box;
    }

    private Button MakeButton(string label, Action act, string look)
    {
        var button = new Button { Style = Look(look), Content = label, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => act();
        return button;
    }

    private static ColorButton MakeColour(string name, Func<string> get, Action<string> set)
    {
        var button = new ColorButton { Value = get(), ToolTip = name };
        button.ColorChanged += c => set(c);
        return button;
    }
}
