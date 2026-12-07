using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.EdgePanel;

/// <summary>
/// P5 S3: gives each dictation and voice translation a <see cref="DictationLiveSession"/> (engine switch, output picker,
/// spoken translation commands) and shows it in the edge panel. Create and use it on the UI thread.
/// </summary>
internal sealed class LiveDictationOptions(
    DispatcherQueue dispatcher,
    SettingsStore settings,
    Localizer strings,
    EdgePanelController panel,
    IDictationCloud cloud,
    TranslationClient translation,
    ITranscriptionEngines engines) : IDictationLiveOptions
{
    public IDictationLiveSession? Begin(DictationLiveStart start)
    {
        var session = new DictationLiveSession(start, new DictationLiveEnvironment
        {
            Engines = engines,
            Cloud = cloud,
            TranslateText = (text, target, token) => translation.TranslateAsync(text, "auto", target, cancellationToken: token),
            YourLanguages = settings.YourLanguages,
            VoiceCommandsEnabled = settings.VoiceTranslationCommandsEnabled,
            VoiceCommandPosition = settings.VoiceTranslationCommandPosition,
            VoiceCommandLanguages = settings.VoiceTranslationCommandLanguages,
            FailedPartMarker = strings["Live_PartNotTranscribed"],
            Post = action => dispatcher.TryEnqueue(() => action()),
        });
        panel.AttachLiveSession(session);
        return session;
    }
}

