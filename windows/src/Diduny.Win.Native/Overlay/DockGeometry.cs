namespace Diduny.Win.Native.Overlay;

public enum DockEdge
{
    Left,
    Right,
    Top,
    Bottom,
}

/// <summary>A rectangle in physical pixels, top-left origin.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>Edge and offset: the offset is the centre of the panel along that edge, in epx from the start of the
/// monitor's work area (spec 04 section 3.1, Windows rule).</summary>
public readonly record struct Dock(DockEdge Edge, double Offset);

/// <summary>Spec 04 sections 2, 3.2 and 3.3: tab size, frame from dock, nearest edge on release.</summary>
public static class DockGeometry
{
    /// <summary>Tab size in epx (shared/tokens.json panel.edgeTab; spec 04 section 2).</summary>
    public const int TabLong = 64;
    public const int TabShort = 14;

    public static bool IsVertical(DockEdge edge) => edge is DockEdge.Left or DockEdge.Right;

    /// <summary>Tab size in pixels at <paramref name="scale"/> (DPI / 96).</summary>
    public static (int Width, int Height) TabSize(DockEdge edge, double scale) => IsVertical(edge)
        ? (Px(TabShort, scale), Px(TabLong, scale))
        : (Px(TabLong, scale), Px(TabShort, scale));

    /// <summary>Default: right edge, vertical centre of the work area.</summary>
    public static Dock Default(PixelRect work, double scale) => new(DockEdge.Right, work.Height / 2.0 / scale);

    /// <summary>The frame of a (w, h) pixel panel in the work area. Flush with the edge, no gap (spec 04 section 3.2).</summary>
    public static PixelRect Frame(Dock dock, int w, int h, PixelRect work, double scale)
    {
        var offsetPx = dock.Offset * scale;
        int x, y;
        switch (dock.Edge)
        {
            case DockEdge.Left:
                x = work.Left;
                y = Clamp((int)Math.Round(work.Top + offsetPx - (h / 2.0)), work.Top, work.Bottom - h);
                break;
            case DockEdge.Right:
                x = work.Right - w;
                y = Clamp((int)Math.Round(work.Top + offsetPx - (h / 2.0)), work.Top, work.Bottom - h);
                break;
            case DockEdge.Top:
                x = Clamp((int)Math.Round(work.Left + offsetPx - (w / 2.0)), work.Left, work.Right - w);
                y = work.Top;
                break;
            default:
                x = Clamp((int)Math.Round(work.Left + offsetPx - (w / 2.0)), work.Left, work.Right - w);
                y = work.Bottom - h;
                break;
        }

        return new PixelRect(x, y, x + w, y + h);
    }

    /// <summary>On release: the nearest work-area edge (smallest distance from each panel side to the matching
    /// work-area side). The offset becomes the panel centre along that edge, in epx (spec 04 section 3.3).</summary>
    public static Dock NearestDock(PixelRect panel, PixelRect work, double scale)
    {
        var distances = new (DockEdge Edge, int Distance)[]
        {
            (DockEdge.Left, Math.Abs(panel.Left - work.Left)),
            (DockEdge.Right, Math.Abs(work.Right - panel.Right)),
            (DockEdge.Top, Math.Abs(panel.Top - work.Top)),
            (DockEdge.Bottom, Math.Abs(work.Bottom - panel.Bottom)),
        };
        var edge = distances.OrderBy(d => d.Distance).First().Edge;
        var centre = IsVertical(edge)
            ? ((panel.Top + panel.Bottom) / 2.0) - work.Top
            : ((panel.Left + panel.Right) / 2.0) - work.Left;
        var max = (IsVertical(edge) ? work.Height : work.Width) / scale;
        return new Dock(edge, Math.Clamp(centre / scale, 0, max));
    }

    /// <summary>Edge reveal: the pointer is within 2 epx of the docked edge of the full monitor rect (spec 04 section 4.1).</summary>
    public static bool IsAtRevealEdge(DockEdge edge, int x, int y, PixelRect monitor, double scale)
    {
        if (!monitor.Contains(x, y))
        {
            return false;
        }

        var band = Math.Max(1, Px(2, scale));
        return edge switch
        {
            DockEdge.Left => x < monitor.Left + band,
            DockEdge.Right => x >= monitor.Right - band,
            DockEdge.Top => y < monitor.Top + band,
            _ => y >= monitor.Bottom - band,
        };
    }

    public static int Px(double epx, double scale) => (int)Math.Round(epx * scale);

    public static string EdgeName(DockEdge edge) => edge switch
    {
        DockEdge.Left => "left",
        DockEdge.Right => "right",
        DockEdge.Top => "top",
        _ => "bottom",
    };

    public static DockEdge? ParseEdge(string? name) => name switch
    {
        "left" => DockEdge.Left,
        "right" => DockEdge.Right,
        "top" => DockEdge.Top,
        "bottom" => DockEdge.Bottom,
        _ => null,
    };

    private static int Clamp(int value, int min, int max) => max < min ? min : Math.Clamp(value, min, max);
}
