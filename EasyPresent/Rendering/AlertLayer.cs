using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

/// <summary>Draws the moving announcement. Only the place of the words changes from frame to frame, so it costs next to nothing.</summary>
public sealed class AlertLayer : Canvas
{
    private readonly AlertBar _bar;
    private readonly TextBlock _words = new() { TextWrapping = TextWrapping.NoWrap };

    public AlertLayer(AlertBar bar)
    {
        _bar = bar;
        IsHitTestVisible = false;
        ClipToBounds = true;

        var move = new TranslateTransform();
        BindingOperations.SetBinding(move, TranslateTransform.XProperty, new Binding("X") { Source = bar });
        _words.RenderTransform = move;
        Children.Add(_words);
        BindingOperations.SetBinding(this, OpacityProperty, new Binding("Shown") { Source = bar });
        Refresh();
    }

    public void Refresh()
    {
        if (!_bar.On && _bar.Shown < 0.01)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        if (!_bar.On) return; // fading away: leave the look alone

        var s = _bar.Settings;
        Height = _bar.Height;
        VerticalAlignment = _bar.AtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Background = TextLayout.FrozenBrush(TextLayout.ParseColor(s.BarColor, Color.FromRgb(0xC6, 0x28, 0x28)));
        _words.Text = _bar.Text;
        _words.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(s.FontFamily) ? "Segoe UI" : s.FontFamily);
        _words.FontWeight = s.Bold ? FontWeights.Bold : FontWeights.Normal;
        _words.FontSize = _bar.FontSize;
        _words.Foreground = TextLayout.FrozenBrush(TextLayout.ParseColor(s.TextColor, Colors.White));
        SetTop(_words, (_bar.Height - _bar.TextHeight) / 2);
        Visibility = Visibility.Visible;
    }
}
