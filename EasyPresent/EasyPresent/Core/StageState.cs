using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using EasyPresent.Rendering;

namespace EasyPresent.Core;

/// <summary>An animatable 0..1 value shared by the preview and the projector, so both fade in perfect sync.</summary>
public sealed class FadeController : Animatable
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(FadeController), new PropertyMetadata(1.0));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new FadeController();
}

/// <summary>
/// The single source of truth for what is on screen. The preview and the projector window
/// are both just views of this object. Video is decoded ONCE and drawn in both places.
/// </summary>
public sealed class StageState
{
    public MediaPlayer Player { get; } = new();
    public FadeController Fade { get; } = new();
    public GlitchEngine Glitch { get; }

    public TextStyleSettings Style { get; }
    public ScriptureSettings Scripture { get; }
    public GlitchSettings GlitchSettings { get; }

    public string DisplayedText { get; private set; } = "";
    /// <summary>Bible reference shown by its own text layer (empty when there is none).</summary>
    public string DisplayedRef { get; private set; } = "";
    /// <summary>True while the text on screen is scripture (it then uses the scripture style, not the lyrics style).</summary>
    public bool IsScripture { get; private set; }
    public TextStyleSettings ActiveStyle => IsScripture ? Scripture.Text : Style;
    public bool TextVisible { get; private set; } = true;
    public bool GlitchEnabled { get; private set; }

    public bool Loop { get; set; } = true;
    public bool VideoFill { get; set; } = true;
    public string VideoPath { get; private set; }
    public bool HasVideo { get; private set; }

    /// <summary>A still picture used as the background instead of a video.</summary>
    public ImageSource Image { get; private set; }
    public bool HasImage => Image != null;
    public bool HasBackground => HasVideo || HasImage;

    /// <summary>A PDF / PowerPoint page covering the whole screen. While set, lyrics and glitch are hidden.</summary>
    public ImageSource Slide { get; private set; }
    public bool HasSlide => Slide != null;
    public event Action SlideChanged;
    public bool IsPlaying { get; private set; }

    /// <summary>
    /// The logo: a picture or video chosen by the user that covers the whole screen (like the Logo button
    /// in EasyWorship) while LogoActive is true. It has its own player so the background keeps its place.
    /// </summary>
    public MediaPlayer LogoPlayer { get; private set; }
    public ImageSource LogoImage { get; private set; }
    public bool LogoIsVideo { get; private set; }
    public string LogoPath { get; private set; }
    public bool LogoActive { get; private set; }
    public bool HasLogo => LogoImage != null || LogoIsVideo;
    public event Action LogoChanged;

    public double StageWidth { get; private set; } = 1920;
    public double StageHeight { get; private set; } = 1080;

    public event Action TextApplied;
    public event Action StyleChanged;
    public event Action GlitchModeChanged;
    public event Action GlitchSettingsChanged;
    public event Action VideoChanged;
    public event Action StageSizeChanged;
    public event Action<string> MediaError;

    private string _pendingText = "";
    private string _pendingRef = "";
    private bool _pendingScripture;
    private int _fadeSeq;

    public StageState(TextStyleSettings style, GlitchSettings glitch, ScriptureSettings scripture)
    {
        Style = style;
        Scripture = scripture;
        GlitchSettings = glitch;
        Glitch = new GlitchEngine(this);

        Player.ScrubbingEnabled = false;
        Player.MediaOpened += (_, _) => VideoChanged?.Invoke();
        Player.MediaEnded += (_, _) =>
        {
            if (Loop)
            {
                Player.Position = TimeSpan.Zero;
                Player.Play();
            }
            else
            {
                IsPlaying = false;
                VideoChanged?.Invoke();
            }
        };
        Player.MediaFailed += (_, e) =>
        {
            HasVideo = false;
            IsPlaying = false;
            VideoChanged?.Invoke();
            MediaError?.Invoke(DescribeFailure(VideoPath, e.ErrorException?.Message));
        };
    }

    /// <summary>
    /// A plain-words reason for a video that would not play. Windows only plays the formats it has codecs for:
    /// MP4 (H.264) always works, while WebM and MKV usually need a free add-on from the Microsoft Store.
    /// </summary>
    public static string DescribeFailure(string path, string detail)
    {
        string name = System.IO.Path.GetFileName(path ?? "");
        string ext = System.IO.Path.GetExtension(path ?? "").ToLowerInvariant();
        string why = ext == ".webm" || ext == ".mkv"
            ? "Windows needs a free add-on for this format. Install \"VP9 Video Extensions\" and \"Web Media Extensions\" from the Microsoft Store, then try again, or convert the video to MP4."
            : "The file may be damaged, or Windows may not have the codec for it. MP4 (H.264) videos always play.";
        return $"\"{name}\" could not be played. {why}" + (string.IsNullOrWhiteSpace(detail) ? "" : " (" + detail.Trim() + ")");
    }

