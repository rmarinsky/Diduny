using Diduny.Win.Native.Shell;

namespace Diduny.Win.Native.Tests;

/// <summary>Tray submenus, radio checks and headers (spec 11 section 9.4), read back with GetMenuItemInfo.</summary>
public sealed class TrayMenuTests
{
    private const uint MftSeparator = 0x0800;
    private const uint MftRadioCheck = 0x0200;
    private const uint MfsDisabled = 0x0003;
    private const uint MfsChecked = 0x0008;

    [Fact]
    public void Menu_has_a_submenu_with_a_header_and_a_checked_radio_item()
    {
        var menu = TrayIcon.Inspect(
        [
            new(1, "Dictation"),
            TrayMenuItem.Separator,
            TrayMenuItem.Header("Working on"),
            new(7, "Input: System Default · Cloud")
            {
                Children =
                [
                    TrayMenuItem.Header("Processing"),
                    new(40, "Cloud") { Checked = true },
                    new(41, "Local") { Checked = false },
                ],
            },
            new(3, "Meeting", Enabled: false),
        ]);

        Assert.Equal(5, menu.Count);
        Assert.Equal(1u, menu[0].Id);
        Assert.Equal(0u, menu[0].State);
        Assert.Null(menu[0].Children);
        Assert.Equal(MftSeparator, menu[1].Type & MftSeparator);
        Assert.Equal(MfsDisabled, menu[2].State & MfsDisabled);

        var input = menu[3];
        Assert.NotNull(input.Children);
        Assert.Equal(0u, input.Id);
        Assert.Equal(3, input.Children.Count);
        Assert.Equal(MfsDisabled, input.Children[0].State & MfsDisabled);
        var cloud = input.Children[1];
        Assert.Equal(40u, cloud.Id);
        Assert.Equal(MftRadioCheck, cloud.Type & MftRadioCheck);
        Assert.Equal(MfsChecked, cloud.State & MfsChecked);
        var local = input.Children[2];
        Assert.Equal(41u, local.Id);
        Assert.Equal(0u, local.State & MfsChecked);

        Assert.Equal(MfsDisabled, menu[4].State & MfsDisabled);
    }

    private const uint MftOwnerDraw = 0x0100;
    private const uint MfsDefault = 0x1000;

    [Fact]
    public void Three_levels_with_owner_drawn_bold_and_glyph_items_keep_ids_and_accessible_names()
    {
        var draw = new FakeDraw();
        var menu = TrayIcon.Inspect(
        [
            new(5, "Today's meetings timeline") { OwnerDraw = draw },
            new(6, "Next meeting") { OwnerDraw = draw },
            TrayMenuItem.Header("Today (Mon, 7 Dec)"),
            new(0, "10:00 – 10:30\tStandup")
            {
                Bold = true,
                IconGlyph = "",
                Children =
                [
                    new(60, "Join"),
                    new(0, "More")
                    {
                        Children = [new(61, "Copy meeting link"), new(62, "Open in Calendar") { IconGlyph = "" }],
                    },
                ],
            },
            new(7, "Exit"),
        ]);

        Assert.Equal(5, menu.Count);
        Assert.Equal(5u, menu[0].Id);
        Assert.Equal(MftOwnerDraw, menu[0].Type & MftOwnerDraw);
        Assert.Equal("Today's meetings timeline", menu[0].AccessibleName);
        Assert.Equal(6u, menu[1].Id);
        Assert.Equal("Next meeting", menu[1].AccessibleName);

        var row = menu[3];
        Assert.Equal(0u, row.Type & MftOwnerDraw);
        Assert.Equal(MfsDefault, row.State & MfsDefault);
        Assert.Equal("10:00 – 10:30\tStandup", row.AccessibleName);
        Assert.NotNull(row.Children);
        Assert.Equal(60u, row.Children[0].Id);
        var more = row.Children[1];
        Assert.NotNull(more.Children);
        Assert.Equal([61u, 62u], more.Children.Select(c => c.Id));
        Assert.Equal("Open in Calendar", more.Children[1].AccessibleName);
        Assert.Null(more.Children[0].AccessibleName);
        Assert.Null(menu[4].AccessibleName);
        Assert.Equal(0u, menu[4].State & MfsDefault);
    }

    private sealed class FakeDraw : ITrayOwnerDraw
    {
        public TraySize Measure(uint dpi) => new((int)(320 * dpi / 96), (int)(44 * dpi / 96));

        public void Draw(nint hdc, TrayRect rect, uint dpi, bool isDarkMenu)
        {
        }
    }
}
