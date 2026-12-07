using Diduny.Win.Core.Calendar;

namespace Diduny.Win.Core.Library.Day;

// Port of: NotesZoom (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>How finely loose voice notes are grouped. Zoomed out, by clock half-hour; zoomed in, finer, down to single notes.</summary>
public enum NotesZoom
{
    HalfHour,
    QuarterHour,
    TenMinutes,
    FiveMinutes,
    Single,
}

public static class NotesZoomExtensions
{
    /// <summary>Bucket length in minutes; null shows every note on its own.</summary>
    public static int? BucketMinutes(this NotesZoom zoom) => zoom switch
    {
        NotesZoom.HalfHour => 30,
        NotesZoom.QuarterHour => 15,
        NotesZoom.TenMinutes => 10,
        NotesZoom.FiveMinutes => 5,
        _ => null,
    };

    /// <summary>Height of one hour on the scale, in epx.</summary>
    public static double HourHeight(this NotesZoom zoom) => zoom switch
    {
        NotesZoom.HalfHour => 96,
        NotesZoom.QuarterHour => 144,
        NotesZoom.TenMinutes => 216,
        NotesZoom.FiveMinutes => 384,
        _ => 576,
    };

    public static NotesZoom? ZoomedIn(this NotesZoom zoom) => zoom == NotesZoom.Single ? null : zoom + 1;

    public static NotesZoom? ZoomedOut(this NotesZoom zoom) => zoom == NotesZoom.HalfHour ? null : zoom - 1;
}

// Port of: RecordingsDayGroupInput (Diduny/Features/RecordingsLibrary/RecordingsDay.swift). Groups come in P9.
public sealed record RecordingsDayGroupInput(Guid Id, string Name, IReadOnlyList<Guid> RecordingIds);

// Port of: RecordingsDay.Span
/// <summary>A recording's exact place on the scale, in wall-clock minutes from midnight (fractional).</summary>
public sealed record DaySpan(Recording Recording, double Start, double End);

// Port of: RecordingsDay.Event
public sealed record DayEvent(CalendarMeeting Meeting, IReadOnlyList<Recording> Attached, IReadOnlyList<DaySpan> Spans)
{
    /// <summary>Event key plus start: two days of a repeating event never merge.</summary>
    public string Key => RecordingCalendar.ReminderKey(Meeting);
}

// Port of: RecordingsDay.NotesGroup
public sealed record DayNotesGroup(string Key, int BucketStartMinute, int BucketMinutes, IReadOnlyList<Recording> Recordings);

// Port of: RecordingsDay.Group
public sealed record DayGroup(Guid Id, string Name, IReadOnlyList<Recording> Recordings, IReadOnlyList<DaySpan> Spans);

// Port of: RecordingsDay.Item
public abstract record DayItem(double StartMinute, double EndMinute)
{
    public abstract string Id { get; }

    public bool IsEvent => this is EventItem;

    /// <summary>Recordings placed inside the block at their real times (events and groups).</summary>
    public virtual IReadOnlyList<DaySpan>? ChildSpans => null;

    /// <summary>Every recording the item shows, in time order.</summary>
    public abstract IReadOnlyList<Recording> Recordings { get; }

    public sealed record EventItem(DayEvent Event, double StartMinute, double EndMinute) : DayItem(StartMinute, EndMinute)
    {
        public override string Id => "event:" + Event.Key;

        public override IReadOnlyList<DaySpan>? ChildSpans => Event.Spans;

        public override IReadOnlyList<Recording> Recordings => Event.Attached;
    }

    public sealed record RecordingItem(Recording Recording, double StartMinute, double EndMinute) : DayItem(StartMinute, EndMinute)
    {
        public override string Id => "recording:" + RecordingsDay.UuidString(Recording.Id);

        public override IReadOnlyList<Recording> Recordings => [Recording];
    }

