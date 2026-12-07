using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: MeetingJoinMonitorTests (DidunyTests/MeetingJoinMonitorTests.swift), all 16, with Windows snapshot fakes:
// process image names stand in for bundle ids (spec 11 section 7.2), the setting is a function, the clock is seconds.
// The browser family test runs over the five Windows browsers; Safari's WebKit helper has no Windows counterpart.
public sealed class MeetingJoinMonitorTests
{
    private static AppSignal Native(CallClient client, bool input = true, bool output = true, bool window = false, bool front = false) =>
        new(client, IsBrowser: false, input, output, window, front);

    private static MeetingJoinMonitor Monitor(
        Func<CancellationToken, Task<IReadOnlyList<AppSignal>>>? snapshot = null,
        bool enabled = true,
        Func<double>? now = null,
        Func<TimeSpan, CancellationToken, Task>? sleep = null) =>
        new(snapshot ?? (_ => Task.FromResult<IReadOnlyList<AppSignal>>([])), () => enabled, now ?? (() => 0), sleep);

    [Fact]
    public void Stable_native_signal_emits_one_joined_event()
    {
        var monitor = Monitor();
        var zoom = Native(CallClient.Zoom);
        const double startedAt = 1000;

        Assert.Null(monitor.Ingest([zoom], startedAt));
        var joined = monitor.Ingest([zoom], startedAt + 1);

        Assert.NotNull(joined);
        Assert.Equal(CallEventKind.Joined, joined.Kind);
        Assert.Equal(CallClient.Zoom, joined.Client);
        Assert.Null(monitor.Ingest([zoom], startedAt + 2));
    }

    [Fact]
    public void Session_ends_after_thirty_seconds_without_signal_and_next_meeting_can_join()
    {
        var monitor = Monitor();
        var teams = Native(CallClient.Teams);
        const double startedAt = 2000;

        Assert.Null(monitor.Ingest([teams], startedAt));
        var first = monitor.Ingest([teams], startedAt + 1);
        Assert.Equal(CallEventKind.Joined, first?.Kind);
        Assert.Null(monitor.Ingest([], startedAt + 2));

        Assert.Equal(first! with { Kind = CallEventKind.Ended }, monitor.Ingest([], startedAt + 31));

        Assert.Null(monitor.Ingest([teams], startedAt + 32));
        var second = monitor.Ingest([teams], startedAt + 33);
        Assert.Equal(CallEventKind.Joined, second?.Kind);
        Assert.NotEqual(first.CallId, second!.CallId);
    }

    [Fact]
    public void Call_is_active_from_join_until_end()
    {
        var monitor = Monitor();
        var meet = new AppSignal(CallClient.GoogleMeet, IsBrowser: true, true, true, true, true);
        const double startedAt = 3000;
        Assert.False(monitor.IsCallActive);
        monitor.Ingest([meet], startedAt);
        Assert.False(monitor.IsCallActive); // A candidate is not a call yet.
        monitor.Ingest([meet], startedAt + 1);
        Assert.True(monitor.IsCallActive);
        monitor.Ingest([], startedAt + 10);
        Assert.True(monitor.IsCallActive); // A short drop is still the same call.
        monitor.Ingest([], startedAt + 31);
        Assert.False(monitor.IsCallActive);
    }

    [Fact]
    public void Different_client_does_not_keep_prompted_session_alive()
    {
        var monitor = Monitor();
        var zoom = Native(CallClient.Zoom);
        var teams = Native(CallClient.Teams);
        const double startedAt = 2000;

        Assert.Null(monitor.Ingest([zoom], startedAt));
        var zoomMeeting = monitor.Ingest([zoom], startedAt + 1);
        Assert.Equal(CallEventKind.Joined, zoomMeeting?.Kind);

        Assert.Null(monitor.Ingest([teams], startedAt + 2));
        Assert.Equal(zoomMeeting! with { Kind = CallEventKind.Ended }, monitor.Ingest([teams], startedAt + 31));
        Assert.Null(monitor.Ingest([teams], startedAt + 32));
        var teamsMeeting = monitor.Ingest([teams], startedAt + 33);
        Assert.Equal(CallEventKind.Joined, teamsMeeting?.Kind);
        Assert.Equal(CallClient.Teams, teamsMeeting!.Client);
    }

