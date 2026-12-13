using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EasyPresent;

/// <summary>
/// The welcome screen shown while the app opens. It is deliberately tiny: a few shapes and text,
/// animated only by opacity and transforms, which WPF runs without touching the busy UI thread.
/// </summary>
public partial class SplashWindow : Window
{
    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    public SplashWindow()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = v == null ? "" : $"Version {v.Major}.{v.Minor}.{v.Build}";
        Opacity = 0;
        Loaded += (_, _) => Play();
    }

    public void SetStatus(string text) => StatusText.Text = text;

    private static DoubleAnimation Anim(double from, double to, int delayMs, int ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        BeginTime = TimeSpan.FromMilliseconds(delayMs),
        EasingFunction = Out,
        FillBehavior = FillBehavior.HoldEnd,
    };

    private void Play()
    {
        BeginAnimation(OpacityProperty, Anim(0, 1, 0, 220));

        // The screen appears, then its three lines are written one after another.
        ScreenFrame.BeginAnimation(OpacityProperty, Anim(0, 1, 60, 320));
        var frameScale = (ScaleTransform)ScreenFrame.RenderTransform;
        frameScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0.82, 1, 60, 420));
        frameScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(0.82, 1, 60, 420));
        Stand.BeginAnimation(OpacityProperty, Anim(0, 1, 380, 300));

        int t = 260;
        foreach (var bar in new[] { Bar1, Bar2, Bar3 })
        {
            bar.BeginAnimation(OpacityProperty, Anim(0, 1, t, 120));
            ((ScaleTransform)bar.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0, 1, t, 380));
            t += 150;
        }

        // The name rises into place under it.
        WelcomeText.BeginAnimation(OpacityProperty, Anim(0, 1, 420, 380));
        ((TranslateTransform)WelcomeText.RenderTransform).BeginAnimation(TranslateTransform.YProperty, Anim(10, 0, 420, 380));
        WordText.BeginAnimation(OpacityProperty, Anim(0, 1, 540, 460));
        ((TranslateTransform)WordText.RenderTransform).BeginAnimation(TranslateTransform.YProperty, Anim(14, 0, 540, 460));
        ((ScaleTransform)UnderLine.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0, 1, 760, 500));

        // A thin light keeps moving along the bottom until the app is ready.
        var sweep = new DoubleAnimation(-120, 520, TimeSpan.FromMilliseconds(1100))
        {
            BeginTime = TimeSpan.FromMilliseconds(250),
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        ((TranslateTransform)Shimmer.RenderTransform).BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    /// <summary>Fades the welcome screen away and closes it.</summary>
    public void Dismiss()
    {
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = Out };
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}
