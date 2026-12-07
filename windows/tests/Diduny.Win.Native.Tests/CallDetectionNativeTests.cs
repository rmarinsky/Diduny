using Diduny.Win.Native.Meetings;

namespace Diduny.Win.Native.Tests;

/// <summary>P6 S3 (spec 11 section 7.2): PID → client image, the WebView2 parent walk, own-tree exclusion, the
/// ConsentStore key names, and one real scan on this PC (cost and shape only; nothing about the apps is asserted).</summary>
public sealed class CallDetectionNativeTests
{
    private const uint Own = 500;

    private static ProcessTable Table() => ProcessTable.From(
    [
        (4, 0, "System"),
        (100, 4, "explorer.exe"),
        (200, 100, "ms-teams.exe"),
        (201, 200, "msedgewebview2.exe"),
        (202, 201, "msedgewebview2.exe"),
        (300, 100, "chrome.exe"),
        (301, 300, "chrome.exe"),
        (400, 100, "spotify.exe"),
        (401, 400, "msedgewebview2.exe"),
        (Own, 100, "Diduny.exe"),
        (501, Own, "msedgewebview2.exe"),
    ], Own);

    [Fact]
    public void WebView2_children_resolve_to_the_call_app_through_at_most_four_parents()
    {
        var table = Table();
        Assert.Equal("ms-teams.exe", table.ClientImage(201));
        Assert.Equal("ms-teams.exe", table.ClientImage(202));
        Assert.Equal("msedgewebview2.exe", table.ClientImage(401)); // No call app above it.
    }

    [Fact]
    public void Browser_children_keep_their_image_and_other_apps_stay_as_they_are()
    {
        var table = Table();
        Assert.Equal("chrome.exe", table.ClientImage(301));
        Assert.Equal("spotify.exe", table.ClientImage(400));
        Assert.Null(table.ClientImage(0));
        Assert.Null(table.ClientImage(9999));
    }

    [Fact]
    public void Diduny_and_its_children_are_excluded()
    {
        var table = Table();
        Assert.Null(table.ClientImage(Own));
        Assert.Null(table.ClientImage(501));
        Assert.True(table.IsOwn(501));
        Assert.False(table.IsOwn(202));
    }

    [Theory]
    [InlineData(@"C:#Program Files#Zoom#bin#Zoom.exe", "Zoom.exe")]
    [InlineData(@"C:#Users#me#AppData#Local#slack#app-4.41.105#slack.exe", "slack.exe")]
    [InlineData("Zoom.exe", "Zoom.exe")]
    [InlineData("MSTeams_8wekyb3d8bbwe", null)]
    public void ConsentStore_key_names_give_the_image_file_name(string key, string? image) =>
        Assert.Equal(image, ConsentStoreMicReader.ImageOf(key));

    [Fact]
    public void A_real_scan_runs_and_reports_its_cost()
    {
        var before = CallSnapshotSource.ScanCount;
        CallSnapshotSource.Scan(); // Warm-up: COM and the first Toolhelp call.
        var scan = CallSnapshotSource.Scan();

        Assert.True(scan.Processes > 0);
        Assert.Equal(before + 2, CallSnapshotSource.ScanCount);
        Assert.All(scan.Signals, signal => Assert.True(signal.IsValid));
        // Spec 11 section 7.2: under 20 ms on a normal PC; the test allows CI noise.
        Assert.True(scan.Milliseconds < 500, $"scan took {scan.Milliseconds:0.0} ms");
    }
}