    [Fact]
    public void Multiple_candidates_prefer_foreground_call_window()
    {
        var monitor = Monitor();
        var backgroundDuplex = Native(CallClient.SlackHuddle, input: true, output: true, window: true, front: false);
        var frontmostCall = Native(CallClient.Webex, input: false, output: true, window: true, front: true);
        const double startedAt = 3000;
        AppSignal[] signals = [backgroundDuplex, frontmostCall];

        Assert.Null(monitor.Ingest(signals, startedAt));
        var meeting = monitor.Ingest(signals, startedAt + 1);

        Assert.Equal(CallClient.Webex, meeting?.Client);
    }

    [Fact]
    public void Frontmost_call_window_uses_window_order_within_one_application()
    {
        Assert.Equal(11, CallSignals.FrontmostCallWindowId<long>([22, 11], [90, 11, 22]));
    }

    [Fact]
    public void Disabled_monitor_does_not_poll_or_emit_events()
    {
        var pollCount = 0;
        var events = new List<DetectedCallEvent>();
        var monitor = Monitor(
            snapshot: _ =>
            {
                pollCount++;
                return Task.FromResult<IReadOnlyList<AppSignal>>([]);
            },
            enabled: false,
            sleep: (_, _) => Task.CompletedTask);
        monitor.Detected += events.Add;

        monitor.Start();
        monitor.Stop();

        Assert.Equal(0, pollCount);
        Assert.Empty(events);
        Assert.False(monitor.IsRunning);
    }

    [Fact]
    public void Started_monitor_uses_injected_clock_and_sleep_to_emit_one_join()
    {
        const double startedAt = 5000;
        var tick = 0;
        var pollCount = 0;
        var events = new List<DetectedCallEvent>();
        var signal = Native(CallClient.Zoom);
        var monitor = Monitor(
            snapshot: _ =>
            {
                pollCount++;
                return Task.FromResult<IReadOnlyList<AppSignal>>([signal]);
            },
            now: () => startedAt + tick,
            sleep: (_, _) =>
            {
                tick++;
                if (tick == 2)
                {
                    throw new OperationCanceledException();
                }

                return Task.CompletedTask;
            });
        monitor.Detected += events.Add;

        monitor.Start();
        monitor.Stop();

        Assert.Equal(2, pollCount);
        var joined = Assert.Single(events);
        Assert.Equal(CallEventKind.Joined, joined.Kind);
    }

    [Fact]
    public void Restart_ignores_snapshot_started_before_stop()
    {
        var signal = Native(CallClient.Zoom);
        const double startedAt = 7000;
        var stale = new TaskCompletionSource<IReadOnlyList<AppSignal>>();
        var staleReturned = false;
        var snapshotCount = 0;
        var clockTick = 0;
        var events = new List<DetectedCallEvent>();
        var monitor = Monitor(
            snapshot: async _ =>
            {
                snapshotCount++;
                if (snapshotCount == 1)
                {
                    var result = await stale.Task;
                    staleReturned = true;
                    return result;
                }

                return [signal];
            },
            now: () => startedAt + clockTick++,
            sleep: (_, _) => throw new OperationCanceledException());
        monitor.Detected += events.Add;

        monitor.Start();
        Assert.Equal(1, snapshotCount); // The stale snapshot started.
        monitor.Stop();

        monitor.Start();
        Assert.NotEqual(0, clockTick); // The restarted monitor read the clock.
        stale.SetResult([signal]);
        Assert.True(staleReturned);
        monitor.Stop();

        Assert.Empty(events);
    }

    [Fact]
    public void Browser_requires_meeting_window_and_audio_activity()
    {
        var chromeAudio = new CallAudioProcess("chrome.exe", true, true);
        var meetWindow = new CallWindow("chrome.exe", "Weekly sync - Google Meet", IsForeground: true);

        Assert.Empty(CallSignals.From(new CallSnapshot([chromeAudio], [])));
        Assert.Empty(CallSignals.From(new CallSnapshot([], [meetWindow])));
        Assert.Equal(
            [new AppSignal(CallClient.GoogleMeet, IsBrowser: true, true, true, true, true)],
            CallSignals.From(new CallSnapshot([chromeAudio], [meetWindow])));
    }

