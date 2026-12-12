using System.Windows;
using System.Windows.Media;
using EasyPresent.Core;

namespace EasyPresent.Rendering;

/// <summary>Draws the logo picture or video in the middle of the screen, fitted inside it and never stretched.</summary>
public sealed class LogoSurface : FrameworkElement
{
    private readonly StageState _s;

    public LogoSurface(StageState s)
    {
        _s = s;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        if (_s.LogoImage != null)
        {
            var img = _s.LogoImage;
            Fit(w, h, img.Width, img.Height, r => dc.DrawImage(img, r));
        }
        else if (_s.LogoIsVideo && _s.LogoPlayer != null)
        {
            var player = _s.LogoPlayer;
            if (player.NaturalVideoWidth <= 0) return; // not opened yet: drawn again when it opens
            Fit(w, h, player.NaturalVideoWidth, player.NaturalVideoHeight, r => dc.DrawVideo(player, r));
        }
    }

    private static void Fit(double w, double h, double nw, double nh, Action<Rect> draw)
    {
        if (nw <= 0 || nh <= 0) return;
        double scale = Math.Min(w / nw, h / nh);
        double dw = nw * scale, dh = nh * scale;
        draw(new Rect((w - dw) / 2, (h - dh) / 2, dw, dh));
    }
}
