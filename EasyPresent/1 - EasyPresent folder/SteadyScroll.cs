using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EasyPresent;

/// <summary>
/// Calm scrolling for lists whose rows have different heights (slides, verses): one notch of the mouse wheel moves
/// exactly one row, gliding, however tall the rows are. Turn it on in XAML with local:SteadyScroll.Enabled="True".
/// </summary>
public static class SteadyScroll
{
    private const double GlideMs = 180;

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SteadyScroll), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    // A ScrollViewer's position cannot be animated directly, so this stand-in is animated and passed on.
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached(
        "Offset", typeof(double), typeof(SteadyScroll),
        new PropertyMetadata(0.0, (d, e) => ((ScrollViewer)d).ScrollToVerticalOffset((double)e.NewValue)));

    // Where the current glide is heading (NaN when nothing is moving).
    private static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(double), typeof(SteadyScroll), new PropertyMetadata(double.NaN));

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox list) return;
        list.PreviewMouseWheel -= OnWheel;
        if (!(bool)e.NewValue) return;
        ScrollViewer.SetCanContentScroll(list, false); // move by pixels, not in jumps of whole rows
        list.PreviewMouseWheel += OnWheel;
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var list = (ListBox)sender;
        var viewer = ViewerOf(list);
        if (viewer == null || viewer.ScrollableHeight <= 0) return;
        e.Handled = true;

        double target = (double)viewer.GetValue(TargetProperty);
        double from = double.IsNaN(target) ? viewer.VerticalOffset : target;
        // A mouse wheel sends 120 for each notch. A touchpad sends many small amounts: follow the fingers.
        double to = Math.Abs(e.Delta) >= 120 ? NextStop(list, viewer, from, e.Delta < 0) : from - e.Delta * 0.5;
        Glide(viewer, to);
    }

    /// <summary>The top of the next row down (or up), but never more than most of a screenful away.</summary>
    private static double NextStop(ListBox list, ScrollViewer viewer, double from, bool down)
    {
        double limit = Math.Max(40, viewer.ViewportHeight * 0.8);
        double stop = down ? from + limit : from - limit;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (!TryPlace(list, viewer, i, out double top, out _)) continue;
            if (down && top > from + 1) return Math.Min(top, stop);
            if (!down && top < from - 1) stop = Math.Max(stop, top); // keep the last one above
            if (!down && top >= from - 1) break;
        }
        return stop;
    }

    /// <summary>Glides so that a row is in view with the one before and the one after it, and stays still if it already is.</summary>
    public static void Show(ListBox list, int index)
    {
        // Rows that were added a moment ago only have a place after the next layout.
        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var viewer = ViewerOf(list);
            if (viewer == null || !TryPlace(list, viewer, index, out double top, out double height)) return;
            double view = viewer.ViewportHeight, now = viewer.VerticalOffset;
            double before = TryPlace(list, viewer, index - 1, out _, out double b) ? Math.Min(b, view * 0.25) : 0;
            double after = TryPlace(list, viewer, index + 1, out _, out double a) ? Math.Min(a, view * 0.3) : 0;
            if (top >= now - 1 && top + height + after <= now + view + 1) return;
            Glide(viewer, top - before);
        }));
    }

    private static void Glide(ScrollViewer viewer, double to)
    {
        to = Math.Clamp(to, 0, viewer.ScrollableHeight);
        double now = viewer.VerticalOffset;
        if (Math.Abs(to - now) < 0.5)
        {
            viewer.SetValue(TargetProperty, double.NaN);
            return;
        }
        viewer.SetValue(TargetProperty, to);
        var glide = new DoubleAnimation(now, to, TimeSpan.FromMilliseconds(GlideMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        glide.Completed += (_, _) =>
        {
            if ((double)viewer.GetValue(TargetProperty) == to) viewer.SetValue(TargetProperty, double.NaN);
        };
        viewer.BeginAnimation(OffsetProperty, glide);
    }

    private static bool TryPlace(ListBox list, ScrollViewer viewer, int index, out double top, out double height)
    {
        top = height = 0;
        if (index < 0 || index >= list.Items.Count) return false;
        if (list.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement row || !viewer.IsAncestorOf(row)) return false;
        top = row.TransformToAncestor(viewer).Transform(new Point(0, 0)).Y + viewer.VerticalOffset;
        height = row.ActualHeight;
        return true;
    }

    private static ScrollViewer ViewerOf(DependencyObject d)
    {
        if (d is ScrollViewer v) return v;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var found = ViewerOf(VisualTreeHelper.GetChild(d, i));
            if (found != null) return found;
        }
        return null;
    }
}