    public sealed record NotesItem(DayNotesGroup Group, double StartMinute, double EndMinute) : DayItem(StartMinute, EndMinute)
    {
        public override string Id => "notes:" + Group.Key;

        public override IReadOnlyList<Recording> Recordings => Group.Recordings;
    }

    public sealed record GroupItem(DayGroup Group, double StartMinute, double EndMinute) : DayItem(StartMinute, EndMinute)
    {
        public override string Id => "group:" + RecordingsDay.UuidString(Group.Id);

        public override IReadOnlyList<DaySpan>? ChildSpans => Group.Spans;

        public override IReadOnlyList<Recording> Recordings => Group.Recordings;
    }
}

// Port of: RecordingsDay (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>
/// One day of the Calendar view: events with their recordings inside, unattached recordings beside them, dictations
/// grouped by the zoom level, imported files listed apart. Times are wall-clock minutes in <c>zone</c> (DST safe).
/// </summary>
public sealed record RecordingsDay(IReadOnlyList<DayItem> Items, IReadOnlyList<Recording> Files)
{
    public static readonly RecordingsDay Empty = new([], []);

    public bool IsEmpty => Items.Count == 0 && Files.Count == 0;

    internal static string UuidString(Guid id) => id.ToString("D").ToUpperInvariant();

