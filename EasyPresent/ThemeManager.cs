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
        ("AppBg",         "#F3F4F6", "#1E1F24"),
        ("PanelBg",       "#FFFFFF", "#2A2C33"),
        ("PanelBorder",   "#D5D9E0", "#3C3F48"),
        ("SidebarBg",     "#EEF0F4", "#24262C"),
        ("ToolbarBg",     "#E9ECF1", "#2F3138"),
        ("TextPrimary",   "#1F2937", "#E5E7EB"),
        ("TextMuted",     "#6B7280", "#9CA3AF"),
        ("Accent",        "#3D5AFE", "#8AA0FF"),
        ("ControlBg",     "#E4E7EC", "#3A3D46"),
        ("ControlBorder", "#B8BEC8", "#555964"),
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
