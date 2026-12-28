using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EasyPresent.Rendering;

namespace EasyPresent;

/// <summary>A small colour swatch. Click it to pick from preset colours or type a hex code like #FFCC00.</summary>
public sealed class ColorButton : Button
{
    private static readonly string[] Presets =
    {
        "#FFFFFF", "#F8FAFC", "#FFF1B8", "#FFD54A", "#FFA726", "#FF7043", "#FF3B30", "#FF006E",
        "#E040FB", "#B388FF", "#7C4DFF", "#448AFF", "#40C4FF", "#00F5D4", "#69F0AE", "#39FF14",
        "#C6FF00", "#BDBDBD", "#757575", "#424242", "#212121", "#000000", "#07080F", "#0B0406",
    };

    private readonly Border _swatch = new() { Width = 34, Height = 16, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
    private readonly Popup _popup = new() { StaysOpen = false, Placement = PlacementMode.Bottom };
    private readonly TextBox _hex = new() { Width = 86, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    private string _value = "#FFFFFF";

    public event Action<string> ColorChanged;

    public string Value
    {
        get => _value;
        set
        {
            _value = Normalize(value) ?? _value;
            _swatch.Background = TextLayout.FrozenBrush(TextLayout.ParseColor(_value, Colors.White));
            _hex.Text = _value;
        }
    }

    public ColorButton()
    {
        Content = _swatch;
        SetResourceReference(StyleProperty, "Btn"); // the same shape as every other button
        Padding = new Thickness(6, 0, 6, 0);
        Margin = new Thickness(0, 2, 6, 2);
        Value = "#FFFFFF";

        var wrap = new WrapPanel { Width = 8 * 26 };
        foreach (var hex in Presets)
        {
            var color = hex;
            var b = new Button
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(2),
                Background = TextLayout.FrozenBrush(TextLayout.ParseColor(color, Colors.White)),
                ToolTip = color,
            };
            b.Click += (_, _) => { Pick(color); _popup.IsOpen = false; };
            wrap.Children.Add(b);
        }

        var hint = new TextBlock { Text = "Or type a hex code and press Enter", FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
        _hex.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            Pick(_hex.Text);
            _popup.IsOpen = false;
        };

        var stack = new StackPanel { Margin = new Thickness(8) };
        stack.Children.Add(wrap);
        stack.Children.Add(_hex);
        stack.Children.Add(hint);

        var frame = new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        _hex.SetResourceReference(TextBox.ForegroundProperty, "TextPrimary");
        _popup.Child = frame;
        _popup.PlacementTarget = this;

        Click += (_, _) => _popup.IsOpen = true;
    }

    private void Pick(string hex)
    {
        var n = Normalize(hex);
        if (n == null) return;
        Value = n;
        ColorChanged?.Invoke(_value);
    }

    private static string Normalize(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "#FFFFFF";
        hex = hex.Trim();
        if (!hex.StartsWith('#')) hex = "#" + hex;
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch
        {
            return null;
        }
    }
}
