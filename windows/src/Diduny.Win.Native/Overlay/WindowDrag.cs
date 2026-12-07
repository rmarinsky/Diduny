namespace Diduny.Win.Native.Overlay;

// Port of: EdgeCommandPanelController.dragPanel (Diduny/Features/EdgeCommandPanel/EdgeCommandPanelController.swift)
// and DragGesture(minimumDistance: 2) of the panel headers.
/// <summary>
/// Spec 04 section 3.3: a window drag by the pointer. It starts after <see cref="EdgeTabWindow.DragThresholdEpx"/> of
/// movement; then the window follows the pointer and the cursor offset in the window stays the same. Screen physical
/// pixels throughout, so the moving window does not feed back into the pointer positions.
/// </summary>
public sealed class WindowDrag
{
    private int pressX;
    private int pressY;
    private int offsetX;
    private int offsetY;

    /// <summary>A button is down on the handle (a drag may start).</summary>
    public bool IsPressed { get; private set; }

    /// <summary>The pointer moved past the threshold: the window follows it.</summary>
    public bool IsDragging { get; private set; }

    /// <summary>Button down at (<paramref name="x"/>, <paramref name="y"/>) over a window whose top-left corner is at
    /// (<paramref name="left"/>, <paramref name="top"/>).</summary>
    public void Press(int x, int y, int left, int top)
    {
        IsPressed = true;
        IsDragging = false;
        pressX = x;
        pressY = y;
        offsetX = x - left;
        offsetY = y - top;
    }

    /// <summary>The pointer moved. Returns the new top-left corner of the window while a drag runs, else null.</summary>
    public (int Left, int Top)? Move(int x, int y, double scale)
    {
        if (!IsPressed)
        {
            return null;
        }

        if (!IsDragging)
        {
            var threshold = DockGeometry.Px(EdgeTabWindow.DragThresholdEpx, scale);
            if (Math.Abs(x - pressX) < threshold && Math.Abs(y - pressY) < threshold)
            {
                return null;
            }

            IsDragging = true;
        }

        return (x - offsetX, y - offsetY);
    }

    /// <summary>Button up or capture lost. Returns true when a drag ran (re-dock now), false for a plain click.</summary>
    public bool Release()
    {
        var dragged = IsDragging;
        IsPressed = false;
        IsDragging = false;
        return dragged;
    }
}
