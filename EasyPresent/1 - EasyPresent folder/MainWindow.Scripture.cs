using System.Windows;
using System.Windows.Controls;
using EasyPresent.Core;

namespace EasyPresent;

/// <summary>Whether a scripture setting needs the slides of the passage to be rebuilt.</summary>
public enum Rb { No, IfFlow, Yes }

// Settings tab, the scripture pages: the verse text and its reference are styled and placed separately.
public partial class MainWindow
{
    private static readonly (string Key, string Label)[] RefLocations =
    {
        ("Top", "Top of the screen"),
        ("Bottom", "Bottom of the screen"),
        ("BottomLast", "Bottom, on the last slide only"),
        ("Inline", "Under the verse, as its last line"),
    };

    private void BuildScripturePages()
    {
        var sc = _settings.Scripture;

        BuildTextSections(AddStylePage("Verse", "Verse text"), sc.Text, ScriptureChanged);

        // --- reference ---
        var refPage = AddStylePage("Reference", "Bible reference");
        var show = AddSection(refPage, "Reference");
        MirrorTick(show, "Show the reference (John 3:16)", BibleRefChk);
        MirrorTick(show, "Show the version (KJV)", BibleVersionChk);
        AddTick(show, "Shorten book names (Gen, Matt, 1 Cor)", () => sc.Abbreviate, v => { sc.Abbreviate = v; ScriptureChanged(Rb.Yes); });
        AddTick(show, "Show the whole passage on every slide (John 3:16-18)", () => sc.CompleteReference, v => { sc.CompleteReference = v; ScriptureChanged(Rb.Yes); });

        var where = new ComboBox
        {
            ItemsSource = RefLocations.Select(l => l.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(RefLocations, l => l.Key == sc.RefLocation)),
            Height = 32,
            MaxWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AddRow(show, "Place", where);
        var syncPosition = BuildTextSections(refPage, sc.Reference, ScriptureChanged);
        where.SelectionChanged += (_, _) =>
        {
            if (_loading || where.SelectedIndex < 0) return;
            string key = RefLocations[where.SelectedIndex].Key;
            sc.RefLocation = key;
            if (key == "Top") sc.Reference.VAlign = "Top";
            else if (key is "Bottom" or "BottomLast") sc.Reference.VAlign = "Bottom";
            syncPosition();
            ScriptureChanged(Rb.Yes);
        };

        // --- slides ---
        var slides = AddSection(AddStylePage("Verses on a slide"), "How a passage is laid out");
        MirrorTick(slides, "Show verse numbers", BibleNumbersChk);
        AddTick(slides, "Start each verse on a new line", () => sc.BreakOnVerse, v => { sc.BreakOnVerse = v; ScriptureChanged(Rb.Yes); });
        AddTick(slides, "Carry long verses over to more slides", () => sc.AutoFlow, v => { sc.AutoFlow = v; ScriptureChanged(Rb.Yes); });
        AddTick(slides, "Show only the reference, without the verse", () => sc.RefOnly, v => { sc.RefOnly = v; ScriptureChanged(Rb.Yes); });

        // --- transition and background ---
        AddTransitionSection(AddStylePage("Transition", "Scripture transition"), sc.Text, scripture: true);
        AddBackgroundPicker(AddSection(AddStylePage("Background", "Scripture background"), "Default background"), scripture: true);
    }

    /// <summary>A tick that shows the same switch as one in the Bible tab, so both always agree.</summary>
    private void MirrorTick(Panel host, string label, CheckBox target)
    {
        var tick = MakeTick(label, () => target.IsChecked == true, v =>
        {
            target.IsChecked = v;
            SaveBibleOptions();
        });
        target.Click += (_, _) => tick.IsChecked = target.IsChecked;
        host.Children.Add(tick);
    }

    private void ScriptureChanged(Rb rebuild = Rb.No)
    {
        if (_loading) return;
        _stage.NotifyStyleChanged();
        MarkSettingsDirty();
        if (rebuild == Rb.Yes || (rebuild == Rb.IfFlow && _settings.Scripture.AutoFlow)) ScheduleRebuild();
    }
}
