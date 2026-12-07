using Diduny.Win.Native.Shell;

namespace Diduny.Win.Native.Tests;

/// <summary>P7 B: meeting link launching and session lock events (spec 12 sections 4.1, 4.4).</summary>
public sealed class CalendarShellTests
{
    [Fact]
    public void Browser_command_executable_is_the_quoted_path_or_the_first_word()
    {
        Assert.Equal(@"C:\Program Files\Google\Chrome\Application\chrome.exe", MeetingLinkLauncher.CommandExecutable("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\""));
        Assert.Equal(@"C:\Program Files\Mozilla Firefox\firefox.exe", MeetingLinkLauncher.CommandExecutable("\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -osint -url \"%1\""));
        Assert.Equal(@"C:\Tools\browser.exe", MeetingLinkLauncher.CommandExecutable(@"C:\Tools\browser.exe %1"));
        Assert.Null(MeetingLinkLauncher.CommandExecutable(" "));
        Assert.Null(MeetingLinkLauncher.CommandExecutable("\""));
    }

    [Fact]
    public void Scheme_handler_check_knows_https_and_not_an_unknown_scheme()
    {
        Assert.True(MeetingLinkLauncher.HasHandler("https"));
        Assert.False(MeetingLinkLauncher.HasHandler("diduny-test-no-such-scheme"));
    }

    [Fact]
    public void Installed_browsers_are_distinct_and_sorted()
    {
        var browsers = MeetingLinkLauncher.InstalledBrowsers();

        Assert.Equal(browsers.Count, browsers.Select(b => b.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(browsers.Select(b => b.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase), browsers.Select(b => b.Name));
        Assert.All(browsers, b => Assert.False(string.IsNullOrWhiteSpace(b.Name)));
    }

    [Fact]
    public void Session_lock_and_unlock_codes_raise_their_events()
    {
        using var power = new PowerEvents();
        var events = new List<string>();
        power.SessionLocked += () => events.Add("lock");
        power.SessionUnlocked += () => events.Add("unlock");

        power.ReportSession(0x7);
        power.ReportSession(0x8);
        power.ReportSession(0x5); // logon: ignored

        Assert.Equal(["lock", "unlock"], events);
    }
}
