using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using EasyPresent.Rendering;

namespace EasyPresent.Core;

/// <summary>Where a piece of text is at one moment: how visible it is, how far it has moved, and its size.</summary>
public readonly record struct Pose(double Value, double X, double Y, double Scale)
{
    public static readonly Pose Shown = new(1, 0, 0, 1);
    public static readonly Pose Hidden = new(0, 0, 0, 1);
}

/// <summary>Animatable values shared by the preview and the projector, so both move in perfect sync.</summary>
public sealed class FadeController : Animatable
{
    private static DependencyProperty Register(string name, double start) =>
        DependencyProperty.Register(name, typeof(double), typeof(FadeController), new PropertyMetadata(start));

    public static readonly DependencyProperty ValueProperty = Register(nameof(Value), 1.0);
    public static readonly DependencyProperty XProperty = Register(nameof(X), 0.0);
    public static readonly DependencyProperty YProperty = Register(nameof(Y), 0.0);
    public static readonly DependencyProperty ScaleProperty = Register(nameof(Scale), 1.0);

    private int _run;

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double X { get => (double)GetValue(XProperty); set => SetValue(XProperty, value); }
    public double Y { get => (double)GetValue(YProperty); set => SetValue(YProperty, value); }
    public double Scale { get => (double)GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }

    public Pose Current => new(Value, X, Y, Scale);

    protected override Freezable CreateInstanceCore() => new FadeController();

    /// <summary>Jumps straight to a pose and stops anything that was moving.</summary>
    public void Set(Pose p)
    {
        _run++;
        Jump(ValueProperty, p.Value);
        Jump(XProperty, p.X);
        Jump(YProperty, p.Y);
        Jump(ScaleProperty, p.Scale);
    }

    /// <summary>Moves smoothly from wherever it is now. "done" is only called if nothing else was started meanwhile.</summary>
    public void Run(Pose to, double ms, IEasingFunction ease, Action done = null)
    {
        int run = ++_run;
        var from = Current;
        Move(XProperty, from.X, to.X, ms, ease);
        Move(YProperty, from.Y, to.Y, ms, ease);
        Move(ScaleProperty, from.Scale, to.Scale, ms, ease);

        var fade = Make(from.Value, to.Value, ms, ease);
        fade.Completed += (_, _) =>
        {
            if (run == _run) done?.Invoke();
        };
        Value = to.Value; // the value that stays once the animation stops
        BeginAnimation(ValueProperty, fade);
    }

    private void Jump(DependencyProperty p, double v)
    {
        BeginAnimation(p, null);
        SetValue(p, v);
    }

    private void Move(DependencyProperty p, double from, double to, double ms, IEasingFunction ease)
    {
        if (Math.Abs(from - to) < 0.0001)
        {
            Jump(p, to);
            return;
        }
        SetValue(p, to);
        BeginAnimation(p, Make(from, to, ms, ease));
    }

    private static DoubleAnimation Make(double from, double to, double ms, IEasingFunction ease) =>
        new(from, to, TimeSpan.FromMilliseconds(Math.Max(1, ms))) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
}

/// <summary>
/// The single source of truth for what is on screen. The preview and the projector window
/// are both just views of this object. Video is decoded ONCE and drawn in both places.
/// </summary>
public sealed class StageState
{
    public MediaPlayer Player { get; } = new();
    /// <summary>The words on the screen (and, while a transition runs, the words coming in).</summary>
    public FadeController Fade { get; } = new();
    /// <summary>The words going out, for transitions that show both at once.</summary>
    public FadeController Leaving { get; } = new();
    public string LeavingText { get; private set; } = "";
    public string LeavingRef { get; private set; } = "";
    public TextStyleSettings LeavingStyle { get; private set; }
    public (double Top, double Bottom) LeavingReserve { get; private set; }
    public event Action LeavingChanged;
    public GlitchEngine Glitch { get; }
    public AlertBar Alert { get; }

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

    private bool _loop = true;
    public bool Loop
    {
        get => _loop;
        set
        {
            _loop = value;
            Sent?.Invoke();
        }
    }
    public bool VideoFill { get; set; } = true;
    /// <summary>The file being played: the video itself, or the MP4 copy made of it.</summary>
    public string VideoPath { get; private set; }
    /// <summary>The video that was chosen.</summary>
    public string VideoSource { get; private set; }
    public bool HasVideo { get; private set; }
    /// <summary>True once Windows has opened the video, so that its position means something.</summary>
    public bool VideoReady { get; private set; }

