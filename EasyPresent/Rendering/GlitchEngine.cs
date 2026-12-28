using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

public struct Band
{
    public double Y0, Y1, Dx;
    public Band(double y0, double y1, double dx) { Y0 = y0; Y1 = y1; Dx = dx; }
}

public struct Bar
{
    public double Y, H;
    public Brush Brush;
}

/// <summary>Everything a view needs to draw one glitch frame. Computed once, shared by preview and projector.</summary>
public sealed class GlitchFrame
{
    public double Alpha = 1, Scale = 1, JitterX, JitterY;
    public double ShiftX, ShiftY;
    public bool ShowAberration;
    public readonly List<Band> Segments = new();
    public readonly List<Bar> Bars = new();
    public bool VhsLine;
    public double VhsLineY;
    public double NoiseX, NoiseY;
    public double VideoShakeX;
    public double GlowRadius;
}

/// <summary>
/// Native port of the glitch VFX generator: Glitch In/Out, Strobe, Scramble, Pulse and Static,
/// with RGB split, slice displacement, VHS tracking, scanlines, grain and vignette.
///
/// Performance design:
///  • The text is rendered to a bitmap only when the words change (or ~12×/s while scrambling).
///  • Each frame just moves/clips that bitmap — cheap GPU work, no per-pixel CPU loops.
///  • When glitch is off, this engine is completely stopped and costs nothing.
/// </summary>
public sealed class GlitchEngine
{
    private const string Glyphs = "#%&@01X/\\<>_[]{}*+=-!?";

    private readonly StageState _s;
    private readonly Random _rng = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Band> _bands = new();
    private readonly List<double> _points = new();

    private string _text = "";
    private string _renderedText;
    private bool _dirty = true, _colorsDirty = true, _running;
    private TimeSpan _lastRenderingTime;
    private double _lastStep = -1;
    private double _epoch; // animation start time: restarts on every new line so "glitch in" plays each time

    private byte[] _mask, _tintBuffer;
    private int _maskW, _maskH;
    private RenderTargetBitmap _rtb;

    public GlitchFrame Frame { get; } = new();
    public bool HasContent { get; private set; }
    public bool IsRunning => _running;
    public Rect BitmapRect { get; private set; }
    public double FontSize { get; private set; } = 100;
    public WriteableBitmap Primary { get; private set; }
    public WriteableBitmap Secondary { get; private set; }
    public WriteableBitmap Accent { get; private set; }
    public Color AccentColor { get; private set; } = Colors.HotPink;
    public Brush VhsLineBrush { get; } = TextLayout.FrozenBrush(Colors.White, 0.14);
    private Brush _secondaryBar, _accentBar;

    public double StageWidth => _s.StageWidth;
    public double StageHeight => _s.StageHeight;

    /// <summary>Raised once per screen refresh while running.</summary>
    public event Action FrameReady;
    public event Action RunningChanged;

    public GlitchEngine(StageState s) => _s = s;

    public void SetText(string text)
    {
        text ??= "";
        if (text != _text) _epoch = _clock.Elapsed.TotalSeconds;
        _text = text;
        _dirty = true;
    }

    public void Invalidate() => _dirty = true;

    /// <summary>Plays the "glitch in" animation again from the start.</summary>
    public void Restart()
    {
        _epoch = _clock.Elapsed.TotalSeconds;
        _dirty = true;
    }
    public void InvalidateColors() => _colorsDirty = true;

    public void SetRunning(bool run)
    {
        if (run == _running) return;
        _running = run;
        if (run)
        {
            _dirty = true;
            _lastStep = -1;
            _epoch = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnRendering;
        }
        else
        {
            CompositionTarget.Rendering -= OnRendering;
            Frame.VideoShakeX = 0;
        }
        RunningChanged?.Invoke();
    }

    private void OnRendering(object sender, EventArgs e)
    {
        if (e is RenderingEventArgs re)
        {
            if (re.RenderingTime == _lastRenderingTime) return; // Rendering can fire twice per frame
            _lastRenderingTime = re.RenderingTime;
        }

        double t = _clock.Elapsed.TotalSeconds;
        if (_lastStep >= 0 && t - _lastStep < 1.0 / 65) return; // cap at ~60 fps on 120/144 Hz screens
        _lastStep = t;

        try
        {
            Step(t);
            FrameReady?.Invoke();
        }
        catch (Exception ex)
        {
            Storage.Log("Glitch frame failed: " + ex);
            SetRunning(false);
        }
    }

