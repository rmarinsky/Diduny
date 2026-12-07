using System.Diagnostics;

namespace Diduny.Win.Core.PasteMark;

/// <summary>A screen rectangle in physical pixels (y grows down). The caret rect is the right edge of the character
/// before the insertion point, 1 px wide.</summary>
public readonly record struct CaretRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double MidY => Y + (Height / 2);

    public bool IsEmpty => Width <= 0 && Height <= 0;

    public CaretRect Scaled(double factor) => new(X * factor, Y * factor, Width * factor, Height * factor);
}

// Port of: CaretGeometry (Diduny/Features/PasteMark/PasteMarkPlan.swift). Windows has no caret index (the Mac
// CaretPosition.location), so the rect alone tells where the caret is; the poll after the paste compares rects.
/// <summary>The caret of the focused text element. Blocking; call off the UI thread.</summary>
public interface ICaretGeometry
{
    CaretRect? Caret();
}

// Port of: LogoBadgePhase (Diduny/Features/PasteMark/LogoBadgeView.swift).
public enum LogoBadgePhase
{
    /// <summary>A 25% arc spins on the rim (900 ms a turn); the only waiting cue.</summary>
    Waiting,

    /// <summary>The arc grows into a closed ring.</summary>
    Done,

    /// <summary>Red ring.</summary>
    Error,
}

// Port of: PasteMarkPlan (Diduny/Features/PasteMark/PasteMarkPlan.swift), and the caret branch of
// InplaceTranslationAnchor.panelFrame (Diduny/Features/InplaceTranslation/InplaceTranslationAnchor.swift) with y down.
// Not ported: ChromiumAccessibility (PasteMark at the Chromium caret is deferred, spec 10 section 0.2).
/// <summary>The logo after Stop: which surface plays it, its timeline and its state. Pure.</summary>
public static class PasteMarkPlan
{
    /// <summary>Where the "done" (closed ring and pulse) plays.</summary>
    public enum Surface
    {
        /// <summary>Next to the pasted text.</summary>
        Caret,

        /// <summary>The logo in the panel header (meetings, or no caret geometry).</summary>
        PanelHeader,

        /// <summary>Nothing was pasted.</summary>
        None,
    }

    public static Surface SurfaceFor(bool isMeeting, bool pasted, bool caretKnown)
    {
        if (isMeeting)
        {
            return Surface.PanelHeader;
        }

        if (!pasted)
        {
            return Surface.None;
        }

        return caretKnown ? Surface.Caret : Surface.PanelHeader;
    }

    /// <summary>The logo disc, one size for every mode, epx.</summary>
    public const double Disc = 42;

    /// <summary>Room around the disc for the 1.15 landing scale and the sparks (20/28 of the disc out), epx.</summary>
    public const double PanelMargin = 17;

    /// <summary>Between the caret and the disc, epx (InplaceTranslationAnchor.gap).</summary>
    public const double Gap = 6;

    /// <summary>Distance from the work area edges, epx (InplaceTranslationAnchor.edgeInset).</summary>
    public const double EdgeInset = 8;

    public readonly record struct Timeline(double Appear, double RingClose, double Glide, double PulseStart, double Pulse, double FadeStart, double Fade)
    {
        public double Total => FadeStart + Fade;
    }

    /// <summary>Ring 200 ms, glide 220 ms, pulse M8 (400 ms) at 220 ms, fade 150 ms from 680 ms. Reduce motion: no
    /// glide or pulse, the ring shows in 120 ms, then the same fade (spec 06 section 5).</summary>
    public static Timeline TimelineFor(bool reduceMotion) => reduceMotion
        ? new Timeline(Appear: 0.12, RingClose: 0.12, Glide: 0, PulseStart: 0, Pulse: 0, FadeStart: 0.68, Fade: 0.15)
        : new Timeline(Appear: 0.18, RingClose: 0.20, Glide: 0.22, PulseStart: 0.22, Pulse: 0.40, FadeStart: 0.68, Fade: 0.15);

    /// <summary>The pasted end must be found within this, or the logo stays put (no late slide).</summary>
    public const double GlideBudget = 0.3;

    /// <param name="Glides">The logo slides to the end of the pasted text.</param>
    /// <param name="PulseAt">Seconds from the paste; null under reduce motion.</param>
    /// <param name="FadeAt">Seconds from the paste.</param>
    public readonly record struct Landing(bool Glides, double? PulseAt, double FadeAt);

    /// <summary>The pulse plays where the logo ends: after the glide, or at once when it stays put.
    /// <paramref name="endFoundAfter"/>: when the poll found the pasted end, null if it never did.</summary>
    public static Landing LandingFor(double? endFoundAfter, bool reduceMotion)
    {
        var timeline = TimelineFor(reduceMotion);
        if (reduceMotion)
        {
            return new Landing(false, null, timeline.FadeStart);
        }

        if (endFoundAfter is not { } found || found > GlideBudget)
        {
            return new Landing(false, timeline.PulseStart, timeline.FadeStart);
        }

        var pulseAt = Math.Max(found + timeline.Glide, timeline.PulseStart);
        return new Landing(true, pulseAt, pulseAt + timeline.FadeStart - timeline.PulseStart);
    }

    /// <summary>The header logo while the recording is saved (the rim arc), then the ring with its status line.</summary>
    public abstract record HeaderLanding
    {
        public static readonly HeaderLanding Saving = new SavingLanding();

        private HeaderLanding()
        {
        }

        /// <summary>Saved, and the transcript is done or queued; <paramref name="Line"/> is the header status.</summary>
        public sealed record Done(string Line) : HeaderLanding;

