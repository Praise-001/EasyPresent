namespace EasyPresent.Core;

/// <summary>
/// Picks a 4-colour glitch palette (background, text, glitch, glow) from raw pixels.
/// Direct port of extractPaletteFromImage() from the glitch VFX generator.
/// </summary>
public static class PaletteMath
{
    private sealed class Cluster
    {
        public double R, G, B, Lum, Sat;
        public int Count;
    }

    /// <param name="bgra">Pixels in BGRA byte order.</param>
    /// <returns>[bg, primary, secondary, accent] as #RRGGBB, or null if the image is empty/black.</returns>
    public static string[] FromPixels(byte[] bgra, int width, int height, int stride)
    {
        var buckets = new Dictionary<int, (int count, long r, long g, long b)>();
        double maxLum = 0;

        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                if (bgra[i + 3] < 128) continue;
                int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                maxLum = Math.Max(maxLum, Lum(r, g, b));
                int key = (r / 24) << 16 | (g / 24) << 8 | (b / 24);
                buckets.TryGetValue(key, out var e);
                buckets[key] = (e.count + 1, e.r + r, e.g + g, e.b + b);
            }
        }

        if (buckets.Count == 0 || maxLum < 6) return null;

        var clusters = buckets.Values.Select(v =>
        {
            double r = (double)v.r / v.count, g = (double)v.g / v.count, b = (double)v.b / v.count;
            return new Cluster { R = r, G = g, B = b, Count = v.count, Lum = Lum(r, g, b), Sat = Sat(r, g, b) };
        }).OrderByDescending(c => c.Count).ToList();

        var distinct = new List<Cluster>();
        foreach (var c in clusters)
        {
            if (!distinct.Any(d => Dist(d, c) < 36)) distinct.Add(c);
            if (distinct.Count >= 16) break;
        }

        var darkest = distinct.OrderBy(c => c.Lum).First();
        double bgScale = darkest.Lum > 48 ? 34 / darkest.Lum : 0.72;
        var bg = Hex(darkest.R * bgScale, darkest.G * bgScale, darkest.B * bgScale);

        var brightest = distinct.OrderByDescending(c => c.Lum).First();
        double pr = brightest.R, pg = brightest.G, pb = brightest.B;
        if (brightest.Lum < 195)
        {
            double boost = 225 / Math.Max(brightest.Lum, 30);
            pr = Math.Min(255, pr * boost + 35);
            pg = Math.Min(255, pg * boost + 35);
            pb = Math.Min(255, pb * boost + 35);
        }
        var primary = Hex(pr, pg, pb);

        var vibrant = distinct.OrderByDescending(c => c.Sat * Math.Log(c.Count + 2)).ToList();
        var sec = vibrant.FirstOrDefault() ?? new Cluster { R = 0, G = 245, B = 212 };
        var secondary = Hex(sec.R * 1.15, sec.G * 1.15, sec.B * 1.15);

        var acc = vibrant.FirstOrDefault(c => Dist(c, sec) > 55)
                  ?? new Cluster { R = 255 - sec.R * 0.6, G = sec.B, B = 255 - sec.G * 0.5 };
        var accent = Hex(acc.R * 1.15, acc.G * 1.15, acc.B * 1.15);

        return new[] { bg, primary, secondary, accent };
    }

    private static double Lum(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    private static double Sat(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        return max == 0 ? 0 : (max - min) / max;
    }

    private static double Dist(Cluster a, Cluster b) =>
        Math.Sqrt((a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B));

    private static string Hex(double r, double g, double b)
    {
        static int C(double v) => (int)Math.Round(Math.Clamp(v, 0, 255));
        return $"#{C(r):X2}{C(g):X2}{C(b):X2}";
    }
}