    public static RecordingsDay Build(
        DateTimeOffset day,
        IReadOnlyList<Recording> recordings,
        IReadOnlyList<CalendarMeeting> events,
        IReadOnlyList<RecordingsDayGroupInput>? groups,
        NotesZoom zoom,
        TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var dayStart = DayTime.StartOfDay(day, zone);
        var dayEnd = DayTime.AddDays(dayStart, 1, zone);

        // Wall-clock minutes, so hour labels stay right on a 23- or 25-hour DST day; outside the day, real time.
        double Minute(DateTimeOffset date)
        {
            if (date < dayStart)
            {
                return (date - dayStart).TotalMinutes;
            }

            if (date >= dayEnd)
            {
                return (24 * 60) + (date - dayEnd).TotalMinutes;
            }

            return TimeZoneInfo.ConvertTime(date, zone).TimeOfDay.TotalMinutes;
        }

        DaySpan SpanOf(Recording recording)
        {
            var start = Minute(recording.CreatedAt);
            return new DaySpan(recording, start, Math.Min(24 * 60, start + (Math.Max(0, recording.DurationSeconds) / 60)));
        }

        var dayRecordings = recordings
            .Where(r => r.CreatedAt >= dayStart && r.CreatedAt < dayEnd)
            .OrderBy(r => r.CreatedAt)
            .ToList();
        var files = dayRecordings.Where(r => r.Type == RecordingType.FileTranscription).ToList();
        var timed = dayRecordings.Where(r => r.Type != RecordingType.FileTranscription).ToList();

        // Live events plus the copies stored in linked recordings, so a linked event shows without calendar access.
        var meetings = new Dictionary<string, CalendarMeeting>(StringComparer.Ordinal);
        foreach (var meeting in events.Concat(timed.Select(RecordingCalendar.Meeting).OfType<CalendarMeeting>()))
        {
            var key = RecordingCalendar.ReminderKey(meeting);
            if (!meeting.Cancelled && !meeting.AllDay && meeting.Start < dayEnd && meeting.End > dayStart && !meetings.ContainsKey(key))
            {
                meetings[key] = meeting;
            }
        }

        var attached = new Dictionary<string, List<Recording>>(StringComparer.Ordinal);
        var used = new HashSet<Guid>();
        var meetingList = meetings.Values.ToList();
        foreach (var recording in timed)
        {
            if (EventKey(recording, meetingList) is not { } key)
            {
                continue;
            }

            if (!attached.TryGetValue(key, out var list))
            {
                attached[key] = list = [];
            }

            list.Add(recording);
            used.Add(recording.Id);
        }

        var items = new List<DayItem>();
        foreach (var (key, meeting) in meetings)
        {
            var start = Math.Max(0, Minute(meeting.Start));
            var end = Math.Min(24 * 60, Math.Max(Minute(meeting.End), start));
            var members = attached.TryGetValue(key, out var list) ? list : [];
            items.Add(new DayItem.EventItem(new DayEvent(meeting, members, [.. members.Select(SpanOf)]), start, end));
        }

        (double Start, double End) Span(IReadOnlyList<Recording> members)
        {
            var spans = members.Select(SpanOf).ToList();
            var start = spans.Count == 0 ? 0 : spans.Min(s => s.Start);
            return (start, Math.Max(spans.Count == 0 ? start : spans.Max(s => s.End), start));
        }

        var timedById = new Dictionary<Guid, Recording>();
        foreach (var recording in timed)
        {
            timedById.TryAdd(recording.Id, recording);
        }

        foreach (var group in groups ?? [])
        {
            var members = group.RecordingIds
                .Select(id => timedById.GetValueOrDefault(id))
                .OfType<Recording>()
                .Where(r => !used.Contains(r.Id))
                .OrderBy(r => r.CreatedAt)
                .ToList();
            if (members.Count <= 1)
            {
                continue;
            }

            members.ForEach(r => used.Add(r.Id));
            var (start, end) = Span(members);
            items.Add(new DayItem.GroupItem(new DayGroup(group.Id, group.Name, members, [.. members.Select(SpanOf)]), start, end));
        }

        var loose = timed.Where(r => !used.Contains(r.Id)).ToList();
        var notes = loose.Where(IsVoiceNote).ToList();
        if (zoom.BucketMinutes() is int bucket)
        {
            foreach (var bucketGroup in notes.GroupBy(r => (int)Math.Floor(Minute(r.CreatedAt)) / bucket))
            {
                var sorted = bucketGroup.OrderBy(r => r.CreatedAt).ToList();
                var (start, end) = Span(sorted);
                if (sorted.Count == 1)
                {
                    items.Add(new DayItem.RecordingItem(sorted[0], start, end));
                }
                else
                {
                    var bucketStart = bucketGroup.Key * bucket;
                    var key = $"{dayStart.ToUnixTimeSeconds()}-{bucket}-{bucketStart}";
                    items.Add(new DayItem.NotesItem(new DayNotesGroup(key, bucketStart, bucket, sorted), start, end));
                }
            }
        }
        else
        {
            foreach (var note in notes)
            {
                var (start, end) = Span([note]);
                items.Add(new DayItem.RecordingItem(note, start, end));
            }
        }

        foreach (var recording in loose.Where(r => !IsVoiceNote(r)))
        {
            var (start, end) = Span([recording]);
            items.Add(new DayItem.RecordingItem(recording, start, end));
        }

        items.Sort((lhs, rhs) => lhs.StartMinute != rhs.StartMinute
            ? lhs.StartMinute.CompareTo(rhs.StartMinute)
            : string.CompareOrdinal(lhs.Id, rhs.Id));
        return new RecordingsDay(items, files);
    }

    /// <summary>
    /// The event a linked recording sits in: the same occurrence (event key plus start), or the same event whose time
    /// contains the recording's START (continuing past the end is fine). Unlinked recordings sit beside events.
    /// </summary>
    public static string? EventKey(Recording recording, IReadOnlyList<CalendarMeeting> meetings)
    {
        if (RecordingCalendar.Meeting(recording) is not { } linked)
        {
            return null;
        }

        var linkedKey = RecordingCalendar.ReminderKey(linked);
        if (meetings.Any(m => RecordingCalendar.ReminderKey(m) == linkedKey))
        {
            return linkedKey;
        }

        return meetings.FirstOrDefault(m => m.Id == linked.Id && recording.CreatedAt >= m.Start && recording.CreatedAt < m.End) is { } meeting
            ? RecordingCalendar.ReminderKey(meeting)
            : null;
    }

