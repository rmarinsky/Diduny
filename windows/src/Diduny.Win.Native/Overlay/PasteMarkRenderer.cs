namespace Diduny.Win.Native.Overlay;

/// <summary>Colors of the PasteMark disc as straight ARGB (shared/tokens.json, Themes/Tokens.xaml).</summary>
public readonly record struct BadgePalette(uint Fill, uint Border, uint Ring, uint Check)
{
    // panel at 92% (as TabPalette), tintBorder, LogoRingBrush (BrandAccentDeep; dark: BrandTintSoft at 90%), white check.
    public static readonly BadgePalette Light = new(TabPalette.Light.Fill, 0x2EE73B5E, 0xFFC42A4D, 0xFFFFFFFF);

    public static readonly BadgePalette Dark = new(TabPalette.Dark.Fill, 0x40FF5C7E, 0xE6FCEDF1, 0xFFFFFFFF);
}

/// <param name="Scale">The whole badge: 0.4 → 1 on appear, 1.15 when done.</param>
/// <param name="ArcTurn">Waiting: the start of the 25% rim arc in turns (one turn per 900 ms); null hides the arc.</param>
/// <param name="Ring">Done: the closed ring's opacity 0...1.</param>
/// <param name="Check">Done: the check badge scale 0...1 (0 hides it).</param>
/// <param name="Burst">The landing sparks' progress 0...1; null hides them.</param>
public readonly record struct BadgeFrame(double Scale, double? ArcTurn, double Ring, double Check, double? Burst);

