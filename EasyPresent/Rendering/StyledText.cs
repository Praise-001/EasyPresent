using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

/// <summary>
/// Normal lyric text: font, size, colour, outline, shadow, 3×3 position.
/// The shape is built once per slide change; nothing is recomputed per frame.
/// </summary>
public sealed class StyledText : FrameworkElement
{
    private FormattedText _ft;
    private Geometry _geometry;
    private Pen _outline;
    private Brush _fill;
    private Point _origin;

    public StyledText()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public void Update(string text, TextStyleSettings s, double stageW, double stageH, double padTop = 0, double padBottom = 0)
    {
        _ft = null;
        _geometry = null;
        _outline = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            Effect = null;
            InvalidateVisual();
            return;
        }

        _fill = TextLayout.FrozenBrush(TextLayout.ParseColor(s.Color, Colors.White));
        double ppd = 1.0;
        try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { /* not in tree yet */ }

        var lay = TextLayout.Layout(TextLayout.ApplyCase(text, s.Uppercase), s.FontFamily, s.FontSize,
            s.Bold, s.Italic, s.HAlign, s.VAlign, s.Margin, s.LineSpacing, s.AutoShrink,
            stageW, stageH, _fill, ppd, padTop, padBottom);
        _ft = lay.Text;
        _origin = lay.Origin;

        if (s.OutlineOn && s.OutlineWidth > 0.1)
        {
            _geometry = _ft.BuildGeometry(_origin);
            _geometry.Freeze();
            // Stroke is drawn first, then the fill on top, so the outline sits outside the letters.
            _outline = new Pen(TextLayout.FrozenBrush(TextLayout.ParseColor(s.OutlineColor, Colors.Black)), s.OutlineWidth * 2)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            _outline.Freeze();
        }

        if (s.ShadowOn)
        {
            Effect = new DropShadowEffect
            {
                Color = TextLayout.ParseColor(s.ShadowColor, Colors.Black),
                BlurRadius = Math.Max(0, s.ShadowBlur),
                ShadowDepth = Math.Max(0, s.ShadowDepth),
                Direction = 300,
                Opacity = 0.9,
                RenderingBias = RenderingBias.Performance,
            };
        }
        else
        {
            Effect = null;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_ft == null) return;
        if (_geometry != null)
        {
            dc.DrawGeometry(null, _outline, _geometry);
            dc.DrawGeometry(_fill, null, _geometry);
        }
        else
        {
            dc.DrawText(_ft, _origin);
        }
    }
}
