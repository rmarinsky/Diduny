using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Dictation;

/// <summary><see cref="IDictationRealtimeSession"/> over a <see cref="CloudRealtimeClient"/>.</summary>
/// <param name="userContext">P5: the vocabulary sent as <c>user_context</c> when the options carry none.</param>
public sealed class CloudRealtimeDictationSession(CloudRealtimeClient client, Func<SpeechUserContext?>? userContext = null) : IDictationRealtimeSession
{
    public event Action<IReadOnlyList<RealtimeToken>>? TokensReceived
    {
        add => client.TokensReceived += value;
        remove => client.TokensReceived -= value;
    }

    public event Action<RealtimeConnectionStatus>? StatusChanged
    {
        add => client.StatusChanged += value;
        remove => client.StatusChanged -= value;
    }

    public string? ServerCleanedText => client.ServerCleanedText;

    public Task ConnectAsync(RealtimeSessionOptions options) =>
        client.ConnectAsync(options.UserContext is null ? options with { UserContext = userContext?.Invoke() } : options);

    public void SendAudio(ReadOnlySpan<byte> chunk) => client.SendAudio(chunk);

    public Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile) => client.FinalizeAsync(profile);

    public Task DisconnectAsync() => client.DisconnectAsync();
}

/// <summary><see cref="IDictationCloud"/> over the Core proxy clients.</summary>
/// <param name="userContext">P5: <see cref="SpeechUserContext.Current"/>, read per request (spec 10 section 6.3).</param>
/// <param name="realtimeClientFactory">A new <see cref="CloudRealtimeClient"/> per dictation.</param>
public sealed class CloudDictationServices(
    AuthService auth,
    CloudTranscriptionService transcription,
    TranscriptCleanupService cleanup,
    Func<CloudRealtimeClient> realtimeClientFactory,
    Func<SpeechUserContext?>? userContext = null) : IDictationCloud
{
    public bool IsSignedIn => auth.IsLoggedIn;

    public void PrefetchAccessToken() => _ = auth.GetAccessTokenAsync().ContinueWith(
        t => _ = t.Exception,
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted,
        TaskScheduler.Default);

    public Task<string> TranscribeAsync(byte[] audio, IReadOnlyList<string> fillerWords, IReadOnlyList<string> languageHints, CancellationToken cancellationToken) =>
        transcription.TranscribeAsync(
            audio,
            CloudTranscriptionService.ResolveLanguageConfig(languageHints),
            fillerWords,
            userContext?.Invoke(),
            cancellationToken);

    public Task<string> TranslateAsync(byte[] audio, string targetLanguage, IReadOnlyList<string> languageHints, CancellationToken cancellationToken) =>
        transcription.TranslateOneWayAsync(
            audio,
            targetLanguage,
            CloudTranscriptionService.ResolveLanguageConfig([], forcedLanguageHints: languageHints),
            userContext?.Invoke(),
            cancellationToken);

    public Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, TimeSpan timeout, CancellationToken cancellationToken) =>
        cleanup.CleanAsync(rawText, fillerWords, timeout, serverCleanup: true, cancellationToken);

    public string LocalLexiconPostprocess(string text) => TranscriptCleanupService.LocalLexiconPostprocess(text);

    public IDictationRealtimeSession CreateRealtimeSession() => new CloudRealtimeDictationSession(realtimeClientFactory(), userContext);
}

/// <summary><see cref="IDictationSettings"/> over settings.json (spec 08 section 9 keys).</summary>
/// <param name="fillerWords">OPEN-QUESTION: settings.json has no string-array reader and the built-in filler list is
/// not ported yet; the app passes them. Default: none.</param>
/// <param name="speechLanguageHints">"Languages you speak" (<c>manualSpeechLanguageHints</c>); default: none.</param>
public sealed class SettingsStoreDictationSettings(
    SettingsStore store,
    Func<IReadOnlyList<string>>? fillerWords = null,
    Func<IReadOnlyList<string>>? speechLanguageHints = null) : IDictationSettings
{
    public const string PlaySoundOnCompletionKey = "playSoundOnCompletion";
    public const string MessageFormattingModeKey = "messageFormattingMode";
    public const string PreferredDeviceUidKey = "preferredDeviceUID";

    public bool AutoPaste => store.AutoPaste;

    public bool EscapeCancelSaveAudio => store.EscapeCancelSaveAudio;

    public bool PlaySoundOnCompletion => store.GetBool(PlaySoundOnCompletionKey) ?? true;

    public MessageFormattingMode MessageFormattingMode => MessageFormatting.ParseMode(store.GetString(MessageFormattingModeKey));

    public string? PreferredDeviceUid
    {
        get => store.GetString(PreferredDeviceUidKey);
        set => store.Set(PreferredDeviceUidKey, value);
    }

    public IReadOnlyList<string> FillerWords => fillerWords?.Invoke() ?? [];

    public IReadOnlyList<string> SpeechLanguageHints => speechLanguageHints?.Invoke() ?? [];
}

/// <summary><see cref="IVoiceTranslationSettings"/> over settings.json.</summary>
/// <param name="currentKeyboardLanguage">The language of the foreground keyboard layout (picks the pair); null = the
/// default pair.</param>
public sealed class SettingsStoreVoiceTranslationSettings(SettingsStore store, Func<string?>? currentKeyboardLanguage = null) : IVoiceTranslationSettings
{
    public string TargetLanguage => store.EffectiveDictationTranslationTargetLanguage;

    public IReadOnlyList<string> LanguageHints =>
        store.TranslationLanguageHints(store.ResolveTranslationLanguagePair(currentKeyboardLanguage?.Invoke()));
}
