using Diduny.Win.Core.Logging;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.EdgePanel;

/// <summary>
/// Dev-only harness: drives <see cref="EdgePanelController"/> with scripted data, without audio, network or the
/// recording state machine, so each panel state can be seen and screenshotted.
/// <para>Host: <c>if (EdgePanelDemo.IsRequested(args)) demo = EdgePanelDemo.Run(args, panel);</c> (DEV and TEST builds).</para>
/// <para><c>--panel-demo</c> is interactive: hover the tab, click Transcribe, watch live text stream, click Stop.
/// <c>--panel-demo=&lt;state&gt;</c> opens one state and keeps it: home, home-signedout, recording, reconnecting,
/// countdown, micfallback, processing, success, copied, error, error-card, info, minimized.</para>
/// </summary>
public static class EdgePanelDemo
{
    public const string Flag = "--panel-demo";

    // Fixture transcript (the Mac screenshot script), not UI text.
    private static readonly string[] Words =
        "Good morning, let's start the review. Так, я підготувала цифри. Great, share your screen please. Зараз покажу.".Split(' ');

    public static bool IsRequested(IEnumerable<string> args) => args.Any(a => a == Flag || a.StartsWith(Flag + "=", StringComparison.Ordinal));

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

        public Session(EdgePanelController panel)
        {
            this.panel = panel;
            streamTimer = queue.CreateTimer();
            streamTimer.Interval = TimeSpan.FromMilliseconds(60);
            streamTimer.Tick += (_, _) => Stream();
            panel.TranscribeRequested += StartRecording;
            panel.StopRequested += Stop;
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

        private void Stream()
        {
            tick++;
            // A speech-like level: -60 dB to -20 dB.
            panel.SetLevel((float)(0.45 + (0.35 * Math.Sin(tick / 2.0))));
            if (tick % 3 != 0)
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
