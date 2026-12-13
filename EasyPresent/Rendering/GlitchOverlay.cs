using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

/// <summary>Scanlines, grain and vignette. Only drawn while the glitch effect is on.</summary>
public sealed class GlitchOverlay : FrameworkElement
{
    private static readonly BitmapSource NoiseTile = MakeNoise();

    private readonly StageState _s;
    private readonly GlitchEngine _e;
    private readonly TranslateTransform _noiseShift = new();
    private Brush _vignette, _scan, _noise;

    public GlitchOverlay(StageState s)
    {
        _s = s;
        _e = s.Glitch;
        IsHitTestVisible = false;
    }

    /// <summary>Call when sliders, colours, stage size or on/off state change.</summary>
    public void Rebuild()
    {
        var g = _s.GlitchSettings;
        double scan = g.Scanlines.Enabled ? g.Scanlines.Value / 100 : 0;
        double noise = g.Noise.Enabled ? g.Noise.Value / 100 : 0;
        double vig = g.Vignette.Enabled ? g.Vignette.Value / 100 : 0;

        _scan = null;
        if (scan > 0.02)
        {
            double step = _s.StageHeight > 900 ? 4 : 3;
            var line = new GeometryDrawing(
                new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * 0.52 * scan), 0, 0, 0)), null,
                new RectangleGeometry(new Rect(0, 0, 8, 1.5)));
            // An invisible full-size rectangle makes the tile exactly 8 × step.
            var tile = new DrawingGroup();
            tile.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 8, step))));
            tile.Children.Add(line);
            tile.Freeze();
            var brush = new DrawingBrush(tile)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 8, step),
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, 8, step),
                Stretch = Stretch.Fill,
            };
            brush.Freeze();
            _scan = brush;
        }

        _noise = null;
        if (noise > 0.02)
        {
            _noise = new ImageBrush(NoiseTile)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 256, 256),
                Stretch = Stretch.Fill,
                Opacity = noise * 0.14,
                Transform = _noiseShift, // moved a little every frame, so the grain "boils"
            };
        }

        _vignette = null;
        if (vig > 0.02)
        {
            var b = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.78,
                RadiusY = 0.78,
            };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.38));
            b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * 0.86 * vig), 0, 0, 0), 1.0));
            b.Freeze();
            _vignette = b;
        }

        InvalidateVisual();
    }

    public void OnFrame()
    {
        var f = _e.Frame;
        _noiseShift.X = f.NoiseX;
        _noiseShift.Y = f.NoiseY;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_e.IsRunning) return;
        var r = new Rect(0, 0, _s.StageWidth, _s.StageHeight);
        if (_vignette != null) dc.DrawRectangle(_vignette, null, r);
        if (_scan != null) dc.DrawRectangle(_scan, null, r);
        if (_noise != null) dc.DrawRectangle(_noise, null, r);
    }

    private static BitmapSource MakeNoise()
    {
        const int n = 256;
        var px = new byte[n * n * 4];
        var rng = new Random(12345);
        for (int i = 0; i < px.Length; i += 4)
        {
            int v = rng.Next(256);
            int a = rng.NextDouble() > 0.45 ? 190 : 40;
            px[i] = (byte)(v * a / 255);
            px[i + 1] = (byte)(v * a / 255);
            px[i + 2] = (byte)(v * a / 255);
            px[i + 3] = (byte)a;
        }
        var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Pbgra32, null, px, n * 4);
        bmp.Freeze();
        return bmp;
    }
}
