using Diduny.Win.Core.Logging;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Diduny.Win.Main;

/// <summary>
/// Port of: AudioPlaybackService (one recording plays at a time, spec 05 section 3.5). Windows.Media.Playback
/// plays FLAC and WAV through Media Foundation. Events come on the UI thread.
/// </summary>
public sealed class RecordingPlayer : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private MediaPlayer? player;

    public RecordingPlayer(DispatcherQueue dispatcher) => this.dispatcher = dispatcher;

    /// <summary>The recording that is loaded (playing or paused), or null.</summary>
    public Guid? CurrentId { get; private set; }

    public bool IsPlaying { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="CurrentId"/> or <see cref="IsPlaying"/> changed.</summary>
    public event Action? StateChanged;

    /// <summary>The audio could not be opened. Raised on the UI thread.</summary>
    public event Action<Guid>? Failed;

    public bool IsPlayingRecording(Guid id) => IsPlaying && CurrentId == id;

    /// <summary>Plays, pauses or resumes <paramref name="id"/>; another recording stops first.</summary>
    public async Task ToggleAsync(Guid id, string path)
    {
        if (CurrentId == id && player is not null)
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
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var media = new MediaPlayer { AutoPlay = true };
            media.CurrentStateChanged += OnStateChanged;
            media.MediaEnded += OnEnded;
            media.MediaFailed += OnFailed;
            player = media;
            media.Source = MediaSource.CreateFromStorageFile(file);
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

    /// <summary>Stops and unloads. Call it before the playing recording is deleted.</summary>
    public void Stop()
    {
        if (player is not null)
        {
            player.CurrentStateChanged -= OnStateChanged;
            player.MediaEnded -= OnEnded;
            player.MediaFailed -= OnFailed;
            player.Pause();
            player.Dispose();
            player = null;
        }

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
