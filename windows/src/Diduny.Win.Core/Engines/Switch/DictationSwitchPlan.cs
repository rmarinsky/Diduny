using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines.Switch;

/// <summary>A part of a switched dictation (Swift <c>DictationSwitchPlan.Part</c>).</summary>
public abstract record SwitchPart
{
    private SwitchPart()
    {
    }

    /// <summary>Text the span's live engine produced.</summary>
    public sealed record Live(int Span) : SwitchPart;

    /// <summary>Frames [StartFrame, EndFrame) transcribed by <see cref="Engine"/> after Stop; null end is the end.</summary>
    public sealed record AfterStop(int Span, string Engine, int StartFrame, int? EndFrame) : SwitchPart;
}

/// <summary>A span's text and whether it is already in the target language.</summary>
public sealed record SpanText(string Text, bool Translated);

// Port of: DictationSwitchPlan (Diduny/Core/Providers/DictationSwitchPlan.swift)
/// <summary>How a dictation or translation that changed engine mid-recording gets its text at Stop. Pure. The spans
/// come from <see cref="MeetingSwitchMachine.History"/>, so a failed or cancelled switch leaves one span.</summary>
public static class DictationSwitchPlan
{
    /// <summary>What a pick in the panel runs. Parakeet and an ElevenLabs model without realtime have no live text; a
    /// translation has no Whisper preview, as at Start.</summary>
    public static MeetingEngineTarget Target(string engine, bool elevenLabsLive, bool translating) => engine switch
    {
        MeetingEngineIds.Parakeet => MeetingEngineTarget.AfterStopOnly(engine),
        MeetingEngineIds.ElevenLabs => elevenLabsLive ? MeetingEngineTarget.Live(engine) : MeetingEngineTarget.AfterStopOnly(engine),
        MeetingEngineIds.Whisper => translating ? MeetingEngineTarget.AfterStopOnly(engine) : MeetingEngineTarget.Live(engine),
        _ => MeetingEngineTarget.Live(engine),
    };

    /// <summary>Whisper's live text is a preview, so its span is transcribed after Stop like an engine without live text.</summary>
    public static bool TranscribesAfterStop(MeetingEngineTarget target) =>
        !target.IsLive || target.Engine == MeetingEngineIds.Whisper;

    public static IReadOnlyList<SwitchPart> Parts(IReadOnlyList<MeetingEngineSpan> history)
    {
        var parts = new List<SwitchPart>(history.Count);
        for (var index = 0; index < history.Count; index++)
        {
            var span = history[index];
            int? end = index + 1 < history.Count ? history[index + 1].StartFrame : null;
            parts.Add(TranscribesAfterStop(span.Target)
                ? new SwitchPart.AfterStop(index, span.Target.Engine, span.StartFrame, end)
                : new SwitchPart.Live(index));
        }

        return parts;
    }

    /// <summary>The parts in recording order, one space between them.</summary>
    public static string Compose(IEnumerable<string> texts) =>
        string.Join(' ', texts.Select(t => t.Trim()).Where(t => t.Length > 0));

    /// <summary>The engine for a whole-recording fallback: <paramref name="preferred"/>, unless a local engine was used and
    /// <paramref name="preferred"/> is not local; then that local engine, so audio captured under a local engine is never
    /// uploaded.</summary>
    public static string WholeFallbackEngine(IReadOnlyList<string> used, string preferred)
    {
        if (RunsLocally(preferred) || used.FirstOrDefault(RunsLocally) is not { } local)
        {
            return preferred;
        }

        return local;
    }

    /// <summary>Engines whose audio never leaves this PC.</summary>
    public static bool RunsLocally(string engine) => engine is not (MeetingEngineIds.DidunyCloud or MeetingEngineIds.ElevenLabs);

    /// <summary>
    /// The text of every part, in order. Span 0 that produced nothing live is transcribed from its own audio by its own
    /// engine. A part that fails becomes <paramref name="failedMarker"/>; the others are kept. <paramref name="slice"/>
    /// null (a layout the cut cannot range): the whole recording, by <see cref="WholeFallbackEngine"/>.
    /// </summary>
    public static async Task<IReadOnlyList<SpanText>> CollectAsync(
        IReadOnlyList<MeetingEngineSpan> history,
        IReadOnlyDictionary<int, SpanText> liveTexts,
        byte[] audio,
        string failedMarker,
        Func<string, byte[], CancellationToken, Task<string>> transcribe,
        CancellationToken cancellationToken,
        Func<byte[], int, int?, byte[]?>? slice = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(liveTexts);
        ArgumentNullException.ThrowIfNull(transcribe);
        slice ??= (data, from, to) => WavSlice.Slice(data, from, to);
        var texts = new List<SpanText>();
        var engines = history.Select(span => span.Target.Engine).ToList();
        foreach (var original in Parts(history))
        {
            var part = original;
            if (part is SwitchPart.Live { Span: 0 } && (liveTexts.GetValueOrDefault(0)?.Text ?? string.Empty).Length == 0)
            {
                int? end = history.Count > 1 ? history[1].StartFrame : null;
                part = new SwitchPart.AfterStop(0, engines[0], 0, end);
            }

            switch (part)
            {
                case SwitchPart.Live live:
                    texts.Add(liveTexts.GetValueOrDefault(live.Span) ?? new SpanText(string.Empty, false));
                    break;
                case SwitchPart.AfterStop after:
                    if (after.EndFrame is { } to && to <= after.StartFrame)
                    {
                        continue;
                    }

                    if (slice(audio, after.StartFrame, after.EndFrame) is not { } audioPart)
                    {
                        var whole = WholeFallbackEngine(engines, engines.Count > 0 ? engines[^1] : after.Engine);
                        try
                        {
                            return [new SpanText(await transcribe(whole, audio, cancellationToken), false)];
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            return [new SpanText(failedMarker, true)];
                        }
                    }

                    try
                    {
                        texts.Add(new SpanText(await transcribe(after.Engine, audioPart, cancellationToken), false));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Not translated later: the marker stays as it is.
                        texts.Add(new SpanText(failedMarker, true));
                    }

                    break;
            }
        }

        return texts;
    }
}
