using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Diduny.Win.Main;

/// <summary>
/// Port of: AudioPlaybackService (one recording plays at a time, spec 05 section 3.5). Windows.Media.Playback
/// plays FLAC and WAV through Media Foundation. Events come on the UI thread.
/// P7 D (spec 12 section 9.1, Mac AudioPlaybackService:26-92): a trimmed recording plays only its selection through
/// <c>MediaPlaybackItem(source, start, durationLimit)</c>; <see cref="Position"/>, <see cref="Duration"/> and
/// <see cref="Seek"/> are in the selection's time (0 = the selection start), clamped to it.
/// </summary>
public sealed class RecordingPlayer : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private MediaPlayer? player;
    private AudioTrimRange? range;

    /// <summary>Raw positions of the item: true = the source's timeline, false = the selection's (found at open).</summary>
    private bool absolutePositions;

    public RecordingPlayer(DispatcherQueue dispatcher) => this.dispatcher = dispatcher;

    /// <summary>P7 D: the saved selection of a recording (null: the whole file). The host sets it once.</summary>
    public static Func<Guid, AudioTrimRange?>? RangeLookup { get; set; }

    /// <summary>The recording that is loaded (playing or paused), or null.</summary>
    public Guid? CurrentId { get; private set; }

    public bool IsPlaying { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="CurrentId"/> or <see cref="IsPlaying"/> changed.</summary>
    public event Action? StateChanged;

    /// <summary>The audio could not be opened. Raised on the UI thread.</summary>
    public event Action<Guid>? Failed;

    public bool IsPlayingRecording(Guid id) => IsPlaying && CurrentId == id;

    private double Offset => range is { } r && absolutePositions ? r.StartSeconds : 0;

    /// <summary>Playback position in seconds of the loaded recording (of its selection); 0 when nothing is loaded.</summary>
    public double Position => player is null ? 0 : Math.Clamp(player.PlaybackSession.Position.TotalSeconds - Offset, 0, Math.Max(Duration, 0));

    /// <summary>Length in seconds once the media opened (the selection's length when trimmed); 0 before.</summary>
    public double Duration => player is null ? 0 : range?.DurationSeconds ?? player.PlaybackSession.NaturalDuration.TotalSeconds;

    /// <summary>Moves the loaded recording to <paramref name="seconds"/> (the detail slider and chapters), clamped.</summary>
    public void Seek(double seconds)
    {
        if (player is not null && double.IsFinite(seconds))
        {
            var limit = range?.DurationSeconds ?? double.MaxValue;
            player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, limit) + Offset);
        }
    }

    /// <summary>Plays <paramref name="id"/> from <paramref name="seconds"/>: loads it first when another one (or none) is loaded.</summary>
    public async Task PlayFromAsync(Guid id, string path, double seconds)
    {
        if (CurrentId != id || player is null)
        {
            await ToggleAsync(id, path);
            pendingSeek = seconds;
        }
        else if (!IsPlaying)
        {
            player.Play();
        }

        Seek(seconds);
    }

    private double? pendingSeek;

    /// <summary>Plays, pauses or resumes <paramref name="id"/> with its saved selection; another recording stops first.</summary>
    public Task ToggleAsync(Guid id, string path) => ToggleAsync(id, path, RangeLookup?.Invoke(id));

    /// <summary>Plays, pauses or resumes <paramref name="id"/> limited to <paramref name="selection"/> (the trim
    /// editor's Preview); a different selection loads it again.</summary>
    public async Task ToggleAsync(Guid id, string path, AudioTrimRange? selection)
    {
        if (CurrentId == id && player is not null && range == selection)
        {
            if (IsPlaying)
            {
                player.Pause();
            }
            else
            {
                player.Play();
            }

            return;
        }

        Stop();
        CurrentId = id;
        range = selection;
        absolutePositions = false;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var media = new MediaPlayer { AutoPlay = true };
            media.CurrentStateChanged += OnStateChanged;
            media.MediaEnded += OnEnded;
            media.MediaFailed += OnFailed;
            media.MediaOpened += OnOpened;
            media.PlaybackSession.PositionChanged += OnPositionChanged;
            player = media;
            var source = MediaSource.CreateFromStorageFile(file);
            media.Source = selection is { } r
                ? new MediaPlaybackItem(source, TimeSpan.FromSeconds(r.StartSeconds), TimeSpan.FromSeconds(r.DurationSeconds))
                : source;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Log.Audio.Warning($"playback open failed {Log.Error(ex)}");
            var failed = CurrentId;
            Stop();
            if (failed is Guid g)
            {
                Failed?.Invoke(g);
            }
        }

        StateChanged?.Invoke();
    }

    /// <summary>Stops and unloads. Call it before the playing recording is deleted or its selection changes.</summary>
    public void Stop()
    {
        if (player is not null)
        {
            player.CurrentStateChanged -= OnStateChanged;
            player.MediaEnded -= OnEnded;
            player.MediaFailed -= OnFailed;
            player.MediaOpened -= OnOpened;
            player.PlaybackSession.PositionChanged -= OnPositionChanged;
            player.Pause();
            player.Dispose();
            player = null;
        }

        pendingSeek = null;
        range = null;
        var changed = CurrentId is not null || IsPlaying;
        CurrentId = null;
        IsPlaying = false;
        if (changed)
        {
            StateChanged?.Invoke();
        }
    }

    private void OnStateChanged(MediaPlayer sender, object args)
    {
        var playing = sender.CurrentState is MediaPlayerState.Playing or MediaPlayerState.Opening or MediaPlayerState.Buffering;
        dispatcher.TryEnqueue(() =>
        {
            if (!ReferenceEquals(sender, player) || IsPlaying == playing)
            {
                return;
            }

            IsPlaying = playing;
            StateChanged?.Invoke();
        });
    }

    private void OnOpened(MediaPlayer sender, object args) =>
        dispatcher.TryEnqueue(() =>
        {
            if (!ReferenceEquals(sender, player))
            {
                return;
            }

            // The item starts at its selection: a raw position near the start means the source's timeline.
            if (range is { StartSeconds: > 0.02 } r)
            {
                absolutePositions = sender.PlaybackSession.Position.TotalSeconds >= r.StartSeconds / 2;
            }

            if (pendingSeek is double seconds)
            {
                pendingSeek = null;
                Seek(seconds);
            }
        });

    // The selected end also holds while the slider is dragged (Mac AudioPlaybackTrimTests).
    private void OnPositionChanged(MediaPlaybackSession sender, object args) =>
        dispatcher.TryEnqueue(() =>
        {
            if (player is not null && ReferenceEquals(sender, player.PlaybackSession) && range is { } r
                && sender.Position.TotalSeconds - Offset >= r.DurationSeconds - 0.01)
            {
                Stop();
            }
        });

    private void OnEnded(MediaPlayer sender, object args) =>
        dispatcher.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, player))
            {
                Stop();
            }
        });

    private void OnFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        Log.Audio.Warning($"playback failed error={args.Error}");
        dispatcher.TryEnqueue(() =>
        {
            if (!ReferenceEquals(sender, player))
            {
                return;
            }

            var id = CurrentId;
            Stop();
            if (id is Guid g)
            {
                Failed?.Invoke(g);
            }
        });
    }

    public void Dispose() => Stop();
}