    // ------------------------------------------------------------------ text

    /// <summary>Puts new text on screen (with a quick cross-fade if enabled).</summary>
    public void SetText(string text, string reference = "", bool scripture = false)
    {
        _pendingText = text ?? "";
        _pendingRef = reference ?? "";
        _pendingScripture = scripture;
        int seq = ++_fadeSeq;

        bool animate = Style.FadeOn && Style.FadeMs > 0 && TextVisible;
        if (!TextVisible)
        {
            ApplyText();
            return;
        }
        if (!animate)
        {
            ApplyText();
            SetFadeNow(1);
            return;
        }

        double outMs = Style.FadeMs * 0.4, inMs = Style.FadeMs * 0.6;
        if ((string.IsNullOrWhiteSpace(DisplayedText) && string.IsNullOrWhiteSpace(DisplayedRef)) || Fade.Value < 0.02)
        {
            // Nothing visible to fade out: just fade the new text in.
            SetFadeNow(0);
            ApplyText();
            AnimateFade(1, inMs, null);
            return;
        }

        AnimateFade(0, outMs, () =>
        {
            if (seq != _fadeSeq) return;
            ApplyText();
            AnimateFade(1, inMs, null);
        });
    }

    public void SetTextVisible(bool visible)
    {
        if (TextVisible == visible) return;
        TextVisible = visible;
        int seq = ++_fadeSeq;
        if (_pendingText != DisplayedText || _pendingRef != DisplayedRef || _pendingScripture != IsScripture) ApplyText();

        if (visible) UpdateEngineRunning();

        if (Style.FadeOn && Style.FadeMs > 0)
        {
            AnimateFade(visible ? 1 : 0, Style.FadeMs, () =>
            {
                if (seq == _fadeSeq) UpdateEngineRunning();
            });
        }
        else
        {
            SetFadeNow(visible ? 1 : 0);
            UpdateEngineRunning();
        }
    }

    private void ApplyText()
    {
        DisplayedText = _pendingText;
        DisplayedRef = _pendingRef;
        IsScripture = _pendingScripture;
        Glitch.SetText(DisplayedText);
        TextApplied?.Invoke();
        UpdateEngineRunning();
    }

    private void SetFadeNow(double v)
    {
        Fade.BeginAnimation(FadeController.ValueProperty, null);
        Fade.Value = v;
    }

