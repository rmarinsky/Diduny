using System.Globalization;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.Security;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// P7 E: notes (spec 12 section 11), composed. The store in the channel's app data folder, the queue on the UI thread,
/// the 60 s check and a check on every library change, AC power (<c>GetSystemPowerStatus</c>) and idle time
/// (<c>GetLastInputInfo</c>), the "Notes are ready" toast. Also the text the notes UI shares. No business logic.
/// </summary>
public sealed partial class NotesComposition : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private readonly RecordingsLibrary library;
    private readonly DispatcherQueueTimer timer;
    private readonly HttpClient httpClient = new();
    private readonly CultureInfo culture;
    private bool checkQueued;

    public NotesComposition(DispatcherQueue dispatcher, AppPaths paths, AppChannel channel, SettingsStore settings, Localizer strings, RecordingsLibrary library, Func<bool> isCapturing, Action<string> showToast)
    {
        this.dispatcher = dispatcher;
        this.library = library;
        Settings = settings;
        Strings = strings;
        culture = CultureInfo.GetCultureInfo(strings.Language);
        ApiKey = new NotesApiKey(new CredentialSecretStore(channel.HeaderValue()));
        Store = new NotesStore(paths.Root);
        Service = new NotesService(
            new LibraryAdapter(library),
            Store,
            settings,
            ApiKey,
            new NotesHttp(httpClient),
            new NotesEnvironment
            {
                IsCapturing = isCapturing,
                IsOnPowerAdapter = IsOnPowerAdapter,
                IdleSeconds = IdleSeconds,
                After = (delay, action) =>
                {
                    var once = dispatcher.CreateTimer();
                    once.Interval = delay;
                    once.IsRepeating = false;
                    once.Tick += (_, _) => action();
                    once.Start();
                },
                NotesReady = id => showToast(string.Format(culture, strings["Notes_ReadyToast"], Find(id) is { } r ? Title(r) : string.Empty)),
                Text = key => strings[key],
            });
        Current = this;
        library.Changed += (_, _) => dispatcher.TryEnqueue(QueueCheck);
        timer = dispatcher.CreateTimer();
        timer.Interval = NotesService.CheckInterval;
        timer.Tick += (_, _) => Service.QueueAutomaticNotes();
        timer.Start();
        Service.QueueAutomaticNotes();
        Log.App.Info($"notes started notes={Store.Notes.Count} writer={settings.NotesWriter}");
    }

    /// <summary>The detail pane's notes block reads the composition from here (one per app).</summary>
    public static NotesComposition? Current { get; private set; }

    public NotesService Service { get; }

    public NotesStore Store { get; }

    public NotesApiKey ApiKey { get; }

    public SettingsStore Settings { get; }

    public Localizer Strings { get; }

    public NotesHttp Http => new(httpClient);

    public CultureInfo Culture => culture;

    /// <summary>"Open recording", a time link without a pane, "Open the notes".</summary>
    public event Action<Guid>? OpenRecordingRequested;

    /// <summary>Notes page "Settings", "Choose who writes notes", "Open Notes settings".</summary>
    public event Action? OpenSettingsRequested;

    /// <summary>"Open a recording" on the empty Notes page.</summary>
    public event Action? OpenRecordingsRequested;

    public IReadOnlyList<Recording> Recordings => library.Items;

    public void OpenRecording(Guid id) => OpenRecordingRequested?.Invoke(id);

    public void OpenSettings() => OpenSettingsRequested?.Invoke();

    public void OpenRecordings() => OpenRecordingsRequested?.Invoke();

    public Recording? Find(Guid id) => library.Items.FirstOrDefault(r => r.Id == id);

    public string AudioPath(Recording recording) => library.AudioPath(recording);

    /// <summary>The Recordings list title: the user's title, else the type and the time range.</summary>
    public string Title(Recording recording)
    {
        var row = RecordingRowMapper.ToRow(recording, hasPlayableAudio: false);
        if (!string.IsNullOrWhiteSpace(row.Title))
        {
            return row.Title;
        }

        var key = row.Kind switch
        {
            RecordingRowKind.Translation => "RowTitle_Translation",
            RecordingRowKind.Meeting => "RowTitle_Meeting",
            RecordingRowKind.MeetingTranslation => "RowTitle_MeetingTranslation",
            RecordingRowKind.FileTranscription => "RowTitle_File",
            _ => "RowTitle_Voice",
        };
        return string.Format(culture, Strings[key], RecordingRowRules.TimeRange(row, TimeZoneInfo.Local));
    }

    /// <summary>The Mac <c>.abbreviated, .shortened</c>: "7 Dec 2026, 14:05".</summary>
    public string DateTimeText(DateTimeOffset at) => at.ToLocalTime().ToString("d MMM yyyy, " + culture.DateTimeFormat.ShortTimePattern, culture);

    public string Text(string key) => Strings[key];

    public string Format(string key, params object[] args) => string.Format(culture, Strings[key], args);

    public string WriterLabel(NotesWriterKind kind) => kind.Label(Text);

    public string TemplateLabel(NotesTemplate template) => Strings[NotesKinds.Key(template)];

    public string ErrorText(NotesFailure failure)
    {
        var key = "Notes_Error_" + NotesKinds.Raw(failure.Kind);
        return failure.Kind switch
        {
            NotesErrorKind.Server or NotesErrorKind.Tool when !string.IsNullOrEmpty(failure.Detail) => failure.Detail!,
            NotesErrorKind.Tool => Strings["Notes_Error_toolStopped"],
            NotesErrorKind.Server => Strings["Notes_Error_serverStatus"].Replace("{0}", string.Empty, StringComparison.Ordinal),
            _ => Format(key, failure.Detail ?? string.Empty),
        };
    }

    public string WaitText(Guid recordingId, NotesWaitReason? reason)
    {
        if (reason is { } r)
        {
            return Strings["Notes_Wait_" + NotesKinds.Raw(r)];
        }

        var (current, ahead) = Service.WaitingPosition(recordingId);
        return current is { } id && Find(id) is { } running ? Format("Notes_WaitsFor", Title(running), ahead) : Strings["Notes_Waiting"];
    }

    public string StoreErrorText(NotesStoreError error) => error.Kind == NotesStoreErrorKind.Unreadable
        ? Strings["Notes_StoreUnreadable"]
        : Format("Notes_StoreSaveFailed", error.Detail ?? string.Empty);

    /// <summary>Port of: NotesBackfillCopy.whereText.</summary>
    public string WhereText(NotesWriterKind kind) => kind switch
    {
        _ when kind.IsLocal() => Strings["Notes_WhereLocal"],
        NotesWriterKind.ApiKey => Format("Notes_WhereApiKey", Settings.NotesApiProvider.ApiProviderLabel(Text)),
        _ => Format("Notes_WhereCli", kind.Vendor(), WriterLabel(kind)),
    };

    /// <summary>Port of: TestRows.duration: "1 h 2 min", "3 min 4 s", "5 s".</summary>
    public string Duration(int seconds) => seconds >= 3600
        ? Format("Notes_DurationHours", seconds / 3600, seconds % 3600 / 60)
        : seconds >= 60 ? Format("Notes_DurationMinutes", seconds / 60, seconds % 60) : Format("Notes_DurationSeconds", seconds);

    public string Markdown(RecordingNote note) => note.Markdown(Text, DateTimeText);

    private void QueueCheck()
    {
        if (checkQueued)
        {
            return;
        }

        checkQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            checkQueued = false;
            Service.QueueAutomaticNotes();
        });
    }

    public void Dispose()
    {
        timer.Stop();
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }

        httpClient.Dispose();
    }

    private static bool IsOnPowerAdapter() =>
        !GetSystemPowerStatus(out var status) || status.ACLineStatus != 0;

    private static double IdleSeconds()
    {
        var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? (uint)(Environment.TickCount - (int)info.dwTime) / 1000.0 : double.PositiveInfinity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    private sealed class LibraryAdapter(RecordingsLibrary library) : INotesLibrary
    {
        public IReadOnlyList<Recording> Recordings => library.Items;

        public bool HasLoaded => library.IsLoaded;

        public bool LoadIsComplete => library.LoadIsComplete;
    }
}
