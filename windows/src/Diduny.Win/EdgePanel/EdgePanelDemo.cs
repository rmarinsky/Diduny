using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Realtime;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.EdgePanel;

/// <summary>
/// Dev-only harness: drives <see cref="EdgePanelController"/> with scripted data, without audio, network or the
/// recording state machine, so each panel state can be seen and screenshotted.
/// <para>Host: <c>if (EdgePanelDemo.IsRequested(args)) demo = EdgePanelDemo.Run(args, panel);</c> (DEV and TEST builds).</para>
/// <para><c>--panel-demo</c> is interactive: hover the tab, click Transcribe, watch live text stream, click Stop.
/// <c>--panel-demo=&lt;state&gt;</c> opens one state and keeps it: home, home-signedout, recording, reconnecting,
/// countdown, micfallback, processing, success, copied, error, error-card, info, minimized; meetings (P3): meeting,
/// meeting-recordonly, meeting-reconnecting, meeting-chapter, meeting-processing, meeting-success, meeting-saved;
/// P5 pickers: pickers, switch-failed, voice-command, output-preview.</para>
/// </summary>
public static class EdgePanelDemo
{
    public const string Flag = "--panel-demo";

    // Fixture transcript (the Mac screenshot script), not UI text.
    private static readonly string[] Words =
        "Good morning, let's start the review. Так, я підготувала цифри. Great, share your screen please. Зараз покажу.".Split(' ');

    // Fixture meeting turns (the live.meeting.cloud screenshot), not UI text.
    private static readonly MeetingLiveLine[] Turns =
    [
        new("1", "Good morning, let's start the review."),
        new("2", "Так, я підготувала цифри."),
        new("1", "Great, share your screen please."),
        new("2", "Зараз покажу."),
    ];

    // Fixture speech and translation for the P5 picker states, not UI text.
    private const string DemoSpoken = "Зустріч у вівторок о десятій.";
    private const string DemoCommand = "Зустріч у вівторок о десятій. Translate into Spanish.";
    private const string DemoTranslation = "Meeting on Tuesday at ten.";

    /// <summary><c>--demo-root=&lt;folder&gt;</c> with <c>--panel-demo</c>: an isolated run next to an installed Diduny of the
    /// same channel. Settings and logs go to that folder; no single-instance hand-off, tray, keyboard hook, URL scheme,
    /// toasts or main window.</summary>
    public const string RootFlag = "--demo-root=";

    public static bool IsRequested(IEnumerable<string> args) => args.Any(a => a == Flag || a.StartsWith(Flag + "=", StringComparison.Ordinal));

    /// <summary>The isolated data folder, or null for a normal demo run.</summary>
    public static string? IsolatedRoot(IReadOnlyCollection<string> args) =>
        IsRequested(args) && args.FirstOrDefault(a => a.StartsWith(RootFlag, StringComparison.Ordinal)) is { } arg && arg.Length > RootFlag.Length
            ? Path.GetFullPath(arg[RootFlag.Length..])
            : null;

    /// <summary>Starts the demo. Dispose the result to stop its timers.</summary>
    public static IDisposable Run(IEnumerable<string> args, EdgePanelController panel)
    {
        var arg = args.First(a => a == Flag || a.StartsWith(Flag + "=", StringComparison.Ordinal));
        var state = arg.Length > Flag.Length ? arg[(Flag.Length + 1)..] : "interactive";
        Log.Ui.Info($"edge panel demo state={Log.Public(state)}");
        // --panel-theme=light|dark forces the panel theme for parity captures.
        var theme = args.FirstOrDefault(a => a.StartsWith("--panel-theme=", StringComparison.Ordinal));
        if (theme is not null)
        {
            panel.SetTheme(theme.EndsWith("dark", StringComparison.Ordinal) ? Microsoft.UI.Xaml.ElementTheme.Dark : Microsoft.UI.Xaml.ElementTheme.Light);
        }

        var demo = new Session(panel);
        demo.Start(state);
        return demo;
    }

    private sealed class Session : IDisposable
    {
        private readonly EdgePanelController panel;
        private readonly DispatcherQueueTimer streamTimer;
        private readonly DispatcherQueue queue = DispatcherQueue.GetForCurrentThread();
        private int word;
        private int tick;
        private MeetingLiveMode? meeting;

        public Session(EdgePanelController panel)
        {
            this.panel = panel;
            streamTimer = queue.CreateTimer();
            streamTimer.Interval = TimeSpan.FromMilliseconds(60);
            streamTimer.Tick += (_, _) => Stream();
            panel.TranscribeRequested += StartRecording;
            panel.StopRequested += Stop;
            panel.MeetingToggleRequested += ToggleMeeting;
            panel.OpenRecordingRequested += _ => Log.Ui.Info($"edge panel demo: open recording");
            panel.SignInRequested += () => Log.Ui.Info($"edge panel demo: sign in requested");
            panel.OpenMainWindowRequested += page => Log.Ui.Info($"edge panel demo: open main window {page}");
        }

