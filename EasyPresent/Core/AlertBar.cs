using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EasyPresent.Core;

/// <summary>
/// The moving announcement: a coloured bar at the top or bottom of the screen with words that travel across it,
/// while the song, scripture or page stays on. The position is shared, so the preview and the projector always match.
/// </summary>
public sealed class AlertBar : Animatable
{
    public static readonly DependencyProperty XProperty =
        DependencyProperty.Register(nameof(X), typeof(double), typeof(AlertBar), new PropertyMetadata(0.0));
    public static readonly DependencyProperty ShownProperty =
        DependencyProperty.Register(nameof(Shown), typeof(double), typeof(AlertBar), new PropertyMetadata(0.0));

    private double _stageW = 1920, _stageH = 1080, _textWidth;
    private int _run;

    public AlertBar(AlertSettings settings) => Settings = settings;

    public AlertSettings Settings { get; }
    public bool On { get; private set; }
    public string Text { get; private set; } = "";
    public double TextHeight { get; private set; }
    /// <summary>Goes up each time an announcement is started.</summary>
    public int Number { get; private set; }

    /// <summary>Left edge of the words, in stage pixels.</summary>
    public double X { get => (double)GetValue(XProperty); set => SetValue(XProperty, value); }
    /// <summary>0 (away) to 1 (fully there).</summary>
    public double Shown { get => (double)GetValue(ShownProperty); set => SetValue(ShownProperty, value); }

    public bool AtTop => Settings.Place == "Top";
    public double Height => Math.Round(_stageH * Math.Clamp(Settings.Size, 4, 16) / 100);
    public double FontSize => Math.Max(8, Height * 0.54);

    /// <summary>On, off, or a different look.</summary>
    public new event Action Changed;
    /// <summary>It went away by itself after the chosen number of times.</summary>
    public event Action Finished;

    protected override Freezable CreateInstanceCore() => new AlertBar(new AlertSettings());

    public void Show(string text)
    {
        Text = string.Join("     •     ", (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (Text.Length == 0) return;
        On = true;
        Number++;
        Move(0);
        FadeTo(1, null);
        Changed?.Invoke();
    }

    public void Hide()
    {
        if (!On) return;
        On = false;
        int run = ++_run;
        FadeTo(0, () =>
        {
            if (run != _run) return; // it was started again meanwhile
            BeginAnimation(XProperty, null);
            Changed?.Invoke();
        });
        Changed?.Invoke();
    }

    /// <summary>Uses new settings straight away. The words carry on from where they are.</summary>
    public void Refresh()
    {
        if (On)
        {
            double way = _stageW + _textWidth;
            Move(way > 0 ? Math.Clamp((_stageW - X) / way, 0, 0.99) : 0);
        }
        Changed?.Invoke();
    }

    public void SetStage(double width, double height)
    {
        double done = On ? Math.Clamp((_stageW - X) / Math.Max(1, _stageW + _textWidth), 0, 0.99) : 0;
        _stageW = width;
        _stageH = height;
        if (On) Move(done);
        Changed?.Invoke();
    }

    private void Move(double done)
    {
        var face = new Typeface(new FontFamily(string.IsNullOrWhiteSpace(Settings.FontFamily) ? "Segoe UI" : Settings.FontFamily),
            FontStyles.Normal, Settings.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var measured = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, FontSize, Brushes.White, 1.0);
        _textWidth = measured.WidthIncludingTrailingWhitespace;
        TextHeight = measured.Height;

        // Speed 1 to 10. The time grows with the length of the words, so long announcements move no faster than short ones.
        double perSecond = Math.Clamp(Settings.Speed, 1, 10) * 40 * _stageW / 1920;
        double seconds = (_stageW + _textWidth) / perSecond;
        int run = ++_run;
        var travel = new DoubleAnimation(_stageW, -_textWidth, TimeSpan.FromSeconds(seconds))
        {
            BeginTime = TimeSpan.FromSeconds(-seconds * done), // a start in the past: carry on from here
            RepeatBehavior = Settings.Times > 0 ? new RepeatBehavior(Settings.Times) : RepeatBehavior.Forever,
        };
        travel.Completed += (_, _) =>
        {
            if (run != _run || !On) return;
            Hide();
            Finished?.Invoke();
        };
        BeginAnimation(XProperty, travel);
    }

    private void FadeTo(double to, Action done)
    {
        var fade = new DoubleAnimation(Shown, to, TimeSpan.FromMilliseconds(300)) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) => done?.Invoke();
        Shown = to;
        BeginAnimation(ShownProperty, fade);
    }
}
