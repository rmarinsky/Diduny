using System.Globalization;
using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Processing;

// Port of: ProcessingBoard (Diduny/Core/Services/ProcessingBoard.swift), without notes (P7).
/// <summary>
/// What Diduny is doing with each recording right now: transcribing or translating. The queues report here; the tray
/// "Working on" block reads it (spec 11 section 9.1). Transcription and translation of one recording share one place.
/// Thread-safe.
/// </summary>
public sealed class ProcessingBoard(TimeProvider? clock = null) : IProcessingBoard
{
    /// <summary>Port of: RecordingQueueService.cloudLaneLimit: cloud jobs at once.</summary>
    public const int CloudLaneLimit = 3;

    /// <summary>Port of: CloudTranscriptionEstimate.maxFraction: cloud progress is an estimate and never passes 95%.</summary>
    public const double CloudMaxFraction = 0.95;

    /// <summary>Port of: the menu title cut in StatusMenuBuilder.workItems: longer than 40 → 39 + "…".</summary>
    public const int MaxTitleLength = 40;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Work> entries = [];

    /// <summary>A start, a progress change or a finish. Any thread.</summary>
    public event Action? Changed;

    public bool IsEmpty
    {
        get
        {
            lock (gate)
            {
                return entries.Count == 0;
            }
        }
    }

    /// <summary>Recordings being worked on, oldest start first.</summary>
    public IReadOnlyList<(Guid Id, Work Work)> Ordered
    {
        get
        {
            lock (gate)
            {
                return [.. entries.Select(e => (e.Key, e.Value)).OrderBy(e => e.Value.StartedAt)];
            }
        }
    }

    /// <summary>Port of: RecordingQueueService.laneHasRoom: on this PC one recording at a time, cloud up to three.</summary>
    public static bool LaneHasRoom(WorkLane lane, IEnumerable<WorkLane> running) =>
        lane == WorkLane.OnThisPc
            ? !running.Contains(WorkLane.OnThisPc)
            : running.Count(l => l == WorkLane.Cloud) < CloudLaneLimit;

    public Work? WorkFor(Guid recordingId)
    {
        lock (gate)
        {
            return entries.GetValueOrDefault(recordingId);
        }
    }

    public void Start(Guid recordingId, WorkKind kind, WorkLane lane)
    {
        lock (gate)
        {
            entries[recordingId] = new Work(kind, lane, clock.GetUtcNow(), null);
        }

        Changed?.Invoke();
    }

    /// <summary>Mac <c>update(_:progress:)</c>: the work of this recording, whatever its kind; nothing when none runs.</summary>
    public void Update(Guid recordingId, WorkKind kind, double? fraction)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(recordingId, out var work) || work.Fraction == fraction)
            {
                return;
            }

            entries[recordingId] = work with { Fraction = fraction };
        }

        Changed?.Invoke();
    }

    /// <summary>Ends only this kind of work: a finished translation never clears a transcription that runs.</summary>
    public void Finish(Guid recordingId, WorkKind kind)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(recordingId, out var work) || work.Kind != kind)
            {
                return;
            }

            entries.Remove(recordingId);
        }

        Changed?.Invoke();
    }

    /// <summary>The resource key of the line: <c>Transcribing "%@" on this PC</c> and the three others (spec 11 section 9.1).</summary>
    public static string LineKey(Work work) => (work.Kind, work.Lane) switch
    {
        (WorkKind.Transcription, WorkLane.OnThisPc) => "Tray_WorkTranscribingOnThisPc",
        (WorkKind.Transcription, _) => "Tray_WorkTranscribingInCloud",
        (_, WorkLane.OnThisPc) => "Tray_WorkTranslatingOnThisPc",
        _ => "Tray_WorkTranslatingInCloud",
    };

    /// <summary>Port of: QueueProgressFormatter.percent: whole percent rounded down; cloud capped at 95%; null when unknown.</summary>
    public static int? Percent(Work work)
    {
        if (work.Fraction is not { } fraction || double.IsNaN(fraction))
        {
            return null;
        }

        var capped = work.Lane == WorkLane.Cloud ? Math.Min(fraction, CloudMaxFraction) : fraction;
        return (int)Math.Floor(Math.Clamp(capped, 0, 1) * 100);
    }

    /// <summary>The row title: the display title, else <paramref name="fallback"/> ("Recording"); over 40 characters → 39 + "…".</summary>
    public static string ShortTitle(string? title, string fallback)
    {
        var text = string.IsNullOrEmpty(title) ? fallback : title;
        var info = new StringInfo(text);
        return info.LengthInTextElements > MaxTitleLength ? info.SubstringByTextElements(0, MaxTitleLength - 1) + "…" : text;
    }

    // Port of: ProcessingBoard.Work
    /// <param name="Fraction">0...1, or null when unknown.</param>
    public sealed record Work(WorkKind Kind, WorkLane Lane, DateTimeOffset StartedAt, double? Fraction);
}
