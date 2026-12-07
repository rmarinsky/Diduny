using Diduny.Win.Native.Input;
using Diduny.Win.Native.Overlay;

namespace Diduny.Win.Native.Tests;

/// <summary>Spec 04 sections 2, 3.2, 3.3 and 4.1.</summary>
public sealed class DockGeometryTests
{
    private static readonly PixelRect Work = new(0, 0, 1920, 1032);

    [Theory]
    [InlineData(1.0, 14, 64)]
    [InlineData(1.5, 21, 96)]
    [InlineData(1.25, 18, 80)]
    public void Tab_is_14_by_64_epx(double scale, int w, int h)
    {
        Assert.Equal((w, h), DockGeometry.TabSize(DockEdge.Right, scale));
        Assert.Equal((h, w), DockGeometry.TabSize(DockEdge.Top, scale));
    }

    [Fact]
    public void First_launch_is_right_edge_centred_and_flush()
    {
        var dock = DockGeometry.Default(Work, 1);
        var frame = DockGeometry.Frame(dock, 14, 64, Work, 1);
        Assert.Equal(new PixelRect(1906, 484, 1920, 548), frame);
    }

    [Fact]
    public void Frames_follow_the_table_and_clamp_inside_the_work_area()
    {
        var work = new PixelRect(48, 0, 1920, 1080); // taskbar on the left
        Assert.Equal(48, DockGeometry.Frame(new Dock(DockEdge.Left, 500), 14, 64, work, 1).Left);
        Assert.Equal(0, DockGeometry.Frame(new Dock(DockEdge.Right, 0), 14, 64, work, 1).Top);
        Assert.Equal(1080 - 64, DockGeometry.Frame(new Dock(DockEdge.Right, 5000), 14, 64, work, 1).Top);
        var top = DockGeometry.Frame(new Dock(DockEdge.Top, 100), 64, 14, work, 1);
        Assert.Equal(new PixelRect(116, 0, 180, 14), top);
        Assert.Equal(1080 - 14, DockGeometry.Frame(new Dock(DockEdge.Bottom, 100), 64, 14, work, 1).Top);
    }

    [Fact]
    public void Offsets_are_epx_from_the_work_area_start_on_any_monitor()
    {
        var second = new PixelRect(1920, 0, 1920 + 2880, 1800 - 72); // 150 %
        var frame = DockGeometry.Frame(new Dock(DockEdge.Right, 400), 21, 96, second, 1.5);
        Assert.Equal(second.Right - 21, frame.Left);
        Assert.Equal(600 - 48, frame.Top);
    }

    [Fact]
    public void Release_docks_to_the_nearest_edge_with_the_centre_as_offset()
    {
        var nearTop = new PixelRect(900, 20, 964, 34);
        Assert.Equal(new Dock(DockEdge.Top, 932), DockGeometry.NearestDock(nearTop, Work, 1));
        var nearLeft = new PixelRect(3, 300, 17, 364);
        Assert.Equal(new Dock(DockEdge.Left, 332), DockGeometry.NearestDock(nearLeft, Work, 1));
        var scaled = DockGeometry.NearestDock(new PixelRect(1890, 600, 1911, 696), Work, 1.5);
        Assert.Equal(DockEdge.Right, scaled.Edge);
        Assert.Equal(432, scaled.Offset);
    }

    [Fact]
    public void Reveal_band_is_two_epx_of_the_full_monitor_edge()
    {
        var monitor = new PixelRect(0, 0, 1920, 1080);
        Assert.True(DockGeometry.IsAtRevealEdge(DockEdge.Right, 1919, 500, monitor, 1));
        Assert.True(DockGeometry.IsAtRevealEdge(DockEdge.Right, 1918, 500, monitor, 1));
        Assert.False(DockGeometry.IsAtRevealEdge(DockEdge.Right, 1917, 500, monitor, 1));
        Assert.True(DockGeometry.IsAtRevealEdge(DockEdge.Bottom, 10, 1079, monitor, 1));
        Assert.False(DockGeometry.IsAtRevealEdge(DockEdge.Left, 2000, 500, monitor, 1));
    }

    [Fact]
    public void Edge_names_round_trip()
    {
        foreach (var edge in Enum.GetValues<DockEdge>())
        {
            Assert.Equal(edge, DockGeometry.ParseEdge(DockGeometry.EdgeName(edge)));
        }

        Assert.Null(DockGeometry.ParseEdge("middle"));
    }

    [Fact]
    public void Tab_renders_flush_on_the_docked_side_and_round_on_the_other()
    {
        var px = TabRenderer.Render(14, 64, DockEdge.Right, 1, TabPalette.Light, live: false);
        uint Alpha(int x, int y) => px[(y * 14) + x] >> 24;
        Assert.True(Alpha(13, 0) > 200, "docked corner is square");
        Assert.True(Alpha(0, 0) < 40, "outer corner is round");
        Assert.True(Alpha(7, 32) > 200, "grip is opaque");
    }

    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData("1", "1", "3", false)]
    [InlineData("2", "2", "3", true)]
    [InlineData("1", "1", "2", true)]
    [InlineData("3", "3", null, true)]
    [InlineData("3", "3", "3", false)]
    public void Layout_toggle_reads_the_registry_values(string? hotkey, string? language, string? layout, bool expected) =>
        Assert.Equal(expected, LayoutToggle.IsCtrlShift(hotkey, language, layout));
}