    private void AnimateFade(double to, double ms, Action completed)
    {
        var from = Fade.Value;
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Math.Max(1, ms)))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop,
        };
        anim.Completed += (_, _) =>
        {
            Fade.Value = to;
            completed?.Invoke();
        };
        // Hold the end value as the base value once the animation stops.
        Fade.Value = to;
        Fade.BeginAnimation(FadeController.ValueProperty, anim);
    }

    // ------------------------------------------------------------------ style / glitch

    /// <summary>
    /// Space (top, bottom) kept free for the reference, so the verse never runs underneath it.
    /// Only used when the reference sits at the top or bottom of the screen.
    /// </summary>
    public (double Top, double Bottom) TextReserve() =>
        IsScripture ? ReserveFor(DisplayedRef) : (0, 0);

    public (double Top, double Bottom) ReserveFor(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return (0, 0);
        var r = Scripture.Reference;
        double lines = reference.Split('\n').Length;
        double need = Math.Max(0, r.Margin + r.FontSize * Math.Max(0.8, r.LineSpacing) * lines + 10 - Scripture.Text.Margin);
        return r.VAlign switch
        {
            "Top" => (need, 0),
            "Bottom" => (0, need),
            _ => (0, 0),
        };
    }

    public void NotifyStyleChanged()
    {
        StyleChanged?.Invoke();
        Glitch.Invalidate();
    }

    public void SetGlitchEnabled(bool on)
    {
        if (GlitchEnabled == on) return;
        GlitchEnabled = on;
        GlitchModeChanged?.Invoke();
        UpdateEngineRunning();
    }

    /// <param name="layoutChanged">True if font/size changed (needs re-render), false for colour-only changes.</param>
    public void NotifyGlitchSettingsChanged(bool layoutChanged)
    {
        if (layoutChanged) Glitch.Invalidate(); else Glitch.InvalidateColors();
        GlitchSettingsChanged?.Invoke();
    }

    public void ShowSlide(ImageSource page)
    {
        Slide = page;
        SlideChanged?.Invoke();
        UpdateEngineRunning();
    }

    public void ClearSlide()
    {
        if (Slide == null) return;
        Slide = null;
        SlideChanged?.Invoke();
        UpdateEngineRunning();
    }

    private void UpdateEngineRunning()
    {
        // Keep running while the text is still fading out so the glitch fades with it.
        Glitch.SetRunning(GlitchEnabled && !HasSlide && !LogoActive && !string.IsNullOrWhiteSpace(DisplayedText) && (TextVisible || Fade.Value > 0.02));
    }

    // ------------------------------------------------------------------ logo

    /// <summary>Chooses the logo (a picture or a video file). Pass null to remove it. Throws if a picture cannot be read.</summary>
    public void SetLogo(string path)
    {
        ImageSource image = null;
        bool isVideo = false;
        if (!string.IsNullOrWhiteSpace(path))
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (MediaItem.ImageExts.Contains(ext))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                image = bmp;
            }
            else
            {
                isVideo = true;
            }
        }

        StopLogoVideo();
        LogoImage = image;
        LogoIsVideo = isVideo;
        LogoPath = string.IsNullOrWhiteSpace(path) ? null : path;
        if (!HasLogo) LogoActive = false;
        if (LogoActive && LogoIsVideo) StartLogoVideo();
        UpdateEngineRunning();
        LogoChanged?.Invoke();
    }

    /// <summary>Shows or hides the logo. Returns false (and does nothing) when showing but no logo has been chosen.</summary>
    public bool SetLogoActive(bool on)
    {
        if (on && !HasLogo) return false;
        if (LogoActive == on) return true;
        LogoActive = on;
        if (on)
        {
            if (LogoIsVideo) StartLogoVideo();
        }
        else if (LogoIsVideo)
        {
            // Let the fade-out finish before the logo video is stopped.
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            t.Tick += (_, _) => { t.Stop(); if (!LogoActive) StopLogoVideo(); };
            t.Start();
        }
        UpdateEngineRunning();
        LogoChanged?.Invoke();
        return true;
    }

    private void StartLogoVideo()
    {
        if (LogoPath == null) return;
        if (LogoPlayer == null)
        {
            LogoPlayer = new MediaPlayer { ScrubbingEnabled = false, IsMuted = true };
            LogoPlayer.MediaOpened += (_, _) => LogoChanged?.Invoke();
            LogoPlayer.MediaEnded += (_, _) =>
            {
                LogoPlayer.Position = TimeSpan.Zero;
                LogoPlayer.Play();
            };
            LogoPlayer.MediaFailed += (_, e) =>
                MediaError?.Invoke(e.ErrorException?.Message ?? "The logo video could not be played.");
        }
        LogoPlayer.Open(new Uri(LogoPath, UriKind.Absolute));
        LogoPlayer.Play();
    }

    private void StopLogoVideo()
    {
        if (LogoPlayer == null) return;
        LogoPlayer.Stop();
        LogoPlayer.Close();
    }

    // ------------------------------------------------------------------ video

    public void PlayVideo(string path)
    {
        Image = null;
        VideoPath = path;
        HasVideo = true;
        Player.Open(new Uri(path, UriKind.Absolute));
        Player.Play();
        IsPlaying = true;
        VideoChanged?.Invoke();
    }

    /// <summary>Shows a picture as the background (throws if the file cannot be read as an image).</summary>
    public void ShowImage(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad; // read the whole file now so it can be moved or edited later
        bmp.EndInit();
        bmp.Freeze();

        Player.Stop();
        Player.Close();
        VideoPath = null;
        HasVideo = false;
        IsPlaying = false;
        Image = bmp;
        VideoChanged?.Invoke();
    }

    public void ClearVideo()
    {
        Player.Stop();
        Player.Close();
        Image = null;
        VideoPath = null;
        HasVideo = false;
        IsPlaying = false;
        VideoChanged?.Invoke();
    }

    public void TogglePlay()
    {
        if (!HasVideo) return;
        if (IsPlaying) Player.Pause(); else Player.Play();
        IsPlaying = !IsPlaying;
        VideoChanged?.Invoke();
    }

    public void SetVideoFill(bool fill)
    {
        VideoFill = fill;
        VideoChanged?.Invoke();
    }

    // ------------------------------------------------------------------ size

    public void SetStageSize(double width, double height)
    {
        width = Math.Round(Math.Clamp(width, 320, 7680));
        height = Math.Round(Math.Clamp(height, 240, 4320));
        if (Math.Abs(width - StageWidth) < 0.5 && Math.Abs(height - StageHeight) < 0.5) return;
        StageWidth = width;
        StageHeight = height;
        StageSizeChanged?.Invoke();
        Glitch.Invalidate();
    }
}
