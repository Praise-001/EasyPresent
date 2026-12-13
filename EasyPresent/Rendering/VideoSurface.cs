using System.Windows;
using System.Windows.Media;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

/// <summary>
/// Draws the background: the shared MediaPlayer (decoded once, on the graphics chip where possible)
/// or a still picture. The preview and the projector both draw from the same source.
/// </summary>
public sealed class VideoSurface : FrameworkElement
{
    private readonly StageState _s;

    public VideoSurface(StageState s)
    {
        _s = s;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        if (_s.HasImage)
        {
            var img = _s.Image;
            Draw(dc, w, h, img.Width, img.Height, r => dc.DrawImage(img, r));
            return;
        }

        if (!_s.HasVideo) return;
        var player = _s.Player;
        Draw(dc, w, h, player.NaturalVideoWidth, player.NaturalVideoHeight, r => dc.DrawVideo(player, r));
    }

    private void Draw(DrawingContext dc, double w, double h, double nw, double nh, Action<Rect> draw)
    {
        if (nw <= 0 || nh <= 0)
        {
            draw(new Rect(0, 0, w, h));
            return;
        }
        double scale = _s.VideoFill ? Math.Max(w / nw, h / nh) : Math.Min(w / nw, h / nh);
        double dw = nw * scale, dh = nh * scale;
        draw(new Rect((w - dw) / 2, (h - dh) / 2, dw, dh));
    }
}
