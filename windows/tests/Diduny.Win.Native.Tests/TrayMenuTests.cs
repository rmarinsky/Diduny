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
}