    /// <summary>Events of the day whose time contains the recording's start, for the "Attach" button.</summary>
    public static IReadOnlyList<CalendarMeeting> OverlappingEvents(Recording recording, IReadOnlyList<DayItem> items)
    {
        if (RecordingCalendar.Meeting(recording) is not null || !CanAttachCalendarEvent(recording.Type))
        {
            return [];
        }

        return [.. items.OfType<DayItem.EventItem>()
            .Select(i => i.Event.Meeting)
            .Where(m => recording.CreatedAt >= m.Start && recording.CreatedAt < m.End)];
    }

    /// <summary>Port of: Recording.isVoiceNote.</summary>
    public static bool IsVoiceNote(Recording recording) => recording.Type is RecordingType.Voice or RecordingType.Translation;

    /// <summary>Port of: Recording.needsTranscript.</summary>
    public static bool NeedsTranscript(Recording recording) =>
        recording.DisplayTranscriptText is null && recording.Status != ProcessingStatus.Processing && !recording.Status.IsInProgressCapture();

    /// <summary>Port of: RecordingType.canAttachCalendarEvent. Meetings and voice notes can; imported files cannot.</summary>
    public static bool CanAttachCalendarEvent(RecordingType type) => type != RecordingType.FileTranscription;
}

// Port of: RecordingsDayPlacement (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>
/// Time-accurate placement: a block starts at its start time and is as tall as it lasts. A block shorter than
/// <see cref="MinimumHeight"/> is drawn at that height, with <see cref="DayFrame.TrueHeight"/> showing the real span.
/// Blocks whose drawn rectangles overlap stand side by side in lanes.
/// </summary>
public sealed record RecordingsDayPlacement(
    int StartHour,
    double HourHeight,
    IReadOnlyList<DayFrame> Frames,
    IReadOnlyList<DayOverflow> Overflow,
    IReadOnlyList<DayHourLine> Hours,
    double Height)
{
    public const double MinimumHeight = 30;

    /// <summary>Narrowest lane that still reads: titles never set one letter per line.</summary>
    public const double MinimumLaneWidth = 120;

    public const double MinimumChildLaneWidth = 64;

    public const double LaneGap = 4;

    public static double Y(double minute, int startHour, double hourHeight) => (minute - (startHour * 60)) / 60 * hourHeight;

    /// <summary>Height from duration, and the drawn height with the minimum applied.</summary>
    public static (double Drawn, double True) Heights(double start, double end, double hourHeight, double minimum = MinimumHeight)
    {
        var real = Math.Max(0, end - start) / 60 * hourHeight;
        return (Math.Max(real, minimum), real);
    }

    /// <summary>Lanes for spans in one column: greedy first free lane; a cluster of touching spans shares a lane count.</summary>
    public static Dictionary<string, (int Lane, int Lanes)> Lanes(IEnumerable<(string Id, double Top, double Bottom)> spans)
    {
        var result = new Dictionary<string, (int Lane, int Lanes)>(StringComparer.Ordinal);
        var cluster = new List<(string Id, int Lane)>();
        var laneBottoms = new List<double>();
        var clusterBottom = double.NegativeInfinity;

        void Close()
        {
            foreach (var entry in cluster)
            {
                result[entry.Id] = (entry.Lane, laneBottoms.Count);
            }

            cluster.Clear();
            laneBottoms.Clear();
        }

        foreach (var span in spans.OrderBy(s => s.Top).ThenBy(s => s.Id, StringComparer.Ordinal))
        {
            if (span.Top >= clusterBottom)
            {
                Close();
            }

            var lane = laneBottoms.FindIndex(b => b <= span.Top);
            if (lane < 0)
            {
                lane = laneBottoms.Count;
                laneBottoms.Add(span.Bottom);
            }
            else
            {
                laneBottoms[lane] = span.Bottom;
            }

            cluster.Add((span.Id, lane));
            clusterBottom = Math.Max(clusterBottom, span.Bottom);
        }

        Close();
        return result;
    }

    public static int MaxLanes(double width, double minimumLaneWidth)
    {
        if (!double.IsFinite(width))
        {
            return int.MaxValue; // No width given: every lane fits.
        }

        return Math.Max(1, (int)((width + LaneGap) / (minimumLaneWidth + LaneGap)));
    }

    /// <summary>Keeps lanes below <paramref name="maxLanes"/>; the rest are hidden and listed as "+N" at the top of the first hidden one.</summary>
    public static (IReadOnlyList<DayFrame> Frames, IReadOnlyList<DayOverflow> Overflow) Fit(IReadOnlyList<DayFrame> frames, int maxLanes)
    {
        var visible = new List<DayFrame>();
        var hidden = new List<DayFrame>();
        foreach (var frame in frames)
        {
            if (frame.Column >= maxLanes)
            {
                hidden.Add(frame);
                continue;
            }

            visible.Add(frame with { Columns = Math.Min(frame.Columns, maxLanes) });
        }

        var overflow = new List<DayOverflow>();
        var bottom = double.NegativeInfinity;
        foreach (var frame in hidden.OrderBy(f => f.Top))
        {
            if (overflow.Count > 0 && frame.Top < bottom)
            {
                var last = overflow[^1];
                overflow[^1] = new DayOverflow(last.Top, [.. last.Ids, frame.Id]);
            }
            else
            {
                overflow.Add(new DayOverflow(frame.Top, [frame.Id]));
            }

            bottom = Math.Max(bottom, frame.Top + frame.Height);
        }

        return (visible, overflow);
    }

    /// <summary>
    /// <paramref name="nowMinute"/> is the current minute of today. The scale then runs at least from that hour through
    /// the current time, so the day does not stop at the last block.
    /// </summary>
    public static RecordingsDayPlacement Place(
        IReadOnlyList<DayItem> items,
        double hourHeight,
        double minimumHeight = MinimumHeight,
        double width = double.PositiveInfinity,
        double minimumLaneWidth = MinimumLaneWidth,
        double? nowMinute = null)
    {
        double? earliestItem = items.Count == 0 ? null : items.Min(i => i.StartMinute);
        if ((earliestItem ?? nowMinute) is not double anchor)
        {
            return new RecordingsDayPlacement(0, hourHeight, [], [], [], 0);
        }

        var earliest = Math.Min(anchor, nowMinute ?? anchor);
        var startHour = Math.Min(23, Math.Max(0, (int)Math.Floor(earliest / 60)));
        var drawn = new Dictionary<string, (double Top, double Height, double True)>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var top = Y(item.StartMinute, startHour, hourHeight);
            var size = Heights(item.StartMinute, item.EndMinute, hourHeight, minimumHeight);
            var drawnHeight = size.Drawn;
            if (item.ChildSpans is { } spans)
            {
                // An attached recording that runs past the event's end stays inside the event's column.
                var inner = Children(spans, item.StartMinute, hourHeight, minimumHeight);
                var innerBottom = inner.Count == 0 ? 0 : inner.Max(f => f.Top + f.Height);
                drawnHeight = Math.Max(drawnHeight, innerBottom);
            }

            drawn[item.Id] = (top, drawnHeight, size.True);
        }

        var lanes = Lanes(drawn.Select(d => (d.Key, d.Value.Top, d.Value.Top + d.Value.Height)));
        var all = items.Select(item =>
        {
            var box = drawn[item.Id];
            var lane = lanes.TryGetValue(item.Id, out var l) ? l : (0, 1);
            return new DayFrame(item.Id, box.Top, box.Height, box.True, lane.Item1, lane.Item2);
        }).ToList();
        var (frames, overflow) = Fit(all, MaxLanes(width, minimumLaneWidth));
        var lastMinute = items.Count == 0 ? anchor : items.Max(i => i.EndMinute);
        var latest = Math.Max(lastMinute, nowMinute ?? lastMinute);
        var endHour = Math.Min(24, Math.Max(startHour + 1, (int)Math.Ceiling(latest / 60)));
        var hours = Enumerable.Range(startHour, endHour - startHour + 1)
            .Select(h => new DayHourLine(h, Y(h * 60, startHour, hourHeight)))
            .ToList();
        var height = Math.Max(hours.Count == 0 ? 0 : hours[^1].Y, frames.Count == 0 ? 0 : frames.Max(f => f.Top + f.Height)) + 8;
        return new RecordingsDayPlacement(startHour, hourHeight, frames, overflow, hours, height);
    }

    /// <summary>
    /// Recordings inside an event or group, relative to its top, at their real times, in lanes. <paramref name="topInset"/>
    /// keeps a stacked event title readable: a recording starting under it begins below the title and still ends at its
    /// true time.
    /// </summary>
    public static IReadOnlyList<DayFrame> Children(
        IReadOnlyList<DaySpan> spans,
        double containerStart,
        double hourHeight,
        double minimumHeight = MinimumHeight,
        double topInset = 0)
    {
        var boxes = spans.Select(span =>
        {
            var size = Heights(span.Start, span.End, hourHeight, minimumHeight);
            var realTop = (span.Start - containerStart) / 60 * hourHeight;
            var top = Math.Max(realTop, topInset);
            var bottom = Math.Max(realTop + size.Drawn, top + minimumHeight);
            return (Id: RecordingsDay.UuidString(span.Recording.Id), Top: top, Height: bottom - top, True: Math.Min(size.True, bottom - top));
        }).ToList();
        var lanes = Lanes(boxes.Select(b => (b.Id, b.Top, b.Top + b.Height)));
        return [.. boxes.Select(box =>
        {
            var lane = lanes.TryGetValue(box.Id, out var l) ? l : (0, 1);
            return new DayFrame(box.Id, box.Top, box.Height, box.True, lane.Item1, lane.Item2);
        })];
    }
}

