using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace EasyPresent.Rendering;

/// <summary>Draws the current glitch frame: RGB-split copies of the text, sliced into displaced strips.</summary>
public sealed class GlitchTextLayer : FrameworkElement
{
    private readonly GlitchEngine _e;
    private readonly DropShadowEffect _glow = new()
    {
        ShadowDepth = 0,
        Opacity = 1,
        RenderingBias = RenderingBias.Performance,
    };

    public GlitchTextLayer(GlitchEngine engine)
    {
        _e = engine;
        IsHitTestVisible = false;
    }

    public void OnFrame()
    {
        var r = _e.IsRunning ? _e.Frame.GlowRadius : 0;
        if (r > 0.5)
        {
            _glow.Color = _e.AccentColor;
            _glow.BlurRadius = r;
            if (Effect == null) Effect = _glow;
        }
        else if (Effect != null)
        {
            Effect = null;
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_e.IsRunning || !_e.HasContent || _e.Primary == null) return;

        var f = _e.Frame;
        double W = _e.StageWidth;
        Rect r = _e.BitmapRect;

        if (f.Alpha > 0.01)
        {
            var scale = new ScaleTransform(f.Scale, f.Scale, r.X + r.Width / 2, r.Y + r.Height / 2);
            scale.Freeze();
            double extra = r.Height * 0.12 + 24; // room for jitter and scale-up
            double top = r.Top - extra, bottom = r.Bottom + extra;

            foreach (var seg in f.Segments)
            {
                double y0 = Math.Max(seg.Y0, top), y1 = Math.Min(seg.Y1, bottom);
                if (y1 <= y0) continue;

                dc.PushClip(new RectangleGeometry(new Rect(-W, y0, W * 3, y1 - y0)));
                dc.PushTransform(new TranslateTransform(f.JitterX + seg.Dx, f.JitterY));
                dc.PushTransform(scale);
                dc.PushOpacity(f.Alpha);

                if (f.ShowAberration)
                {
                    dc.PushOpacity(0.9);
                    dc.DrawImage(_e.Secondary, new Rect(r.X - f.ShiftX, r.Y - f.ShiftY, r.Width, r.Height));
                    dc.DrawImage(_e.Accent, new Rect(r.X + f.ShiftX, r.Y + f.ShiftY, r.Width, r.Height));
                    dc.Pop();
                }
                dc.DrawImage(_e.Primary, r);

                dc.Pop(); // opacity
                dc.Pop(); // scale
                dc.Pop(); // translate
                dc.Pop(); // clip
            }
        }

        foreach (var bar in f.Bars)
            if (bar.Brush != null)
                dc.DrawRectangle(bar.Brush, null, new Rect(0, bar.Y, W, bar.H));

        if (f.VhsLine)
            dc.DrawRectangle(_e.VhsLineBrush, null, new Rect(0, f.VhsLineY, W, 2));
    }
}