// Port of: LogoBadge (Diduny/Features/PasteMark/LogoBadgeView.swift): disc, tint rim, logo 18/28, rim arc while
// waiting, ring + check badge + six sparks when done. Sizes are in units of disc / 28. The breathing and tilting logo
// with orbiting dots is drawn as the spinning arc that spec 10 section 14.1 names.
/// <summary>Draws the badge into a premultiplied BGRA square, like <see cref="TabRenderer"/>: pure pixel math with
/// coverage anti-aliasing.</summary>
public static class PasteMarkRenderer
{
    public static uint[] Render(int size, double scale, BadgePalette palette, BadgeFrame frame, uint[]? logo, int logoSize)
    {
        var pixels = new uint[size * size];
        var unit = Core.PasteMark.PasteMarkPlan.Disc * scale / 28;
        var c = size / 2.0;
        var k = Math.Max(frame.Scale, 0.01);
        var radius = 14 * unit;
        var stroke = 1.5 * unit;
        var rimRadius = radius - (stroke / 2);
        var logoHalf = 9 * unit;
        var check = (X: 9 * unit, Y: 9 * unit, R: 5.5 * unit);

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // Badge space: centre 0, unscaled.
                var u = (x + 0.5 - c) / k;
                var v = (y + 0.5 - c) / k;
                var d = Math.Sqrt((u * u) + (v * v));
                var aa = 1 / k;
                uint color = 0;

                if (frame.Burst is { } burst)
                {
                    var distance = (12 + (8 * burst)) * unit;
                    for (var i = 0; i < 6; i++)
                    {
                        var angle = i / 6.0 * 2 * Math.PI;
                        var sx = u - (Math.Cos(angle) * distance);
                        var sy = v - (Math.Sin(angle) * distance);
                        var spark = Cover(Math.Sqrt((sx * sx) + (sy * sy)) - (1.5 * unit), aa);
                        color = TabRenderer.Over(color, TabRenderer.Scale(palette.Ring, spark * (1 - burst)));
                    }
                }

                var inside = Cover(d - radius, aa);
                if (inside > 0)
                {
                    color = TabRenderer.Over(color, TabRenderer.Scale(palette.Fill, inside));
                    // A 1 px tint rim.
                    color = TabRenderer.Over(color, TabRenderer.Scale(palette.Border, inside - Cover(d - (radius - aa), aa)));
                    if (logo is not null && Math.Abs(u) < logoHalf && Math.Abs(v) < logoHalf)
                    {
                        color = TabRenderer.Over(color, SampleLogo(logo, logoSize, (u + logoHalf) / (2 * logoHalf), (v + logoHalf) / (2 * logoHalf)));
                    }

                    var onRim = Cover(Math.Abs(d - rimRadius) - (stroke / 2), aa);
                    if (frame.Ring > 0)
                    {
                        color = TabRenderer.Over(color, TabRenderer.Scale(palette.Ring, onRim * frame.Ring));
                    }

                    if (frame.ArcTurn is { } turn && onRim > 0)
                    {
                        // Clockwise from the top, as SwiftUI's trim(0, 0.25) rotated.
                        var at = (Math.Atan2(u, -v) / (2 * Math.PI)) + 1;
                        var along = ((at - turn) % 1 + 1) % 1;
                        color = TabRenderer.Over(color, TabRenderer.Scale(palette.Ring, along <= 0.25 ? onRim : 0));
                    }
                }

                if (frame.Check > 0)
                {
                    var cr = check.R * frame.Check;
                    var cx = (u - check.X) / frame.Check;
                    var cy = (v - check.Y) / frame.Check;
                    var disc = Cover(Math.Sqrt(((u - check.X) * (u - check.X)) + ((v - check.Y) * (v - check.Y))) - cr, aa);
                    if (disc > 0)
                    {
                        color = TabRenderer.Over(color, TabRenderer.Scale(palette.Ring, disc));
                        var mark = Math.Min(Segment(cx, cy, -2.4 * unit, 0, -0.7 * unit, 1.8 * unit), Segment(cx, cy, -0.7 * unit, 1.8 * unit, 2.5 * unit, -1.8 * unit));
                        color = TabRenderer.Over(color, TabRenderer.Scale(palette.Check, disc * Cover(mark - (0.75 * unit), aa / frame.Check)));
                    }
                }

                pixels[(y * size) + x] = TabRenderer.Premultiply(color);
            }
        }

        return pixels;
    }

    /// <summary>Coverage of a signed distance (negative inside), anti-aliased over one pixel.</summary>
    private static double Cover(double distance, double pixel) => Math.Clamp(0.5 - (distance / pixel), 0, 1);

    private static double Segment(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        var t = Math.Clamp((((px - ax) * dx) + ((py - ay) * dy)) / ((dx * dx) + (dy * dy)), 0, 1);
        double ex = px - (ax + (t * dx)), ey = py - (ay + (t * dy));
        return Math.Sqrt((ex * ex) + (ey * ey));
    }

    /// <summary>Bilinear sample of the premultiplied BGRA logo at (s, t) in 0...1, as straight ARGB.</summary>
    private static uint SampleLogo(uint[] logo, int size, double s, double t)
    {
        var fx = Math.Clamp((s * size) - 0.5, 0, size - 1);
        var fy = Math.Clamp((t * size) - 0.5, 0, size - 1);
        int x0 = (int)fx, y0 = (int)fy;
        int x1 = Math.Min(x0 + 1, size - 1), y1 = Math.Min(y0 + 1, size - 1);
        double ax = fx - x0, ay = fy - y0;
        double a = 0, r = 0, g = 0, b = 0;
        void Add(uint p, double w)
        {
            a += (p >> 24) * w;
            r += ((p >> 16) & 0xFF) * w;
            g += ((p >> 8) & 0xFF) * w;
            b += (p & 0xFF) * w;
        }

        Add(logo[(y0 * size) + x0], (1 - ax) * (1 - ay));
        Add(logo[(y0 * size) + x1], ax * (1 - ay));
        Add(logo[(y1 * size) + x0], (1 - ax) * ay);
        Add(logo[(y1 * size) + x1], ax * ay);
        if (a < 0.5)
        {
            return 0;
        }

        // Back to straight alpha for TabRenderer.Over.
        uint Ch(double premultiplied) => (uint)Math.Clamp(Math.Round(premultiplied * 255 / a), 0, 255);
        return ((uint)Math.Round(a) << 24) | (Ch(r) << 16) | (Ch(g) << 8) | Ch(b);
    }
}