// Port of: RecordingsDayPlacement.Frame
public sealed record DayFrame(string Id, double Top, double Height, double TrueHeight, int Column, int Columns);

// Port of: RecordingsDayPlacement.HourLine
public sealed record DayHourLine(int Hour, double Y);

// Port of: RecordingsDayPlacement.Overflow
public sealed record DayOverflow(double Top, IReadOnlyList<string> Ids)
{
    public bool Equals(DayOverflow? other) => other is not null && Top == other.Top && Ids.SequenceEqual(other.Ids);

    public override int GetHashCode() => HashCode.Combine(Top, Ids.Count);
}

// Port of: RecordingsProcessingState (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>What the day shows while a recording is worked on, read from the stored status.</summary>
public enum RecordingsProcessingState
{
    None,
    Working,
    Failed,
}

public static class RecordingsProcessing
{
    public static RecordingsProcessingState Of(Recording recording) => recording.Status switch
    {
        ProcessingStatus.Processing => RecordingsProcessingState.Working,
        ProcessingStatus.Failed => RecordingsProcessingState.Failed,
        _ => RecordingsProcessingState.None,
    };

    /// <summary>An event or a notes group: working while any member works, else failed if any failed.</summary>
    public static RecordingsProcessingState Of(IEnumerable<Recording> recordings)
    {
        var states = recordings.Select(Of).ToList();
        if (states.Contains(RecordingsProcessingState.Working))
        {
            return RecordingsProcessingState.Working;
        }

        return states.Contains(RecordingsProcessingState.Failed) ? RecordingsProcessingState.Failed : RecordingsProcessingState.None;
    }
}

