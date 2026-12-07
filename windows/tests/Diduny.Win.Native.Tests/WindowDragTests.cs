using Diduny.Win.Native.Overlay;

namespace Diduny.Win.Native.Tests;

/// <summary>Spec 04 section 3.3: drag by the tab or a panel header, then re-dock with the tab's nearest-edge rule.</summary>
public sealed class WindowDragTests
{
    [Fact]
    public void Movement_under_the_2_epx_threshold_is_a_click()
    {
        var drag = new WindowDrag();
        drag.Press(500, 300, 400, 250);
        Assert.Null(drag.Move(501, 301, 1));
        Assert.False(drag.IsDragging);
        Assert.False(drag.Release());
    }

    [Fact]
    public void The_threshold_scales_with_the_monitor()
    {
        var drag = new WindowDrag();
        drag.Press(500, 300, 400, 250);
        Assert.Null(drag.Move(502, 300, 1.5)); // 2 epx = 3 px at 150 %
        Assert.NotNull(drag.Move(503, 300, 1.5));
    }

    [Fact]
    public void The_window_follows_the_pointer_with_the_same_cursor_offset()
    {
        var drag = new WindowDrag();
        drag.Press(500, 300, 400, 250);
        Assert.Equal((402, 250), drag.Move(502, 300, 1));
        Assert.Equal((-100, 700), drag.Move(0, 750, 1));

        // Once a drag runs, a move back near the press point still moves the window.
        Assert.Equal((400, 250), drag.Move(500, 300, 1));
        Assert.True(drag.Release());
        Assert.False(drag.IsPressed);
    }

    [Fact]
    public void Moves_without_a_press_do_nothing()
    {
        var drag = new WindowDrag();
        Assert.Null(drag.Move(900, 900, 1));
        Assert.False(drag.Release());
    }

    [Fact]
    public void A_panel_dropped_near_the_top_docks_there_centred()
    {
        // The expanded panel (364 x 326 at 100 %) dragged up to y = 20, x centre 800.
        var work = new PixelRect(0, 0, 1920, 1032);
        var drag = new WindowDrag();
        drag.Press(1700, 400, 1556, 360);
        var origin = drag.Move(762, 60, 1)!.Value;
        Assert.True(drag.Release());

        var frame = new PixelRect(origin.Left, origin.Top, origin.Left + 364, origin.Top + 326);
        var dock = DockGeometry.NearestDock(frame, work, 1);
        Assert.Equal(new Dock(DockEdge.Top, 800), dock);
        Assert.Equal(new PixelRect(618, 0, 982, 326), DockGeometry.Frame(dock, 364, 326, work, 1));
    }
}