        private sealed record SavingLanding : HeaderLanding;
    }

    public static LogoBadgePhase Logo(HeaderLanding end) => end == HeaderLanding.Saving ? LogoBadgePhase.Waiting : LogoBadgePhase.Done;

    /// <summary>The panel goes when the landing fades: no caret, so all of it plays in the header.</summary>
    public static double HeaderLandingDismissDelay(bool reduceMotion) => TimelineFor(reduceMotion).FadeStart;

    /// <summary>How a dictation or its translation ends on the edge panel (no result window: the text is already
    /// pasted or copied). OPEN-QUESTION Q29 default: this replaces the spec 04 section 5.5 card for dictation.</summary>
    public enum DictationEnd
    {
        /// <summary>The logo plays at the caret; the panel closes at once.</summary>
        CloseNow,

        /// <summary>No caret: the same landing in the panel header (ring, one pulse), then the panel goes.</summary>
        HeaderLogo,

        /// <summary>Auto-paste is on but the paste failed: the Copied outcome stays, it is the only message.</summary>
        CopiedOutcome,
    }

    public static DictationEnd DictationEndFor(bool autoPaste, bool pasted, bool caretKnown)
    {
        if (pasted)
        {
            return caretKnown ? DictationEnd.CloseNow : DictationEnd.HeaderLogo;
        }

        return autoPaste ? DictationEnd.CopiedOutcome : DictationEnd.HeaderLogo;
    }

    /// <summary>The outcome header logo pulses on appear when it is the only "done" signal: every dictation outcome, or
    /// a meeting whose transcript is already ready.</summary>
    public static bool HeaderPulsesOnAppear(bool isMeeting, bool transcriptReady) => !isMeeting || transcriptReady;

    /// <summary>Apps that answer with a whole line, field or window instead of one character (terminals, some web
    /// views) give no caret; the panel plays instead. <paramref name="rect"/> is in epx.</summary>
    public static CaretRect? PlausibleCaretRect(CaretRect? rect) =>
        rect is { } r && !r.IsEmpty && r.Height <= 80 && r.Width <= 200 ? r : null;

    /// <summary>Typing clears the logo; a Ctrl chord (including Diduny's own Ctrl+V) does not (Mac: ⌘).</summary>
    public static bool KeyDownClears(bool ctrlHeld) => !ctrlHeld;

    public enum Phase
    {
        Idle,

        /// <summary>Asking UI Automation where the caret is.</summary>
        Locating,

        /// <summary>Logo at the caret, the arc spins while the text is finalized.</summary>
        Waiting,

        /// <summary>After the paste: ring, glide, pulse, fade.</summary>
        Landing,
    }

    public enum Event
    {
        Finalizing,
        CaretFound,
        CaretMissing,
        Pasted,
        NotPasted,
        Typed,
        NewRecording,
        Finished,
    }

    public static Phase Next(Phase phase, Event e) => (phase, e) switch
    {
        (_, Event.Finalizing) => Phase.Locating,
        (Phase.Locating, Event.CaretFound) => Phase.Waiting,
        (Phase.Waiting, Event.Pasted) => Phase.Landing,
        (Phase.Locating, Event.CaretMissing or Event.Pasted) => Phase.Idle,
        (_, Event.NotPasted or Event.Typed or Event.NewRecording or Event.Finished) => Phase.Idle,
        _ => phase,
    };

    /// <summary>The caret moved past <paramref name="before"/>: right of it on its line, or onto a later line.</summary>
    public static bool MovedPast(CaretRect before, CaretRect now) =>
        now.Y >= before.MidY || (now.Bottom > before.Y && now.X > before.X);

    /// <summary>After Ctrl+V the caret moves asynchronously: poll until it passes <paramref name="before"/>, up to
    /// <paramref name="timeout"/> (300 ms) every <paramref name="interval"/> (16 ms). Null leaves the logo where it is.</summary>
    public static async Task<CaretRect?> PollPastedEndAsync(
        ICaretGeometry geometry,
        CaretRect before,
        TimeSpan? timeout = null,
        TimeSpan? interval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        var limit = timeout ?? TimeSpan.FromMilliseconds(300);
        var step = interval ?? TimeSpan.FromMilliseconds(16);
        var started = Stopwatch.GetTimestamp();
        while (!cancellationToken.IsCancellationRequested)
        {
            if (geometry.Caret() is { } now && MovedPast(before, now))
            {
                return now;
            }

            if (Stopwatch.GetElapsedTime(started) + step > limit)
            {
                return null;
            }

            try
            {
                await Task.Delay(step, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The mark window (disc plus <see cref="PanelMargin"/>) right of the caret, vertically centred on it;
    /// left of it when the right side has no room; kept inside the work area. Physical pixels.</summary>
    public static CaretRect WindowFrame(CaretRect caret, CaretRect work, double scale)
    {
        var disc = Disc * scale;
        var inset = EdgeInset * scale;
        var gap = Gap * scale;
        var left = work.X + inset;
        var top = work.Y + inset;
        var right = work.Right - inset;
        var bottom = work.Bottom - inset;
        var x = caret.Right + gap;
        if (x + disc > right)
        {
            x = caret.X - gap - disc;
        }

        x = Math.Max(left, Math.Min(x, right - disc));
        var y = Math.Max(top, Math.Min(caret.MidY - (disc / 2), bottom - disc));
        var margin = PanelMargin * scale;
        return new CaretRect(Math.Round(x - margin), Math.Round(y - margin), Math.Round(disc + (2 * margin)), Math.Round(disc + (2 * margin)));
    }
}
