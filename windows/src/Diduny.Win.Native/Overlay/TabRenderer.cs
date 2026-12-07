namespace Diduny.Win.Native.Overlay;

/// <summary>Colors of the edge tab as premultiplied-ready ARGB (shared/tokens.json; spec 04 section 4).</summary>
public readonly record struct TabPalette(uint Fill, uint Border, uint GripStart, uint GripEnd, uint Glow, uint LiveDot)
{
    // panel at 92% (spec 04 section 4 [unverified value]), tintBorder, accent to system pink grip with an accent glow
    // (OPEN-QUESTION Q8: keep the Mac gradient and glow), Color.red live dot.
    public static readonly TabPalette Light = new(
        Fill: WithAlpha(0xFFF4F4F6, 0.92), Border: 0x2EE73B5E, GripStart: 0xFFC42A4D, GripEnd: 0xFFFF2D55,
        Glow: WithAlpha(0xFFC42A4D, 0.45), LiveDot: 0xFFFF3B30);

    public static readonly TabPalette Dark = new(
        Fill: WithAlpha(0xFF2B2B2E, 0.92), Border: 0x40FF5C7E, GripStart: 0xFFE8486B, GripEnd: 0xFFFF375F,
        Glow: WithAlpha(0xFFE8486B, 0.45), LiveDot: 0xFFFF453A);

    public static uint WithAlpha(uint argb, double alpha) => ((uint)Math.Round(alpha * 255) << 24) | (argb & 0x00FFFFFF);
}

/// <summary>
/// Draws the tab into a premultiplied BGRA buffer: a shape rounded (radius 10) on the side away from the edge and
/// square on the docked side, a 1 epx border, and either the grip capsule (3 x 24) with its glow or the 8 epx live
/// dot. Pure pixel math with coverage anti-aliasing, so it needs no graphics library and is testable.
/// </summary>
public static class TabRenderer
{
    public const double Radius = 10;
    public const double GripLong = 24;
    public const double GripShort = 3;
    public const double LiveDot = 8;
    public const double GlowRadius = 5;

    public static uint[] Render(int width, int height, DockEdge edge, double scale, TabPalette palette, bool live, double opacity = 1)
    {
        var pixels = new uint[width * height];
        var r = Radius * scale;
        var border = Math.Max(1, Math.Round(scale));
        var vertical = DockGeometry.IsVertical(edge);
        var cx = width / 2.0;
        var cy = height / 2.0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var px = x + 0.5;
                var py = y + 0.5;
                var outer = ShapeDistance(px, py, width, height, edge, r);
                var coverage = Math.Clamp(0.5 - outer, 0, 1);
                if (coverage <= 0)
                {
                    continue;
                }

                var color = Blend(0, palette.Fill, coverage);
                var inner = outer + border;
                var borderAmount = coverage * Math.Clamp(0.5 + inner, 0, 1);
                color = Over(color, Scale(palette.Border, borderAmount));

                if (live)
                {
                    var d = Math.Sqrt(((px - cx) * (px - cx)) + ((py - cy) * (py - cy))) - (LiveDot * scale / 2);
                    color = Over(color, Scale(palette.LiveDot, Math.Clamp(0.5 - d, 0, 1)));
                }
                else
                {
                    var gw = (vertical ? GripShort : GripLong) * scale;
                    var gh = (vertical ? GripLong : GripShort) * scale;
                    var d = CapsuleDistance(px - cx, py - cy, gw / 2, gh / 2);
                    var glow = d > 0 ? Math.Max(0, 1 - (d / (GlowRadius * scale))) : 0;
                    color = Over(color, Scale(palette.Glow, glow * glow));
                    var t = vertical ? (py - (cy - (gh / 2))) / gh : (px - (cx - (gw / 2))) / gw;
                    var grip = Lerp(palette.GripStart, palette.GripEnd, Math.Clamp(t, 0, 1));
                    color = Over(color, Scale(grip, Math.Clamp(0.5 - d, 0, 1)));
                }

                pixels[(y * width) + x] = Premultiply(Scale(color, opacity));
            }
        }

        return pixels;
    }

    /// <summary>Signed distance to the tab shape. The docked side has square corners.</summary>
    private static double ShapeDistance(double x, double y, int w, int h, DockEdge edge, double r)
    {
        // Mirror so the docked side is on the left; then only the right corners are rounded.
        double u, v, uw, vh;
        switch (edge)
        {
            case DockEdge.Left: u = x; v = y; uw = w; vh = h; break;
            case DockEdge.Right: u = w - x; v = y; uw = w; vh = h; break;
            case DockEdge.Top: u = y; v = x; uw = h; vh = w; break;
            default: u = h - y; v = x; uw = h; vh = w; break;
        }

        r = Math.Min(r, Math.Min(uw, vh / 2));
        var dx = Math.Max(u - (uw - r), 0);
        var dyTop = Math.Max(r - v, 0);
        var dyBottom = Math.Max(v - (vh - r), 0);
        var inside = -Math.Min(Math.Min(u, uw - u), Math.Min(v, vh - v));
        if (dx > 0 && (dyTop > 0 || dyBottom > 0))
        {
            var dy = Math.Max(dyTop, dyBottom);
            return Math.Sqrt((dx * dx) + (dy * dy)) - r;
        }

        return inside;
    }

    private static double CapsuleDistance(double x, double y, double hw, double hh)
    {
        var r = Math.Min(hw, hh);
        var ax = Math.Max(Math.Abs(x) - (hw - r), 0);
        var ay = Math.Max(Math.Abs(y) - (hh - r), 0);
        return Math.Sqrt((ax * ax) + (ay * ay)) - r;
    }

    internal static uint Scale(uint argb, double a) => ((uint)Math.Round((argb >> 24) * Math.Clamp(a, 0, 1)) << 24) | (argb & 0x00FFFFFF);

    private static uint Blend(uint _, uint argb, double coverage) => Scale(argb, coverage);

    /// <summary>Straight-alpha "source over destination".</summary>
    internal static uint Over(uint dst, uint src)
    {
        double sa = (src >> 24) / 255.0, da = (dst >> 24) / 255.0;
        var oa = sa + (da * (1 - sa));
        if (oa <= 0)
        {
            return 0;
        }

        uint Ch(int shift)
        {
            double s = (src >> shift) & 0xFF, d = (dst >> shift) & 0xFF;
            return (uint)Math.Round(((s * sa) + (d * da * (1 - sa))) / oa);
        }

        return ((uint)Math.Round(oa * 255) << 24) | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }

    private static uint Lerp(uint a, uint b, double t)
    {
        uint Ch(int shift) => (uint)Math.Round((((a >> shift) & 0xFF) * (1 - t)) + (((b >> shift) & 0xFF) * t));
        return (Ch(24) << 24) | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }

    /// <summary>UpdateLayeredWindow wants premultiplied BGRA (0xAARRGGBB in memory order B,G,R,A).</summary>
    internal static uint Premultiply(uint argb)
    {
        var a = argb >> 24;
        uint Ch(int shift) => (((argb >> shift) & 0xFF) * a / 255) << shift;
        return (a << 24) | Ch(16) | Ch(8) | Ch(0);
    }
}