    [Fact]
    public void Native_process_profiles_map_duplex_audio_to_expected_clients()
    {
        (string Image, CallClient Client)[] profiles =
        [
            ("Zoom.exe", CallClient.Zoom),
            ("ms-teams.exe", CallClient.Teams),
            ("Teams.exe", CallClient.Teams),
            ("CiscoCollabHost.exe", CallClient.Webex),
            ("webexmta.exe", CallClient.Webex),
            ("atmgr.exe", CallClient.Webex),
            ("slack.exe", CallClient.SlackHuddle),
        ];

        foreach (var (image, client) in profiles)
        {
            var signals = CallSignals.From(new CallSnapshot([new CallAudioProcess(image, true, true)], []));
            Assert.Equal([client], signals.Select(s => s.Client));
        }
    }

    [Fact]
    public void Native_chat_notification_and_voice_message_are_not_meetings()
    {
        CallSnapshot[] nonMeetings =
        [
            new([new CallAudioProcess("ms-teams.exe", false, true)], [new CallWindow("ms-teams.exe", "Microsoft Teams", true)]),
            new([new CallAudioProcess("slack.exe", true, false)], [new CallWindow("slack.exe", "Slack", true)]),
            new([], [new CallWindow("ms-teams.exe", "Teams Meeting", true)]),
        ];

        foreach (var snapshot in nonMeetings)
        {
            Assert.Empty(CallSignals.From(snapshot));
        }
    }

    [Fact]
    public void Short_signal_flap_does_not_join()
    {
        var monitor = Monitor();
        var signal = Native(CallClient.FaceTime);
        const double startedAt = 4000;

        Assert.Null(monitor.Ingest([signal], startedAt));
        Assert.Null(monitor.Ingest([], startedAt + 1));
        Assert.Null(monitor.Ingest([signal], startedAt + 2));
    }

    [Fact]
    public void Stable_browser_signal_emits_one_joined_event()
    {
        var monitor = Monitor();
        var meet = new AppSignal(CallClient.GoogleMeet, IsBrowser: true, InputActive: true, OutputActive: false, HasCallWindow: true, CallWindowIsForeground: true);
        const double startedAt = 6000;

        Assert.Null(monitor.Ingest([meet], startedAt));
        var meeting = monitor.Ingest([meet], startedAt + 1);
        Assert.Equal(CallEventKind.Joined, meeting?.Kind);
        Assert.Equal(CallClient.GoogleMeet, meeting!.Client);
        Assert.Null(monitor.Ingest([meet], startedAt + 2));
    }

    [Fact]
    public void Meeting_client_mapping_uses_every_supported_browser()
    {
        (string Title, CallClient Client)[] meetings =
        [
            ("Product review - Google Meet", CallClient.GoogleMeet),
            ("Zoom Meeting", CallClient.Zoom),
            ("Microsoft Teams Meeting", CallClient.Teams),
            ("Webex Personal Room", CallClient.Webex),
        ];

        foreach (var browser in CallApps.Browsers)
        {
            foreach (var (title, client) in meetings)
            {
                var signals = CallSignals.From(new CallSnapshot(
                    [new CallAudioProcess(browser, InputActive: true, OutputActive: false)],
                    [new CallWindow(browser, title, IsForeground: false)]));
                Assert.Equal([client], signals.Select(s => s.Client));
            }
        }
    }

    [Fact]
    public void System_without_process_activity_requires_call_window_and_active_system_input()
    {
        var zoomWindow = new CallWindow("Zoom.exe", "Zoom Meeting", IsForeground: false);

        Assert.Empty(CallSignals.From(new CallSnapshot([], [zoomWindow], SupportsProcessActivity: false, SystemInputActive: false)));
        Assert.Equal(
            [CallClient.Zoom],
            CallSignals.From(new CallSnapshot([], [zoomWindow], SupportsProcessActivity: false, SystemInputActive: true)).Select(s => s.Client));
    }
}
