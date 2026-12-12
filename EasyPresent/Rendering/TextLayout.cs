using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace EasyPresent.Rendering;

public sealed class LaidOutText
{
    public FormattedText Text { get; init; }
    public Point Origin { get; init; }
    public double FontSize { get; init; }
}

/// <summary>Wraps, aligns and (optionally) shrinks text to fit the stage.</summary>
public static class TextLayout
{
    public static LaidOutText Layout(
        string text, string fontFamily, double fontSize, bool bold, bool italic,
        string hAlign, string vAlign, double margin, double lineSpacing, bool autoShrink,
        double stageW, double stageH, Brush fill, double pixelsPerDip,
        double padTop = 0, double padBottom = 0)
    {
        var family = new FontFamily(string.IsNullOrWhiteSpace(fontFamily) ? "Segoe UI" : fontFamily);
        var typeface = new Typeface(family,
            italic ? FontStyles.Italic : FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal,
            FontStretches.Normal);

        double maxW = Math.Max(50, stageW - 2 * margin);
        double maxH = Math.Max(50, stageH - 2 * margin - padTop - padBottom);
        double size = Math.Max(8, fontSize);
        var alignment = hAlign switch
        {
            "Left" => TextAlignment.Left,
            "Right" => TextAlignment.Right,
            _ => TextAlignment.Center,
        };
        if (pixelsPerDip <= 0) pixelsPerDip = 1;

        FormattedText ft;
        int guard = 0;
        while (true)
        {
            ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, size, fill, pixelsPerDip)
            {
                MaxTextWidth = maxW,
                TextAlignment = alignment,
                LineHeight = size * Math.Max(0.7, lineSpacing),
                Trimming = TextTrimming.None,
            };

            if (!autoShrink || size <= 14 || ++guard > 60) break;
            if (ft.Height <= maxH && ft.Width <= maxW + 1) break;
            size *= 0.94;
        }

        double y = vAlign switch
        {
            "Top" => margin + padTop,
            "Bottom" => stageH - margin - padBottom - ft.Height,
            _ => padTop + (stageH - padTop - padBottom - ft.Height) / 2,
        };

        return new LaidOutText { Text = ft, Origin = new Point(margin, y), FontSize = size };
    }

    public static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && ColorConverter.ConvertFromString(hex) is Color c) return c;
        }
        catch
        {
            // fall through
        }
        return fallback;
    }

    public static SolidColorBrush FrozenBrush(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    public static string ApplyCase(string text, bool upper) =>
        upper ? text.ToUpper(CultureInfo.CurrentCulture) : text;
}