// Port of: RecordingsWeek (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
public static class RecordingsWeek
{
    /// <summary>
    /// The seven days (local midnights) of the week that contains <paramref name="day"/>.
    /// <paramref name="firstDayOfWeek"/> comes from the app language's culture (OPEN-QUESTION Q69).
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> Days(DateTimeOffset day, DayOfWeek firstDayOfWeek, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var start = DayTime.StartOfDay(day, zone);
        var local = TimeZoneInfo.ConvertTime(start, zone);
        var back = ((int)local.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        var weekStart = DayTime.AddDays(start, -back, zone);
        return [.. Enumerable.Range(0, 7).Select(i => DayTime.AddDays(weekStart, i, zone))];
    }

    /// <summary>Days that have a recording, so the strip can dim the empty ones (local dates).</summary>
    public static IReadOnlySet<DateOnly> DaysWithRecordings(IEnumerable<Recording> recordings, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        return recordings.Select(r => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.CreatedAt, zone).DateTime)).ToHashSet();
    }
}

// Port of: NotesListFilter (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
public enum NotesListFilter
{
    All,
    WithoutTranscript,
}

public static class NotesListFilters
{
    /// <summary>The filter appears once a group is long; 40 notes in 30 minutes must stay usable.</summary>
    public const int Threshold = 12;