    private double R() => _rng.NextDouble();

    private string BaseText() => TextLayout.ApplyCase(_text, _s.GlitchSettings.Uppercase || _s.Style.Uppercase);

    // =====================================================================
    // Per-frame animation (port of getAnimatedTextState + renderFrame)
    // =====================================================================
    private void Step(double t)
    {
        var g = _s.GlitchSettings;
        double W = _s.StageWidth, H = _s.StageHeight;
        double freqFactor = g.Freq.Enabled ? g.Freq.Value / 100 : 0.25;
        double tc = Math.Max(0, t - _epoch); // time since this line appeared

        string raw = BaseText();
        string display = raw;
        double alpha = 1, scale = 1, burst = 0, jx = 0, jy = 0;

        switch (g.Mode)
        {
            case "Strobe":
            {
                double beat = Math.Sin(t * 28) * Math.Cos(t * 11);
                alpha = beat < -0.35 ? 0.08 : 1.0;
                scale = beat > 0.5 ? 1.025 : 1.0;
                if (R() < 0.08 + freqFactor * 0.16)
                {
                    burst = 0.8;
                    jx = (R() - 0.5) * 20 * freqFactor;
                }
                break;
            }
            case "Scramble":
            {
                double c = g.AutoCycle ? tc % 4.2 : (tc < 1.1 ? tc : 1.1 + (tc - 1.1) % 2.0);
                double reveal;
                if (c < 1.1) { reveal = c / 1.1; burst = 0.45 * (1 - reveal); }
                else if (c < 3.1) { reveal = 1; if (R() < 0.03 + freqFactor * 0.1) burst = 0.5; }
                else if (c < 3.9) { reveal = 1 - (c - 3.1) / 0.8; burst = 0.55 * (1 - reveal); }
                else { reveal = 0; alpha = 0.25; }

                int lockCount = (int)Math.Floor(raw.Length * reveal);
                if (lockCount < raw.Length)
                {
                    var chars = raw.ToCharArray();
                    int tick = (int)Math.Floor(t * 12); // glyphs change 12×/s to keep CPU low
                    for (int i = lockCount; i < chars.Length; i++)
                    {
                        if (chars[i] == ' ' || chars[i] == '\n') continue;
                        chars[i] = Glyphs[(tick + i * 7) % Glyphs.Length];
                    }
                    display = new string(chars);
                }
                break;
            }
            case "Pulse":
            {
                double wave = Math.Sin(t * 2.6);
                scale = 1.0 + wave * 0.045;
                alpha = 0.88 + wave * 0.12;
                if (R() < freqFactor * 0.08)
                {
                    burst = 0.4;
                    jx = (R() - 0.5) * 10 * freqFactor;
                }
                break;
            }
            case "Static":
            {
                if (R() < freqFactor * 0.09)
                {
                    burst = 0.5;
                    jx = (R() - 0.5) * 12 * freqFactor;
                }
                break;
            }
            default: // GlitchInOut — 4.4 s cycle: glitch in → hold → glitch out → dark breath
            {
                double c = g.AutoCycle ? tc % 4.4 : (tc < 0.55 ? tc : 0.55 + (tc - 0.55) % 2.8);
                if (c < 0.55)
                {
                    double p = c / 0.55;
                    burst = 1 - p * 0.7;
                    alpha = R() < 0.28 ? 0.15 : Math.Min(1, p * 1.4);
                    scale = 1.14 - 0.14 * (1 - Math.Pow(1 - p, 3));
                    jx = (R() - 0.5) * 32 * (1 - p);
                    jy = (R() - 0.5) * 12 * (1 - p);
                }
                else if (c < 3.35)
                {
                    scale = 1.0 + Math.Sin(t * 2.2) * 0.008;
                    if (R() < 0.04 + freqFactor * 0.14)
                    {
                        burst = 0.55 + R() * 0.45;
                        jx = (R() - 0.5) * 18 * freqFactor;
                        jy = (R() - 0.5) * 6 * freqFactor;
                        if (R() < 0.2) alpha = 0.45;
                    }
                }
                else if (c < 3.90)
                {
                    double p = (c - 3.35) / 0.55;
                    burst = 0.35 + p * 0.65;
                    alpha = R() < 0.35 ? 0.05 : Math.Max(0, 1 - p * 1.3);
                    scale = 1.0 - p * 0.08;
                    jx = (R() - 0.5) * 40 * p;
                    jy = (R() - 0.5) * 14 * p;
                }
                else
                {
                    alpha = R() < 0.06 ? 0.18 : 0.0;
                    burst = 0.3;
                }
                break;
            }
        }

        if (_dirty || display != _renderedText) RenderMask(display);
        else if (_colorsDirty) Tint();

        double freq = g.Freq.Enabled ? g.Freq.Value / 100 : 0;
        double aber = g.Aberration.Enabled ? g.Aberration.Value / 100 : 0;
        double slice = g.Slice.Enabled ? g.Slice.Value / 100 : 0;
        double vig = g.Vignette.Enabled ? g.Vignette.Value / 100 : 0;

        bool glitching = burst > 0.1 || R() < freq * 0.22;
        double power = Math.Min(1.5, burst + (glitching ? freq * 0.85 : 0));

        var f = Frame;
        f.Alpha = alpha;
        f.Scale = scale;
        f.JitterX = jx;
        f.JitterY = jy;

        double baseShift = aber * (W * 0.018);
        double dynShift = glitching ? power * (W * 0.022) * (R() > 0.5 ? 1 : -0.6) : 0;
        f.ShiftX = baseShift + dynShift;
        f.ShiftY = aber * (H * 0.004) * Math.Sin(t * 9);
        f.ShowAberration = aber > 0.02 || glitching;

        // Slice displacement + colour bars
        _bands.Clear();
        f.Bars.Clear();
        if (slice > 0.02 && (glitching || slice > 0.65))
        {
            int n = (int)Math.Floor(3 + slice * 16 * Math.Max(0.35, power));
            double maxOffset = W * 0.085 * slice * Math.Max(0.3, power);
            for (int i = 0; i < n; i++)
            {
                double sy = Math.Floor(R() * H);
                double sh = Math.Floor(4 + R() * (H * 0.075));
                double dx = Math.Floor((R() - 0.5) * 2 * maxOffset);
                _bands.Add(new Band(sy, sy + sh, dx));
                if (R() < 0.25 * power)
                    f.Bars.Add(new Bar { Y = sy, H = Math.Min(4, sh), Brush = R() > 0.5 ? _secondaryBar : _accentBar });
            }
        }

        // VHS tracking: a rolling band of wavy rows
        f.VhsLine = g.VhsTracking;
        if (g.VhsTracking)
        {
            double bandY = (t * H * 0.28) % (H + 140) - 70;
            double bandH = Math.Floor(H * 0.08);
            for (double y = 0; y < bandH; y += 3)
            {
                double cy = Math.Floor(bandY + y);
                if (cy < 0 || cy >= H) continue;
                double wave = Math.Sin(y * 0.25 + t * 40) * (W * 0.022);
                _bands.Add(new Band(cy, cy + 3, wave));
            }
            f.VhsLineY = bandY + bandH * 0.5;
        }

        BuildSegments(H);

        f.NoiseX = -Math.Floor(R() * 256);
        f.NoiseY = -Math.Floor(R() * 256);
        f.VideoShakeX = g.ShakeVideo && glitching ? (R() - 0.5) * 14 * power : 0;
        f.GlowRadius = vig > 0.05 ? Math.Min(45, FontSize * (0.28 * vig + (glitching ? 0.18 : 0))) : 0;
    }

