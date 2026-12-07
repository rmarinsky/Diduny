namespace Diduny.Win.Core.Meetings;

/// <summary>16 kHz mono float samples from one capture source, in capture order. Loopback gaps are already zeros.</summary>
public readonly record struct MeetingAudioBlock(float[] Samples);

public enum MeetingSourceStatus
{
    /// <summary>The device went away; the source is trying to reopen it.</summary>
    Lost,

    /// <summary>The source reopened (same or new default device).</summary>
    Recovered,

    /// <summary>The source gave up (mic blocked or no device); the meeting continues without it.</summary>
    Unavailable,
}

/// <summary>
/// One capture source of a meeting (spec 03 sections 3.2 and 3.3). Events are raised on the capture thread;
/// handlers only queue work.
/// </summary>
public interface IMeetingAudioSource : IDisposable
{
    event Action<MeetingAudioBlock>? Block;

    event Action<MeetingSourceStatus>? StatusChanged;

    /// <summary>The microphone throws the dictation MicrophoneAccessDeniedException or NoMicrophoneException.</summary>
    Task StartAsync(CancellationToken cancellationToken);

    Task StopAsync();
}

public interface IMeetingAudioSources
{
    IMeetingAudioSource CreateSystemAudio();

    IMeetingAudioSource CreateMicrophone(string? preferredDeviceId);
}

/// <summary>Sleep and wake (spec 03 section 3.6). Suspending runs synchronously; its handler must finish within 2 s.</summary>
public interface IPowerEvents : IDisposable
{
    event Action? Suspending;

    event Action? Resumed;
}