    public static bool ShowsFilter(IReadOnlyList<Recording> notes) => notes.Count > Threshold && notes.Any(RecordingsDay.NeedsTranscript);

    public static IReadOnlyList<Recording> Apply(this NotesListFilter filter, IReadOnlyList<Recording> notes) =>
        filter == NotesListFilter.All ? notes : [.. notes.Where(RecordingsDay.NeedsTranscript)];
}

// Port of: NotesGroupRows (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>Rows of an open notes group on the day; the rest are in the inspector.</summary>
public static class NotesGroupRows
{
    public const int ShownWhenLong = 8;

    public static (IReadOnlyList<Recording> Shown, int Hidden) Visible(IReadOnlyList<Recording> notes)
    {
        if (notes.Count <= NotesListFilters.Threshold)
        {
            return (notes, 0);
        }

        return ([.. notes.Take(ShownWhenLong)], notes.Count - ShownWhenLong);
    }
}

// Port of: RecordingNameSuggestion (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
public sealed record RecordingNameSuggestion(RecordingNameSuggestion.SuggestionSource Source, string Name)
{
    public enum SuggestionSource
    {
        Event,
        Transcript,
    }

    /// <summary>
    /// One suggestion: the attached event's title, else the transcript's first words. None when it equals the title.
    /// <paramref name="typeName"/> is the localized type name (Mac <c>libraryDisplayName</c>) for the display title.
    /// </summary>
    public static RecordingNameSuggestion? Make(Recording recording, string typeName, int maxWords = 7)
    {
        var current = Search.RecordingsSearch.DisplayTitle(recording, typeName);
        var title = RecordingCalendar.Meeting(recording)?.Title.Trim();
        if (!string.IsNullOrEmpty(title))
        {
            return title == current ? null : new RecordingNameSuggestion(SuggestionSource.Event, title);
        }

        if (recording.DisplayTranscriptText is not { } text)
        {
            return null;
        }

        var firstSentence = text.Split(['.', '!', '?', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? text;
        var words = firstSentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return null;
        }

        var name = string.Join(' ', words.Take(maxWords));
        var suggestion = TrimPunctuation(words.Length > maxWords ? name + "…" : name);
        if (suggestion.Length == 0 || suggestion == current)
        {
            return null;
        }

        return new RecordingNameSuggestion(SuggestionSource.Transcript, suggestion);
    }

    private static string TrimPunctuation(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && char.IsPunctuation(value[start]))
        {
            start++;
        }

        while (end > start && char.IsPunctuation(value[end - 1]))
        {
            end--;
        }

        return value[start..end];
    }
}