    /// <summary>A still picture used as the background instead of a video.</summary>
    public ImageSource Image { get; private set; }
    public string ImagePath { get; private set; }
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

    // ------------------------------------------------------------------ for a second laptop (see MainWindow.Link.cs)
    /// <summary>The audience is about to see something different. Raised at once, before any fade has run, so a second laptop is not behind.</summary>
    public event Action Sent;
    /// <summary>Goes up each time words are put on the screen.</summary>
    public int TextNumber { get; private set; }
    public int LookNumber { get; private set; }
    public int GlitchNumber { get; private set; }
    /// <summary>The words that were asked for, even while the old ones are still fading out.</summary>
    public string WantedText => _pendingText;
    public string WantedRef => _pendingRef;
    public bool WantedScripture => _pendingScripture;
    public bool WentBack { get; private set; }

    // ------------------------------------------------------------------ fade to black
    /// <summary>True while the screen is faded to black. The sound fades out with it and comes back with it.</summary>
    public bool Blackout { get; private set; }
    /// <summary>How long the fade to black (and back) takes, in milliseconds.</summary>
    public int BlackMs { get; set; } = 800;
    public event Action BlackChanged;
    private double _savedVolume = -1;
    private System.Windows.Threading.DispatcherTimer _volTimer;

    public void SetBlackout(bool on)
    {
        if (Blackout == on) return;
        Blackout = on;
        FadeVolume(on);
        BlackChanged?.Invoke();
        Sent?.Invoke();
    }

    /// <summary>Sets the video volume. While the screen is black the new level is kept for when it comes back.</summary>
    public void SetVolume(double v)
    {
        if (Blackout || _savedVolume >= 0) _savedVolume = v;
        else Player.Volume = v;
    }

