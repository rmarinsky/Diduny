using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;

namespace Diduny.Win.Core.Tests.Meetings;

/// <summary>Spec 11 section 7.1 title table: every row, positive and negative (lowercase match).</summary>
public sealed class CallTitleRulesTests
{
    [Theory]
    [InlineData(CallClient.Zoom, "Zoom Meeting", true)]
    [InlineData(CallClient.Zoom, "Zoom Webinar", true)]
    [InlineData(CallClient.Zoom, "Waiting Room", true)]
    [InlineData(CallClient.Zoom, "Joining...", true)]
    [InlineData(CallClient.Zoom, "Zoom Workplace", false)]
    [InlineData(CallClient.Teams, "Weekly sync | Meeting | Microsoft Teams", true)]
    [InlineData(CallClient.Teams, "Call with Olena | Microsoft Teams", true)]
    [InlineData(CallClient.Teams, "Lobby", true)]
    [InlineData(CallClient.Teams, "Chat | Microsoft Teams", false)]
    [InlineData(CallClient.GoogleMeet, "Google Meet", false)]
    [InlineData(CallClient.Webex, "Webex Meetings", true)]
    [InlineData(CallClient.Webex, "Webinar", true)]
    [InlineData(CallClient.Webex, "Olena's Personal Room", true)]
    [InlineData(CallClient.Webex, "Webex", false)]
    [InlineData(CallClient.SlackHuddle, "Huddle with Olena", true)]
    [InlineData(CallClient.SlackHuddle, "Slack | general", false)]
    public void Native_window_titles(CallClient client, string title, bool isCall) =>
        Assert.Equal(isCall, CallSignals.IsNativeCallWindow(title, client));

    [Theory]
    [InlineData("Weekly sync - Google Meet - Google Chrome", CallClient.GoogleMeet)]
    [InlineData("Meet - abc-defg-hij - Google Chrome", CallClient.GoogleMeet)]
    [InlineData("Meet – xyz-abcd-efg and 2 more pages - Personal - Microsoft Edge", CallClient.GoogleMeet)]
    [InlineData("Launch Meeting - Zoom - Mozilla Firefox", CallClient.Zoom)]
    [InlineData("Zoom Webinar - Google Chrome", CallClient.Zoom)]
    [InlineData("Meeting | Microsoft Teams - Microsoft Edge", CallClient.Teams)]
    [InlineData("Call | Microsoft Teams", CallClient.Teams)]
    [InlineData("Webex Meeting - Google Chrome", CallClient.Webex)]
    [InlineData("Webex Personal Room - Brave", CallClient.Webex)]
    public void Browser_tab_titles_map_to_their_client(string title, CallClient client) =>
        Assert.Equal(client, CallSignals.BrowserMeetingClient(title));

    [Theory]
    [InlineData("Meet the team - YouTube - Google Chrome")]
    [InlineData("Google Calendar - Google Chrome")]
    [InlineData("meetup abc-defg-hij")]
    [InlineData("Zoom lenses review - Google Chrome")]
    [InlineData("Microsoft Teams - Google Chrome")]
    [InlineData("Chat | Microsoft Teams")]
    [InlineData("Webex - Google Chrome")]
    [InlineData("Huddle - Slack - Google Chrome")]
    public void Other_browser_titles_are_not_calls(string title) =>
        Assert.Null(CallSignals.BrowserMeetingClient(title));

    [Fact]
    public void Call_window_needs_a_supported_image()
    {
        Assert.True(CallSignals.IsCallWindow("Zoom.exe", "Zoom Meeting"));
        Assert.True(CallSignals.IsCallWindow("firefox.exe", "Weekly - Google Meet"));
        Assert.False(CallSignals.IsCallWindow("notepad.exe", "Zoom Meeting notes"));
        Assert.False(CallSignals.IsCallWindow("opera.exe", "Weekly - Google Meet")); // Q35: no Opera.
    }

    [Fact]
    public void Audio_candidate_guard_needs_a_supported_app_with_sound()
    {
        Assert.False(CallSignals.HasAudioCandidate([new CallAudioProcess("spotify.exe", false, true)], true, false));
        Assert.False(CallSignals.HasAudioCandidate([new CallAudioProcess("zoom.exe", false, false)], true, false));
        Assert.True(CallSignals.HasAudioCandidate([new CallAudioProcess("chrome.exe", false, true)], true, false));
        Assert.True(CallSignals.HasAudioCandidate([], false, true));
    }

    [Fact]
    public void Display_names_and_ids_are_not_localized()
    {
        Assert.Equal(["zoom", "teams", "googleMeet", "webex", "slackHuddle", "faceTime"], CallClients.All.Select(c => c.RawValue()));
        Assert.Equal(["Zoom", "Microsoft Teams", "Google Meet", "Webex", "Slack", "FaceTime"], CallClients.All.Select(c => c.DisplayName()));
    }
}