// Port of: RecordingsDayCache (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>Holds the built day so redraws never rebuild it; only a change of input does.</summary>
public sealed class RecordingsDayCache
{
    public sealed record Inputs(
        DateTimeOffset Day,
        IReadOnlyList<Recording> Recordings,
        IReadOnlyList<CalendarMeeting> Events,
        IReadOnlyList<RecordingsDayGroupInput> Groups,
        NotesZoom Zoom)
    {
        public bool Equals(Inputs? other) => other is not null
            && Day == other.Day
            && Zoom == other.Zoom
            && Recordings.SequenceEqual(other.Recordings, ReferenceEqualityComparer.Instance)
            && Events.SequenceEqual(other.Events)
            && Groups.SequenceEqual(other.Groups);

        public override int GetHashCode() => HashCode.Combine(Day, Zoom, Recordings.Count, Events.Count);
    }

    public Inputs? Current { get; private set; }

    public RecordingsDay Day { get; private set; } = RecordingsDay.Empty;

    /// <summary>How many times the day was built (tests).</summary>
    public int Builds { get; private set; }

    public void Update(Inputs next, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var normalized = next with { Day = DayTime.StartOfDay(next.Day, zone) };
        if (normalized.Equals(Current))
        {
            return;
        }

        Current = normalized;
        Day = RecordingsDay.Build(normalized.Day, normalized.Recordings, normalized.Events, normalized.Groups, normalized.Zoom, zone);
        Builds++;
    }
}

// Port of: RecordingsDrop (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>
/// What dropping a dragged recording does. Only a recording attached to an event and dropped outside every event
/// detaches; a drop back on its own event, or an unattached one on empty space, does nothing.
/// </summary>
public abstract record RecordingsDrop
{
    public static readonly RecordingsDrop Nothing = new NothingDrop();

    public static readonly RecordingsDrop Detach = new DetachDrop();

    public static RecordingsDrop Decide(string? sourceEventKey, string? targetEventKey)
    {
        if (targetEventKey is not null)
        {
            return targetEventKey == sourceEventKey ? Nothing : new Attach(targetEventKey);
        }

        return sourceEventKey is null ? Nothing : Detach;
    }

    /// <summary>The event a recording sits in on this day, or null.</summary>
    public static string? SourceEventKey(Guid id, IReadOnlyList<DayItem> items) =>
        items.OfType<DayItem.EventItem>().FirstOrDefault(i => i.Event.Attached.Any(r => r.Id == id))?.Event.Key;

    public sealed record Attach(string EventKey) : RecordingsDrop;

    private sealed record NothingDrop : RecordingsDrop;

    private sealed record DetachDrop : RecordingsDrop;
}

// Port of: RecordingsDayScroll (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>Where the hour scale scrolls: today puts the current time about a third from the top; another day its first item.</summary>
public static class RecordingsDayScroll
{
    public const double NowAnchor = 1.0 / 3;

    /// <summary>Minute of day to bring into view: now when asked (today only), else the first item's start.</summary>
    public static double? TargetMinute(IReadOnlyList<DayItem> items, double? nowMinute) =>
        nowMinute ?? (items.Count == 0 ? null : items.Min(i => i.StartMinute));

    public static double MinuteOfDay(DateTimeOffset date, TimeZoneInfo? zone = null)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local);
        return (local.Hour * 60) + local.Minute;
    }
}

/// <summary>Local-midnight arithmetic in a time zone (Swift <c>Calendar.startOfDay</c> and <c>date(byAdding: .day)</c>).</summary>
public static class DayTime
{
    public static DateTimeOffset StartOfDay(DateTimeOffset date, TimeZoneInfo zone) =>
        AtLocal(TimeZoneInfo.ConvertTime(date, zone).Date, zone);

    public static DateTimeOffset AddDays(DateTimeOffset startOfDay, int days, TimeZoneInfo zone) =>
        AtLocal(TimeZoneInfo.ConvertTime(startOfDay, zone).Date.AddDays(days), zone);

    /// <summary>A local wall-clock time as an instant: a skipped time moves forward, an ambiguous one takes the first.</summary>
    public static DateTimeOffset AtLocal(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }
}
