using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings.Engine;

/// <summary>A transcript from one engine run: the text and, when the engine gives them, timed turns.</summary>
public sealed record MeetingRunTranscript(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)
{
    public static MeetingRunTranscript Of(string text) => new(text, []);
}

// Port of: QueueEngineRunner (Diduny/Core/Services/QueueEngineRunner.swift)
/// <summary>
/// Sends each engine to itself for one queue item. Diduny Cloud takes the stored file (FLAC or WAV); every other
/// engine gets a 16 kHz mono WAV. The app builds it over <c>CloudTranscriptionService</c> and the P5 batch engines;
/// tests pass their own delegates.
/// </summary>
/// <param name="translate">P6 S2: the whole translate step of one run, <c>(engine, model, audio path, target)</c>
/// (Mac <c>QueueEngineRunner.translate</c>: Diduny Cloud one way, Whisper into English, else the engine then the
/// Diduny text step). Null: the engine's transcript, then <paramref name="translateText"/>.</param>
public sealed class MeetingQueueEngineRunner(
    Func<string, bool, IReadOnlyList<string>, CancellationToken, Task<MeetingRunTranscript>> cloud,
    Func<string, string?, string, CancellationToken, Task<MeetingRunTranscript>> batch,
    Func<string, string, CancellationToken, Task<string>>? translateText = null,
    Func<string, string?, string, string, CancellationToken, Task<string>>? translate = null)
{
    /// <summary>Diduny Cloud: <c>(audio path, diarize, hints)</c>.</summary>
    public Func<string, bool, IReadOnlyList<string>, CancellationToken, Task<MeetingRunTranscript>> Cloud { get; } = cloud;

    /// <summary>Any other engine: <c>(engine, model, wav path)</c>.</summary>
    public Func<string, string?, string, CancellationToken, Task<MeetingRunTranscript>> Batch { get; } = batch;

    /// <summary>
    /// P7 B: Diduny Cloud with the recording's linked calendar meeting, so <c>user_context</c> carries its title and names
    /// (Mac <c>transcribeViaJobs(calendarMeeting:)</c>, spec 12 section 3.5). Null: <see cref="Cloud"/>.
    /// </summary>
    public Func<string, bool, IReadOnlyList<string>, Calendar.CalendarMeeting?, CancellationToken, Task<MeetingRunTranscript>>? CloudForMeeting { get; init; }

    public Task<MeetingRunTranscript> TranscribeAsync(string engine, string? model, string audioPath, bool diarize, IReadOnlyList<string> hints, CancellationToken cancellationToken, Calendar.CalendarMeeting? calendarMeeting = null) =>
        engine != MeetingEngineIds.DidunyCloud
            ? Batch(engine, model, audioPath, cancellationToken)
            : CloudForMeeting is { } withMeeting
                ? withMeeting(audioPath, diarize, hints, calendarMeeting, cancellationToken)
                : Cloud(audioPath, diarize, hints, cancellationToken);

    /// <summary>The run's translation into <paramref name="target"/>: the app's translate step when given, else the
    /// engine's transcript then Diduny's text translation.</summary>
    public async Task<MeetingRunTranscript> TranslateAsync(string engine, string? model, string audioPath, string target, CancellationToken cancellationToken)
    {
        if (translate is not null)
        {
            return MeetingRunTranscript.Of(await translate(engine, model, audioPath, target, cancellationToken));
        }

        var transcript
 = await TranscribeAsync(engine, model, audioPath, diarize: false, [], cancellationToken);
        if (translateText is null)
        {
            throw new InvalidOperationException("No translator.");
        }

        return MeetingRunTranscript.Of(await translateText(transcript.Text, target, cancellationToken));
    }

    /// <summary>
    /// The parts in time order: kept live text as it is, every other range through <paramref name="run"/>. A failed range
    /// keeps what is ready and the first error; <paramref name="failedPart"/> (spec 10 §10.1 "[part not transcribed]")
    /// stands in for it, or nothing when null (the Mac). A cancel stops at once.
    /// </summary>
    public static async Task<(string Text, Exception? Error)> ComposePartsAsync(
        IReadOnlyList<MeetingTranscriptPart> parts,
        Func<AudioTrimRange?, string, Task<string>> run,
        string? failedPart = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(run);
        var texts = new List<string>();
        Exception? firstError = null;
        foreach (var part in parts)
        {
            switch (part)
            {
                case MeetingTranscriptPart.LiveText live:
                    texts.Add(live.Text);
                    break;
                case MeetingTranscriptPart.AfterStop afterStop:
                    try
                    {
                        texts.Add(await run(afterStop.Range, afterStop.Engine));
                    }
                    catch (OperationCanceledException ex)
                    {
                        return (string.Join("\n\n", texts), ex);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        firstError ??= ex;
                        if (failedPart is not null)
                        {
                            texts.Add(failedPart);
                        }
                    }

                    break;
                default:
                    break;
            }
        }

        return (string.Join("\n\n", texts), firstError);
    }
}