        public void Start(string state)
        {
            switch (state)
            {
                case "home":
                    After(300, () => panel.ShowSignInNotice(), () => panel.IsSignedIn = true);
                    break;
                case "home-signedout":
                    After(300, panel.ShowSignInNotice);
                    break;
                case "recording":
                case "reconnecting":
                case "countdown":
                case "micfallback":
                    StartRecording();
                    After(2500, () =>
                    {
                        if (state == "reconnecting")
                        {
                            panel.SetReconnecting(true);
                        }
                        else if (state == "countdown")
                        {
                            panel.SetSilenceCountdown(3);
                        }
                        else if (state == "micfallback")
                        {
                            panel.SetMicFallbackWarning("USB Microphone");
                        }
                    });
                    break;
                case "processing":
                    StartRecording();
                    After(2500, () =>
                    {
                        streamTimer.Stop();
                        panel.ShowProcessing();
                    });
                    break;
                case "success":
                case "copied":
                    panel.PinOutcomes = true;
                    StartRecording();
                    After(2500, () =>
                    {
                        streamTimer.Stop();
                        panel.ShowProcessing();
                    });
                    After(3500, () => panel.ShowSuccess(string.Join(' ', Words), pasted: state == "success"));
                    break;
                case "error":
                    panel.PinOutcomes = true;
                    StartRecording();
                    After(2500, () =>
                    {
                        streamTimer.Stop();
                        panel.ShowError("Microphone disconnected");
                    });
                    break;
                case "error-card":
                    panel.PinOutcomes = true;
                    After(300, () => panel.ShowError("Microphone access required"));
                    break;
                case "info":
                    StartRecording();
                    After(2500, () => panel.ShowEscapeProgress(2));
                    break;
                case "minimized":
                    StartRecording();
                    break;
                case "meeting":
                case "meeting-recordonly":
                case "meeting-reconnecting":
                case "meeting-chapter":
                    StartMeeting(state == "meeting-recordonly" ? MeetingLiveMode.RecordOnly : MeetingLiveMode.Cloud);
                    After(2500, () =>
                    {
                        if (state == "meeting-reconnecting")
                        {
                            panel.SetMeetingStatusDetail("Reconnecting…");
                        }
                        else if (state == "meeting-chapter")
                        {
                            panel.ShowChapterAdded(2);
                        }
                    });
                    break;
                case "meeting-processing":
                    StartMeeting(MeetingLiveMode.Cloud);
                    After(2500, () =>
                    {
                        streamTimer.Stop();
                        panel.ShowProcessing();
                    });
                    break;
                case "meeting-success":
                case "meeting-saved":
                    panel.PinOutcomes = true;
                    StartMeeting(MeetingLiveMode.Cloud);
                    After(2500, () =>
                    {
                        streamTimer.Stop();
                        panel.ShowProcessing();
                    });
                    After(3500, () => panel.ShowMeetingSuccess(TimeSpan.FromSeconds(382), pasted: state == "meeting-success", Guid.NewGuid(), transcriptReady: state == "meeting-success"));
                    break;
                case "pickers":
                case "switch-failed":
                case "voice-command":
                case "output-preview":
                    StartLive(state);
                    break;
                default:
                    Log.Ui.Info($"edge panel demo interactive: hover the tab");
                    break;
            }
        }

        public void Dispose()
        {
            streamTimer.Stop();
            panel.TranscribeRequested -= StartRecording;
            panel.StopRequested -= Stop;
            panel.MeetingToggleRequested -= ToggleMeeting;
        }

        private void StartMeeting(MeetingLiveMode mode)
        {
            meeting = mode;
            word = 0;
            tick = 0;
            panel.SetMeetingMode(mode);
            panel.ShowProcessing();
            After(150, () =>
            {
                panel.ShowRecording();
                if (mode == MeetingLiveMode.Cloud)
                {
                    // The screenshot state: all four turns at once, then the level moves.
                    panel.UpdateMeetingTranscript(Turns);
                }

                streamTimer.Start();
            });
        }

        private void ToggleMeeting()
        {
            if (meeting is null)
            {
                StartMeeting(MeetingLiveMode.Cloud);
                return;
            }

            meeting = null;
            streamTimer.Stop();
            panel.ShowProcessing();
            After(1200, () => panel.ShowMeetingSuccess(TimeSpan.FromSeconds(382), pasted: true, Guid.NewGuid(), transcriptReady: true));
        }

