using System.Globalization;

namespace Diduny.Win.Core.Library.Trim;

// Port of: AudioTrimEditorState (Diduny/Features/RecordingsLibrary/AudioTrimEditorState.swift)
/// <summary>
/// The trim editor's selection with undo and redo (spec 12 section 9.1). A drag between <see cref="BeginGesture"/>
/// and <see cref="EndGesture"/> is one undo step. The Start and End fields keep a draft text while it does not parse.
/// </summary>
public sealed class AudioTrimEditorState
{
    private readonly AudioTrimRange savedRange;
    private readonly List<Snapshot> undoStates = [];
    private readonly List<Snapshot> redoStates = [];
    private Snapshot? gestureStart;

    public AudioTrimEditorState(double duration, AudioTrimRange? savedRange)
    {
        Duration = duration;
        var original = new AudioTrimRange { StartSeconds = 0, EndSeconds = duration };
        var initial = savedRange is { } saved && saved.IsValid(duration) ? saved : original;
        this.savedRange = initial;
        Range = initial;
        StartText = Format(initial.StartSeconds);
        EndText = Format(initial.EndSeconds);
    }

    public double Duration { get; }

    public AudioTrimRange Range { get; private set; }

    public string StartText { get; private set; }

    public string EndText { get; private set; }

    public bool IsDirty => Range != savedRange || StartText != Format(savedRange.StartSeconds) || EndText != Format(savedRange.EndSeconds);

    public bool HasInvalidTime => ParsedFields is null;

    public bool CanUndo => undoStates.Count > 0 || (gestureStart is { } start && start != Current);

    public bool CanRedo => redoStates.Count > 0;

    /// <summary>The range to save; null for the full original.</summary>
    public AudioTrimRange? RangeToSave => Range.StartSeconds == 0 && Range.EndSeconds == Duration ? null : Range;

    /// <summary>Minimum selection: <c>min(0.01 s, duration / 2)</c>.</summary>
    public double MinimumLength => Math.Min(0.01, Duration / 2);

    private Snapshot Current => new(Range, StartText, EndText);

    public void BeginGesture()
    {
        EndGesture();
        gestureStart = Current;
    }

    public void EndGesture()
    {
        if (gestureStart is { } previous && previous != Current)
        {
            undoStates.Add(previous);
        }

        gestureStart = null;
    }

    public void SetStart(double value)
    {
        if (!double.IsFinite(value))
        {
            return;
        }

        Change(new AudioTrimRange
        {
            StartSeconds = Math.Max(0, Math.Min(value, Range.EndSeconds - MinimumLength)),
            EndSeconds = Range.EndSeconds,
        });
    }

    public void SetEnd(double value)
    {
        if (!double.IsFinite(value))
        {
            return;
        }

        Change(new AudioTrimRange
        {
            StartSeconds = Range.StartSeconds,
            EndSeconds = Math.Min(Duration, Math.Max(value, Range.StartSeconds + MinimumLength)),
        });
    }

    /// <summary>Applies a typed time when it parses and keeps the range valid.</summary>
    public bool SetTime(string text, bool isStart)
    {
        if (Parse(text) is not { } value)
        {
            return false;
        }

        var next = new AudioTrimRange
        {
            StartSeconds = isStart ? value : Range.StartSeconds,
            EndSeconds = isStart ? Range.EndSeconds : value,
        };
        if (!next.IsValid(Duration))
        {
            return false;
        }

        Change(next);
        return true;
    }

    /// <summary>A keystroke in a time field: the draft text is kept; the range follows when both fields parse.</summary>
    public void EditTime(string text, bool isStart)
    {
        var previous = Current;
        if (isStart)
        {
            StartText = text;
        }
        else
        {
            EndText = text;
        }

        if (ParsedFields is { } next)
        {
            Range = next;
        }

        RecordChange(previous);
    }

    /// <summary>Enter or focus loss: false while a field does not parse.</summary>
    public bool CommitTimeFields()
    {
        if (ParsedFields is not { } next)
        {
            return false;
        }

        var previous = Current;
        Range = next;
        SynchronizeFields();
        RecordChange(previous);
        EndGesture();
        return true;
    }

    public void RestoreOriginal() => Change(new AudioTrimRange { StartSeconds = 0, EndSeconds = Duration });

    public void Cancel()
    {
        Range = savedRange;
        SynchronizeFields();
        undoStates.Clear();
        redoStates.Clear();
        gestureStart = null;
    }

    public void Undo()
    {
        EndGesture();
        if (undoStates.Count == 0)
        {
            return;
        }

        var previous = undoStates[^1];
        undoStates.RemoveAt(undoStates.Count - 1);
        redoStates.Add(Current);
        Apply(previous);
    }

    public void Redo()
    {
        EndGesture();
        if (redoStates.Count == 0)
        {
            return;
        }

        var next = redoStates[^1];
        redoStates.RemoveAt(redoStates.Count - 1);
        undoStates.Add(Current);
        Apply(next);
    }

    /// <summary><c>hh:mm:ss</c>, or <c>hh:mm:ss.fff</c> when there is a fraction.</summary>
    public static string Format(double value)
    {
        if (!double.IsFinite(value) || value < 0 || value >= long.MaxValue)
        {
            return "00:00:00";
        }

        var seconds = (long)value;
        if (Math.Abs(value - seconds) > 0.0001)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00.000}", seconds / 3600, seconds / 60 % 60, value % 60);
        }

        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", seconds / 3600, seconds / 60 % 60, seconds % 60);
    }

    /// <summary>Three colon-separated parts: whole hours, whole minutes under 60, seconds under 60.</summary>
    public static double? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split(':');
        if (parts.Length != 3
            || ParseNumber(parts[0]) is not { } h
            || ParseNumber(parts[1]) is not { } m
            || ParseNumber(parts[2]) is not { } s)
        {
            return null;
        }

        if (h < 0 || Math.Round(h) != h || m < 0 || m >= 60 || Math.Round(m) != m || s < 0 || s >= 60)
        {
            return null;
        }

        return h * 3600 + m * 60 + s;
    }

    private static double? ParseNumber(string text) =>
        double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value)
            ? value
            : null;

    private AudioTrimRange? ParsedFields
    {
        get
        {
            var start = StartText == Format(Range.StartSeconds) ? Range.StartSeconds : Parse(StartText);
            var end = EndText == Format(Range.EndSeconds) ? Range.EndSeconds : Parse(EndText);
            if (start is not { } s || end is not { } e)
            {
                return null;
            }

            var candidate = new AudioTrimRange { StartSeconds = s, EndSeconds = e };
            return candidate.IsValid(Duration) ? candidate : null;
        }
    }

    private void Apply(Snapshot state)
    {
        Range = state.Range;
        StartText = state.StartText;
        EndText = state.EndText;
    }

    private void Change(AudioTrimRange next)
    {
        if (!next.IsValid(Duration))
        {
            return;
        }

        var previous = Current;
        Range = next;
        SynchronizeFields();
        RecordChange(previous);
    }

    private void RecordChange(Snapshot previous)
    {
        if (previous == Current)
        {
            return;
        }

        if (gestureStart is null)
        {
            undoStates.Add(previous);
        }

        redoStates.Clear();
    }

    private void SynchronizeFields()
    {
        StartText = Format(Range.StartSeconds);
        EndText = Format(Range.EndSeconds);
    }

    private readonly record struct Snapshot(AudioTrimRange Range, string StartText, string EndText);
}
