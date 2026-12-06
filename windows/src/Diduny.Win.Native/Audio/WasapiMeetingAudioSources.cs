using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Native.Audio;

/// <summary>The WASAPI capture sources of a meeting (spec 03 sections 3.2 and 3.3).</summary>
public sealed class WasapiMeetingAudioSources : IMeetingAudioSources
{
    public IMeetingAudioSource CreateSystemAudio() => new WasapiLoopbackSource();

    public IMeetingAudioSource CreateMicrophone(string? preferredDeviceId) => new WasapiMeetingMicSource(preferredDeviceId);
}
