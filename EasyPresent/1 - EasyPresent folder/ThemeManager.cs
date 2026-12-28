using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using EasyPresent.Core;

namespace EasyPresent;

/// <summary>
/// Light / Dark / System look for the control panel (the projector output is never affected).
/// Two things change together: the Windows "Fluent" look of buttons, lists and boxes (Microsoft's built-in
/// theme), and the app's own panel colours, which are the brushes at the top of App.xaml.
/// </summary>
public static class ThemeManager
{
    private static readonly (string Key, string Light, string Dark)[] Colours =
    {
        ("AppBg",        "#F1F3F7", "#15171C"),
        ("PanelBg",      "#FFFFFF", "#1E2127"),
        ("PanelBorder",  "#DCE0E8", "#30343D"),
        ("SidebarBg",    "#F7F8FB", "#1A1C22"),
        ("TextPrimary",  "#1B2330", "#E6E8EC"),
        ("TextMuted",    "#667085", "#98A0AE"),
        ("Accent",       "#3D5AFE", "#8AA0FF"),
        ("OnAccent",     "#FFFFFF", "#10142A"),
        ("AccentSoft",   "#E8ECFF", "#2A3152"),
        ("ControlBg",    "#FFFFFF", "#282C34"),
        ("ControlBorder","#C9CFDA", "#474D59"),
        ("Hover",        "#EEF1F6", "#2B2F38"),
        ("Live",         "#15803D", "#1F8A48"),
        ("LiveSoft",     "#E7F6EC", "#1B3325"),
        ("Danger",       "#C62828", "#D23F44"),
        ("Warn",         "#B45309", "#B8641B"),
    };

    private static string _mode = "Light";
    private static bool _fluentWorks = true;
    private static bool _hooked;

    public static string Mode => _mode;

    /// <summary>True when the dark colours are in use right now.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Applies "Light", "Dark" or "System". Safe to call at any time.</summary>
    public static void Apply(string mode)
    {
        _mode = mode is "Dark" or "System" ? mode : "Light";
        var app = Application.Current;
        if (app == null) return;

        try
        {
            if (_fluentWorks)
            {
                app.ThemeMode = _mode switch
                {
                    "Dark" => ThemeMode.Dark,
                    "System" => ThemeMode.System,
                    _ => ThemeMode.Light,
                };
            }
        }
        catch (Exception ex)
        {
            // Very old runtime: keep the classic look and stay light so nothing becomes unreadable.
            _fluentWorks = false;
            Storage.Log("Theme mode not available: " + ex.Message);
        }

        ApplyColours();

        if (!_hooked)
        {
            _hooked = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (_mode != "System" || e.Category != UserPreferenceCategory.General) return;
                Application.Current?.Dispatcher.BeginInvoke(new Action(ApplyColours));
            };
        }
    }

    private static void ApplyColours()
    {
        var app = Application.Current;
        if (app == null) return;

        bool dark = _fluentWorks && (_mode == "Dark" || (_mode == "System" && SystemPrefersDark()));
        IsDark = dark;

        foreach (var (key, light, darkHex) in Colours)
        {
            var c = (Color)ColorConverter.ConvertFromString(dark ? darkHex : light);
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            app.Resources[key] = brush;
        }
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }
}