    /// <summary>Turns overlapping displacement bands into clean horizontal strips (last band wins).</summary>
    private void BuildSegments(double H)
    {
        var segs = Frame.Segments;
        segs.Clear();
        if (_bands.Count == 0)
        {
            segs.Add(new Band(0, H, 0));
            return;
        }

        _points.Clear();
        _points.Add(0);
        _points.Add(H);
        foreach (var b in _bands)
        {
            _points.Add(Math.Clamp(b.Y0, 0, H));
            _points.Add(Math.Clamp(b.Y1, 0, H));
        }
        _points.Sort();

        for (int i = 0; i < _points.Count - 1; i++)
        {
            double y0 = _points[i], y1 = _points[i + 1];
            if (y1 - y0 < 0.5) continue;
            double mid = (y0 + y1) / 2, dx = 0;
            foreach (var b in _bands)
                if (mid >= b.Y0 && mid < b.Y1) dx = b.Dx;

            if (segs.Count > 0)
            {
                var last = segs[^1];
                if (Math.Abs(last.Dx - dx) < 0.01 && Math.Abs(last.Y1 - y0) < 0.01)
                {
                    last.Y1 = y1;
                    segs[^1] = last;
                    continue;
                }
            }
            segs.Add(new Band(y0, y1, dx));
        }
    }