    private void FadeVolume(bool toSilent)
    {
        _volTimer?.Stop();
        if (toSilent && _savedVolume < 0) _savedVolume = Player.Volume;
        if (!toSilent && _savedVolume < 0) return;

        double from = Player.Volume;
        double to = toSilent ? 0 : _savedVolume;
        var start = DateTime.UtcNow;
        double ms = Math.Max(1, BlackMs);
        _volTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _volTimer.Tick += (_, _) =>
        {
            double t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / ms);
            Player.Volume = Math.Clamp(from + (to - from) * t, 0, 1);
            if (t < 1) return;
            _volTimer.Stop();
            if (!toSilent) _savedVolume = -1;
        };
        _volTimer.Start();
    }

    public double StageWidth { get; private set; } = 1920;
    public double StageHeight { get; private set; } = 1080;

    public event Action TextApplied;
    public event Action StyleChanged;
    public event Action GlitchModeChanged;
    public event Action GlitchSettingsChanged;
    public event Action VideoChanged;
    public event Action StageSizeChanged;
    public event Action<string> MediaError;

    /// <summary>
    /// A video Windows could not play: the window makes an MP4 copy of it and plays that.
    /// The second value asks for a complete re-encode, because a quick copy was tried and did not play either.
    /// </summary>
    public event Action<string, bool> ConvertRequested;
    public event Action<string> LogoConvertRequested;
    private readonly HashSet<string> _conversionTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _fullConversionTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _logoConversionTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Threading.DispatcherTimer _openWatch = new() { Interval = TimeSpan.FromSeconds(8) };

    public void RaiseMediaError(string message) => MediaError?.Invoke(message);

    private string _pendingText = "";
    private string _pendingRef = "";
    private bool _pendingScripture;
    private bool _fadingOut; // the old words are on their way out and the new ones have not appeared yet
    private static readonly IEasingFunction Smooth = MakeEase();

    private static IEasingFunction MakeEase()
    {
        var e = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        e.Freeze();
        return e;
    }

    public StageState(TextStyleSettings style, GlitchSettings glitch, ScriptureSettings scripture, AlertSettings alert)
    {
        Alert = new AlertBar(alert);
        Alert.Changed += OnAlertChanged;
        Style = style;
        Scripture = scripture;
        GlitchSettings = glitch;
        Glitch = new GlitchEngine(this);

        Player.ScrubbingEnabled = false;
        Leaving.Set(Pose.Hidden);
        Player.MediaOpened += (_, _) =>
        {
            _openWatch.Stop();
            if (HasVideo && !Player.HasVideo)
            {
                // Windows opened the file but can only play its sound (common with HEVC / H.265).
                Player.Close();
                OnVideoFailed(null);
                return;
            }
            VideoReady = HasVideo;
            VideoChanged?.Invoke();
        };
        _openWatch.Tick += (_, _) =>
        {
            // Neither opened nor refused: a file Windows does not know what to do with.
            _openWatch.Stop();
            if (!HasVideo || !VideoConverter.Available || VideoConverter.IsConvertedFile(VideoPath)) return;
            Player.Close();
            OnVideoFailed(null);
        };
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
                Sent?.Invoke();
            }
        };
        Player.MediaFailed += (_, e) => OnVideoFailed(e.ErrorException?.Message);
    }

    /// <summary>Windows cannot play the video: ask for an MP4 copy, and only complain when that is not possible either.</summary>
    private void OnVideoFailed(string detail)
    {
        _openWatch.Stop();
        if (!HasVideo) return; // late news about a video that has already been replaced
        HasVideo = false;
        IsPlaying = false;
        VideoChanged?.Invoke();
        Sent?.Invoke();

        string source = VideoSource;
        if (!string.IsNullOrEmpty(source) && VideoConverter.Available)
        {
            bool copyFailed = VideoConverter.IsConvertedFile(VideoPath);
            if (copyFailed ? _fullConversionTried.Add(source) : _conversionTried.Add(source))
            {
                ConvertRequested?.Invoke(source, copyFailed);
                return;
            }
        }
        MediaError?.Invoke(DescribeFailure(source, detail));
    }

    /// <summary>A plain-words reason for a video that would not play.</summary>
    public static string DescribeFailure(string path, string detail)
    {
        string name = System.IO.Path.GetFileName(path ?? "");
        string why = VideoConverter.Available
            ? "The file may be damaged or protected against copying."
            : "The video converter that comes with EasyPresent is missing. Install EasyPresent again, or use an MP4 video.";
        return $"\"{name}\" could not be played. {why}" + (string.IsNullOrWhiteSpace(detail) ? "" : " (" + detail.Trim() + ")");
    }

    // ------------------------------------------------------------------ text

    /// <summary>
    /// Puts new text on the screen, using the transition chosen for songs or for scripture.
    /// "back" reverses the direction of transitions that move.
    /// </summary>
    public void SetText(string text, string reference = "", bool scripture = false, bool back = false)
    {
        text ??= "";
        reference ??= "";
        bool already = TextVisible && !_fadingOut && Fade.Value > 0.99 &&
                       text == DisplayedText && reference == DisplayedRef && scripture == IsScripture;
        _pendingText = text;
        _pendingRef = reference;
        _pendingScripture = scripture;
        if (already) return;
        TextNumber++;
        WentBack = back;
        Sent?.Invoke();
        Change(back);
    }

    /// <summary>Plays the transition again on what is showing, so a new choice can be seen. False when there is nothing to show it on.</summary>
    public bool ReplayTransition(bool scripture)
    {
        if (!TextVisible || IsScripture != scripture || NothingShowing) return false;
        Change(false);
        return true;
    }

    private bool NothingShowing => string.IsNullOrWhiteSpace(DisplayedText) && string.IsNullOrWhiteSpace(DisplayedRef);

    private void Change(bool back)
    {
        _fadingOut = false;
        if (!TextVisible)
        {
            DropLeaving();
            ApplyText();
            return;
        }

        var style = _pendingScripture ? Scripture.Text : Style;
        string kind = Transitions.Of(style);
        double ms = Math.Clamp(style.FadeMs, 0, 10000);
        if (GlitchEnabled && Transitions.Overlaps(kind)) kind = "Fade"; // the glitch effect draws one set of words at a time

        if (kind == "Cut" || ms < 1)
        {
            DropLeaving();
            ApplyText();
            Fade.Set(Pose.Shown);
            return;
        }

        bool empty = NothingShowing || Fade.Value < 0.02;
        if (kind == "Fade")
        {
            DropLeaving();
            if (empty)
            {
                Fade.Set(Pose.Hidden);
                ApplyText();
                Fade.Run(Pose.Shown, ms * 0.6, Smooth);
                return;
            }
            _fadingOut = true;
            Fade.Run(Pose.Hidden, ms * 0.4, Smooth, () =>
            {
                _fadingOut = false;
                ApplyText();
                Fade.Run(Pose.Shown, ms * 0.6, Smooth);
            });
            return;
        }

        // The old words leave while the new ones arrive.
        if (empty)
        {
            DropLeaving();
        }
        else
        {
            LeavingText = DisplayedText;
            LeavingRef = DisplayedRef;
            LeavingStyle = ActiveStyle;
            LeavingReserve = TextReserve();
            Leaving.Set(Fade.Current);
            LeavingChanged?.Invoke();
            Leaving.Run(OutPose(kind, back), ms, Smooth, DropLeaving);
        }
        ApplyText();
        Fade.Set(InPose(kind, back));
        Fade.Run(Pose.Shown, ms, Smooth);
    }

    private Pose InPose(string kind, bool back)
    {
        double way = back ? -1 : 1;
        return kind switch
        {
            "Slide" => new Pose(0, way * StageWidth * 0.12, 0, 1),
            "Push" => new Pose(1, way * StageWidth, 0, 1),
            "Rise" => new Pose(0, 0, way * StageHeight * 0.08, 1),
            "Zoom" => new Pose(0, 0, 0, 0.9),
            _ => Pose.Hidden,
        };
    }

    private Pose OutPose(string kind, bool back)
    {
        double way = back ? -1 : 1;
        return kind switch
        {
            "Slide" => new Pose(0, -way * StageWidth * 0.12, 0, 1),
            "Push" => new Pose(1, -way * StageWidth, 0, 1),
            "Rise" => new Pose(0, 0, -way * StageHeight * 0.08, 1),
            "Zoom" => new Pose(0, 0, 0, 1.06),
            _ => Pose.Hidden,
        };
    }

    private void DropLeaving()
    {
        Leaving.Set(Pose.Hidden);
        if (LeavingText.Length == 0 && LeavingRef.Length == 0) return;
        LeavingText = "";
        LeavingRef = "";
        LeavingChanged?.Invoke();
    }

    public void SetTextVisible(bool visible)
    {
        if (TextVisible == visible) return;
        TextVisible = visible;
        Sent?.Invoke();
        _fadingOut = false;
        DropLeaving();
        if (_pendingText != DisplayedText || _pendingRef != DisplayedRef || _pendingScripture != IsScripture) ApplyText();

        if (visible) UpdateEngineRunning();

        var pose = visible ? Pose.Shown : Pose.Hidden;
        var style = ActiveStyle;
        if (Transitions.Of(style) != "Cut" && style.FadeMs >= 1)
        {
            Fade.Run(pose, style.FadeMs, Smooth, UpdateEngineRunning);
        }
        else
        {
            Fade.Set(pose);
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

    // ------------------------------------------------------------------ style / glitch

    /// <summary>
    /// Space (top, bottom) kept free for the reference, so the verse never runs underneath it.
    /// Only used when the reference sits at the top or bottom of the screen.
    /// </summary>
    public (double Top, double Bottom) TextReserve()
    {
        var bar = AlertSpace(ActiveStyle.Margin);
        if (!IsScripture) return bar;
        var r = ReserveFor(DisplayedRef);
        return (Math.Max(bar.Top, r.Top), Math.Max(bar.Bottom, r.Bottom));
    }

    public (double Top, double Bottom) ReserveFor(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return (0, 0);
        var r = Scripture.Reference;
        var bar = AlertSpace(r.Margin);
        double lines = reference.Split('\n').Length;
        double need = r.Margin + r.FontSize * Math.Max(0.8, r.LineSpacing) * lines + 10 - Scripture.Text.Margin;
        return r.VAlign switch
        {
            "Top" => (Math.Max(0, need + bar.Top), 0),
            "Bottom" => (0, Math.Max(0, need + bar.Bottom)),
            _ => (0, 0),
        };
    }

    /// <summary>
    /// Extra room (top, bottom) that words with this edge margin need to stay clear of the announcement bar.
    /// Usually nothing, because the margin is already wider than the bar, so the words do not jump when it appears.
    /// </summary>
    public (double Top, double Bottom) AlertSpace(double margin)
    {
        if (!Alert.On) return (0, 0);
        double need = Math.Max(0, Alert.Height + StageHeight * 0.012 - margin);
        return Alert.AtTop ? (need, 0) : (0, need);
    }

    private (bool On, bool Top, double Height) _alertPlace;

    private void OnAlertChanged()
    {
        Sent?.Invoke();
        var now = Alert.On ? (true, Alert.AtTop, Alert.Height) : (false, false, 0.0);
        if (now == _alertPlace) return; // only the colour, speed or words changed: nothing has to make room
        _alertPlace = now;
        NotifyStyleChanged();
    }

    public void NotifyStyleChanged()
    {
        LookNumber++;
        Sent?.Invoke();
        StyleChanged?.Invoke();
        Glitch.Invalidate();
    }

    public void SetGlitchEnabled(bool on)
    {
        if (GlitchEnabled == on) return;
        GlitchEnabled = on;
        Sent?.Invoke();
        GlitchModeChanged?.Invoke();
        UpdateEngineRunning();
    }

    /// <param name="layoutChanged">True if font/size changed (needs re-render), false for colour-only changes.</param>
    public void NotifyGlitchSettingsChanged(bool layoutChanged)
    {
        GlitchNumber++;
        Sent?.Invoke();
        if (layoutChanged) Glitch.Invalidate(); else Glitch.InvalidateColors();
        GlitchSettingsChanged?.Invoke();
    }

    public void ShowSlide(ImageSource page)
    {
        Slide = page;
        Sent?.Invoke();
        SlideChanged?.Invoke();
        UpdateEngineRunning();
    }

    public void ClearSlide()
    {
        if (Slide == null) return;
        Slide = null;
        Sent?.Invoke();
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
        Sent?.Invoke();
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
        Sent?.Invoke();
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
            LogoPlayer.MediaOpened += (_, _) =>
            {
                if (LogoIsVideo && !LogoPlayer.HasVideo) OnLogoFailed(null);
                else LogoChanged?.Invoke();
            };
            LogoPlayer.MediaEnded += (_, _) =>
            {
                LogoPlayer.Position = TimeSpan.Zero;
                LogoPlayer.Play();
            };
            LogoPlayer.MediaFailed += (_, e) => OnLogoFailed(e.ErrorException?.Message);
        }
        LogoPlayer.Open(new Uri(VideoConverter.Cached(LogoPath) ?? LogoPath, UriKind.Absolute));
        LogoPlayer.Play();
    }

    private void OnLogoFailed(string detail)
    {
        if (LogoPath == null) return;
        if (VideoConverter.Available && VideoConverter.Cached(LogoPath) == null && _logoConversionTried.Add(LogoPath))
        {
            LogoConvertRequested?.Invoke(LogoPath);
            return;
        }
        MediaError?.Invoke(DescribeFailure(LogoPath, detail));
    }

    /// <summary>The MP4 copy of the logo video is ready: start it if the logo is on the screen.</summary>
    public void LogoCopyReady(string path)
    {
        if (LogoActive && LogoIsVideo && string.Equals(path, LogoPath, StringComparison.OrdinalIgnoreCase)) StartLogoVideo();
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
        // When an MP4 copy has been made of this video, that is what plays.
        string play = VideoConverter.IsConvertedFile(path) ? path : VideoConverter.Cached(path) ?? path;

        Image = null;
        ImagePath = null;
        VideoSource = path;
        VideoPath = play;
        HasVideo = true;
        VideoReady = false;
        _openWatch.Stop();
        _openWatch.Start();
        Player.Open(new Uri(play, UriKind.Absolute));
        Player.Play();
        IsPlaying = true;
        VideoChanged?.Invoke();
        Sent?.Invoke();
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
        VideoSource = null;
        _openWatch.Stop();
        HasVideo = false;
        IsPlaying = false;
        Image = bmp;
        ImagePath = path;
        VideoChanged?.Invoke();
        Sent?.Invoke();
    }

    public void ClearVideo()
    {
        Player.Stop();
        Player.Close();
        Image = null;
        ImagePath = null;
        VideoPath = null;
        VideoSource = null;
        _openWatch.Stop();
        HasVideo = false;
        IsPlaying = false;
        VideoChanged?.Invoke();
        Sent?.Invoke();
    }

    public void TogglePlay()
    {
        if (!HasVideo) return;
        if (IsPlaying) Player.Pause(); else Player.Play();
        IsPlaying = !IsPlaying;
        VideoChanged?.Invoke();
        Sent?.Invoke();
    }

    public void SetVideoFill(bool fill)
    {
        VideoFill = fill;
        VideoChanged?.Invoke();
        Sent?.Invoke();
    }

    // ------------------------------------------------------------------ size

    public void SetStageSize(double width, double height)
    {
        width = Math.Round(Math.Clamp(width, 320, 7680));
        height = Math.Round(Math.Clamp(height, 240, 4320));
        if (Math.Abs(width - StageWidth) < 0.5 && Math.Abs(height - StageHeight) < 0.5) return;
        StageWidth = width;
        StageHeight = height;
        Alert.SetStage(width, height);
        StageSizeChanged?.Invoke();
        Sent?.Invoke();
        Glitch.Invalidate();
    }
}