        private void StartRecording()
        {
            word = 0;
            tick = 0;
            panel.ShowProcessing();
            After(150, () =>
            {
                panel.ShowRecording();
                streamTimer.Start();
            });
        }

        /// <summary>P5 live pickers: a <see cref="DictationLiveSession"/> over stand-ins (no audio, no network). Engine and
        /// Output are menus; "switch-failed" picks Whisper without a model, "voice-command" says a command,
        /// "output-preview" picks English.</summary>
        private void StartLive(string state)
        {
            var live = new DictationLiveSession(
                new DictationLiveStart(
                    DictationMode.Voice,
                    null,
                    _ => { },
                    () => Task.FromResult(RealtimeSessionStopResult.Empty),
                    () => Task.CompletedTask,
                    new RealtimeSessionOptions(),
                    [],
                    panel.UpdateLiveText,
                    _ => { }),
                new DictationLiveEnvironment
                {
                    Engines = new DemoEngines(),
                    Cloud = new DemoCloud(),
                    TranslateText = (_, _, _) => Task.FromResult(DemoTranslation),
                    YourLanguages = ["en", "uk", "pl", "de"],
                });
            panel.AttachLiveSession(live);
            panel.ShowProcessing();
            After(150, () =>
            {
                panel.ShowRecording();
                live.ProcessTokens([new RealtimeToken(state == "voice-command" ? DemoCommand : DemoSpoken, isFinal: true)]);
            });
            After(600, () =>
            {
                if (state == "switch-failed")
                {
                    live.PickEngine(MeetingEngineIds.Whisper);
                }
                else if (state == "output-preview")
                {
                    live.PickOutput(DictationOutput.Translation("en"));
                }
            });
        }

        private void Stream()
        {
            tick++;
            // A speech-like level: -60 dB to -20 dB.
            panel.SetLevel((float)(0.45 + (0.35 * Math.Sin(tick / 2.0))));
            if (tick % 3 != 0 || meeting is not null)
            {
                return;
            }

            // The text stops at the end of the script; Stop (button, tile) ends the recording.
            if (word < Words.Length)
            {
                word++;
                var final = string.Join(' ', Words.Take(Math.Max(0, word - 2)));
                var provisional = string.Join(' ', Words.Skip(Math.Max(0, word - 2)).Take(Math.Min(2, word)));
                panel.UpdateLiveText(final.Length > 0 ? final + " " : final, provisional);
            }
        }

        private void Stop()
        {
            streamTimer.Stop();
            panel.ShowProcessing();
            After(1200, () => panel.ShowSuccess(string.Join(' ', Words), pasted: true));
        }

        /// <summary>Signed in, no network: the demo never transcribes or connects.</summary>
        private sealed class DemoCloud : IDictationCloud
        {
            public bool IsSignedIn => true;

            public void PrefetchAccessToken()
            {
            }

            public Task<string> TranscribeAsync(byte[] audio, IReadOnlyList<string> fillerWords, IReadOnlyList<string> languageHints, CancellationToken cancellationToken) =>
                Task.FromResult(string.Empty);

            public Task<string> TranslateAsync(byte[] audio, string targetLanguage, IReadOnlyList<string> languageHints, CancellationToken cancellationToken) =>
                Task.FromResult(string.Empty);

            public Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, TimeSpan timeout, CancellationToken cancellationToken) =>
                Task.FromResult(rawText);

            public string LocalLexiconPostprocess(string text) => text;

            public IDictationRealtimeSession CreateRealtimeSession() => throw new NotSupportedException();
        }

        private void After(int ms, params Action[] actions)
        {
            var timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(ms);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                foreach (var action in actions)
                {
                    action();
                }
            };
            timer.Start();
        }
    }
}

/// <summary>The demo's engines: Diduny Cloud only. Whisper has no model (the "switch-failed" state), ElevenLabs has no
/// key and Parakeet is hidden.</summary>
internal sealed class DemoEngines : ITranscriptionEngines
{
    public EngineReadiness Readiness(string engineId, SttJob job) => new(engineId switch
    {
        MeetingEngineIds.DidunyCloud => EngineReadinessState.Ready,
        MeetingEngineIds.Whisper => EngineReadinessState.NotDownloaded,
        MeetingEngineIds.ElevenLabs => EngineReadinessState.NeedsKey,
        _ => EngineReadinessState.UnsupportedHardware,
    });

    public EngineChoice DefaultFor(SttJob job) => new(MeetingEngineIds.DidunyCloud);

    public ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job) => null;

    public IBatchTranscriber? Batch(EngineChoice choice) => null;
}