    // =====================================================================
    // Text bitmap (rendered only when the words change)
    // =====================================================================
    private void RenderMask(string display)
    {
        _renderedText = display;
        _dirty = false;

        double W = _s.StageWidth, H = _s.StageHeight;
        if (string.IsNullOrWhiteSpace(display))
        {
            HasContent = false;
            return;
        }

        var st = _s.Style;
        var g = _s.GlitchSettings;
        bool sameFont = string.IsNullOrWhiteSpace(g.FontFamily);
        string font = sameFont ? st.FontFamily : g.FontFamily;
        bool bold = sameFont ? st.Bold : !font.Equals("Impact", StringComparison.OrdinalIgnoreCase);
        double baseSize = Math.Min(W, H) * 0.145 * Math.Clamp(g.SizeScale, 0.3, 3);
        double margin = Math.Max(st.Margin, W * 0.06);

        var (padTop, padBottom) = _s.AlertSpace(margin);
        var lay = TextLayout.Layout(display, font, baseSize, bold, false, st.HAlign, st.VAlign,
            margin, 1.05, true, W, H, Brushes.White, 1.0, padTop, padBottom);
        FontSize = lay.FontSize;

        double pad = lay.FontSize * 0.35 + 8;
        double top = Math.Max(0, Math.Floor(lay.Origin.Y - pad));
        double bottom = Math.Min(H, Math.Ceiling(lay.Origin.Y + lay.Text.Height + pad));
        int pw = Math.Max(1, (int)Math.Ceiling(W));
        int ph = Math.Max(1, (int)(bottom - top));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawText(lay.Text, new Point(lay.Origin.X, lay.Origin.Y - top));

        if (_rtb == null || _rtb.PixelWidth != pw || _rtb.PixelHeight != ph)
            _rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        else
            _rtb.Clear();
        _rtb.Render(dv);

        int stride = pw * 4;
        int len = stride * ph;
        if (_mask == null || _mask.Length != len) _mask = new byte[len];
        _rtb.CopyPixels(_mask, stride, 0);
        _maskW = pw;
        _maskH = ph;
        BitmapRect = new Rect(0, top, pw, ph);

        if (Primary == null || Primary.PixelWidth != pw || Primary.PixelHeight != ph)
        {
            Primary = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32, null);
            Secondary = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32, null);
            Accent = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32, null);
        }

        Tint();
        HasContent = true;
    }

    /// <summary>Colours the white text mask into the three palette layers.</summary>
    private void Tint()
    {
        _colorsDirty = false;
        var g = _s.GlitchSettings;
        var secondary = TextLayout.ParseColor(g.Secondary, Color.FromRgb(0x00, 0xF5, 0xD4));
        var accent = TextLayout.ParseColor(g.Accent, Color.FromRgb(0xFF, 0x00, 0x6E));
        AccentColor = accent;
        _secondaryBar = TextLayout.FrozenBrush(secondary, 0.28);
        _accentBar = TextLayout.FrozenBrush(accent, 0.28);

        if (_mask == null || Primary == null) return;
        TintInto(Primary, TextLayout.ParseColor(g.Primary, Colors.White));
        TintInto(Secondary, secondary);
        TintInto(Accent, accent);
    }

    private void TintInto(WriteableBitmap target, Color c)
    {
        int len = _maskW * _maskH * 4;
        if (_tintBuffer == null || _tintBuffer.Length != len) _tintBuffer = new byte[len];
        var m = _mask;
        var o = _tintBuffer;
        int cb = c.B, cg = c.G, cr = c.R;
        for (int i = 0; i < len; i += 4)
        {
            int a = m[i + 3];
            if (a == 0)
            {
                o[i] = 0; o[i + 1] = 0; o[i + 2] = 0; o[i + 3] = 0;
                continue;
            }
            // premultiplied alpha
            o[i] = (byte)(cb * a / 255);
            o[i + 1] = (byte)(cg * a / 255);
            o[i + 2] = (byte)(cr * a / 255);
            o[i + 3] = (byte)a;
        }
        target.WritePixels(new Int32Rect(0, 0, _maskW, _maskH), o, _maskW * 4, 0);
    }
}
