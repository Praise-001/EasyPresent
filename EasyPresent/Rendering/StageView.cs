using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Shapes;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

/// <summary>
/// One complete picture of the output: background, video, lyrics (normal or glitch) and overlays.
/// It has a fixed size equal to the projector's pixel size and is scaled to fit by a Viewbox,
/// so the preview and the projector always look identical.
/// </summary>
public sealed class StageView : Grid
{
    private readonly StageState _s;
    private readonly Rectangle _bg = new();
    private readonly Grid _videoHost = new();
    private readonly VideoSurface _video;
    private readonly StyledText _text = new();
    private readonly StyledText _ref = new();
    private readonly GlitchTextLayer _glitch;
    private readonly GlitchOverlay _overlay;
    private readonly TranslateTransform _shake = new();
    private readonly Grid _slideHost = new() { Background = Brushes.Black, Visibility = Visibility.Collapsed };
    private readonly Image _slide = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };
    // The logo covers everything else (lyrics, slides, glitch) while it is on.
    private readonly Grid _logoHost = new() { Background = Brushes.Black, Visibility = Visibility.Collapsed, Opacity = 0, IsHitTestVisible = false };
    private readonly LogoSurface _logo;
    private double _logoTarget;

    public StageView(StageState s)
    {
        _s = s;
        _video = new VideoSurface(s);
        _glitch = new GlitchTextLayer(s.Glitch);
        _overlay = new GlitchOverlay(s);
        _logo = new LogoSurface(s);

        Background = Brushes.Black;
        ClipToBounds = true;
        SnapsToDevicePixels = false;

        _videoHost.RenderTransform = _shake;
        _videoHost.Children.Add(_video);

        Children.Add(_bg);
        Children.Add(_videoHost);
        Children.Add(_text);
        Children.Add(_ref);
        Children.Add(_glitch);
        Children.Add(_overlay);

        // Presentation pages: fitted inside the screen with their own proportions (never stretched).
        RenderOptions.SetBitmapScalingMode(_slide, BitmapScalingMode.HighQuality);
        _slideHost.Children.Add(_slide);
        Children.Add(_slideHost);

        _logoHost.Children.Add(_logo);
        Children.Add(_logoHost);
        if (s.LogoActive)
        {
            _logoTarget = 1;
            _logoHost.Opacity = 1;
            _logoHost.Visibility = Visibility.Visible;
        }

        // Everything that carries text fades together with the shared fade value.
        foreach (UIElement e in new UIElement[] { _text, _ref, _glitch, _overlay })
            BindingOperations.SetBinding(e, OpacityProperty, new Binding("Value") { Source = s.Fade });

        ApplySize();
        RefreshMode();
        RefreshBackground();
        RefreshText();
        _overlay.Rebuild();

        s.SlideChanged += OnSlideChanged;
        s.LogoChanged += OnLogoChanged;
        s.TextApplied += RefreshText;
        s.StyleChanged += RefreshText;
        s.StageSizeChanged += OnStageSize;
        s.VideoChanged += OnVideoChanged;
        s.GlitchModeChanged += OnGlitchMode;
        s.GlitchSettingsChanged += OnGlitchSettings;
        s.Glitch.FrameReady += OnFrame;
        s.Glitch.RunningChanged += OnRunning;
    }

    /// <summary>Stops listening (call when the window showing this view is closed).</summary>
    public void Detach()
    {
        _s.SlideChanged -= OnSlideChanged;
        _s.LogoChanged -= OnLogoChanged;
        _s.TextApplied -= RefreshText;
        _s.StyleChanged -= RefreshText;
        _s.StageSizeChanged -= OnStageSize;
        _s.VideoChanged -= OnVideoChanged;
        _s.GlitchModeChanged -= OnGlitchMode;
        _s.GlitchSettingsChanged -= OnGlitchSettings;
        _s.Glitch.FrameReady -= OnFrame;
        _s.Glitch.RunningChanged -= OnRunning;
    }

    private void OnSlideChanged()
    {
        _slide.Source = _s.Slide;
        _slideHost.Visibility = _s.HasSlide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLogoChanged()
    {
        _logo.InvalidateVisual();

        double target = _s.LogoActive ? 1 : 0;
        if (Math.Abs(target - _logoTarget) < 0.5) return; // only the picture changed, not on / off
        _logoTarget = target;

        double from = _logoHost.Opacity;
        if (target > 0) _logoHost.Visibility = Visibility.Visible;
        _logoHost.Opacity = target;
        var fade = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(300)) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            if (_logoTarget < 0.5) _logoHost.Visibility = Visibility.Collapsed;
        };
        _logoHost.BeginAnimation(OpacityProperty, fade);
    }

    private void ApplySize()
    {
        Width = _s.StageWidth;
        Height = _s.StageHeight;
    }

    private void OnStageSize()
    {
        ApplySize();
        RefreshText();
        RefreshBackground();
        _video.InvalidateVisual();
        _overlay.Rebuild();
    }

    private void OnVideoChanged()
    {
        _video.InvalidateVisual();
        RefreshBackground();
    }

    private void OnGlitchMode()
    {
        RefreshMode();
        RefreshBackground();
        _overlay.Rebuild();
    }

    private void OnGlitchSettings()
    {
        RefreshBackground();
        _overlay.Rebuild();
    }

    private void RefreshMode()
    {
        // The glitch engine replaces the normal text while it is on.
        _text.Visibility = _s.GlitchEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshText()
    {
        var (top, bottom) = _s.TextReserve();
        _text.Update(_s.DisplayedText, _s.ActiveStyle, _s.StageWidth, _s.StageHeight, top, bottom);
        _ref.Update(_s.DisplayedRef, _s.Scripture.Reference, _s.StageWidth, _s.StageHeight);
        RefreshMode();
    }

    private void RefreshBackground()
    {
        var g = _s.GlitchSettings;
        if (_s.GlitchEnabled && !_s.HasBackground)
        {
            // No video: draw the dark glowing backdrop from the glitch generator.
            var bg = TextLayout.ParseColor(g.Bg, Color.FromRgb(7, 8, 15));
            var sec = TextLayout.ParseColor(g.Secondary, Colors.Cyan);
            var acc = TextLayout.ParseColor(g.Accent, Colors.HotPink);
            var b = new RadialGradientBrush { Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5), RadiusX = 0.7, RadiusY = 0.7 };
            b.GradientStops.Add(new GradientStop(Lerp(bg, acc, 0.16), 0));
            b.GradientStops.Add(new GradientStop(Lerp(bg, sec, 0.06), 0.5));
            b.GradientStops.Add(new GradientStop(bg, 1));
            b.Freeze();
            _bg.Fill = b;
        }
        else
        {
            _bg.Fill = Brushes.Black;
        }
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private void OnFrame()
    {
        _glitch.OnFrame();
        _overlay.OnFrame();
        _shake.X = _s.Glitch.Frame.VideoShakeX;
    }

    private void OnRunning()
    {
        _shake.X = 0;
        _glitch.OnFrame();
        _overlay.Rebuild();
        RefreshBackground();
    }
}
