using Diduny.Win.Core.Presentation;

namespace Diduny.Win.Main;

// What the P1 pages of the main window need from the rest of the app. The app host writes small adapters from the
// Core library (Core/Library), the auth client (Core/Session, Core/Net) and the audio layer to these interfaces.
// The fakes in DemoSources.cs implement them for the --main-demo harness.

/// <summary>The recordings library as the Recordings page shows it (spec 05 section 3).</summary>
public interface IRecordingsSource
{
    /// <summary>All library rows, newest first.</summary>
    IReadOnlyList<RecordingRowItem> Items { get; }

    /// <summary>Raised after <see cref="Items"/> changed. Any thread; the page moves to the UI thread.</summary>
    event EventHandler? Changed;

    /// <summary>Full path of the playable audio file (FLAC or WAV), or null when there is none yet.</summary>
    string? AudioPath(Guid id);

    /// <summary>
    /// Deletes the recordings. The audio files go to the Recycle Bin (OPEN-QUESTIONS Q12; use
    /// <c>Diduny.Win.Native.Shell.RecycleBin.Send</c>), the metadata rows are removed, usage numbers stay (spec 05 section
    /// 3.6). Throws when nothing could be deleted; then nothing changed. A row with status Recording is refused.
    /// </summary>
    Task DeleteAsync(IReadOnlyList<Guid> ids);

    /// <summary>Transcribe (unprocessed or failed) or "Process recovery" (needsRecovery: recover the audio, then transcribe).</summary>
    Task ProcessAsync(Guid id);

    /// <summary>needsRecovery: "Save audio only" (recover the audio, no transcription).</summary>
    Task SaveAudioOnlyAsync(Guid id);

    /// <summary>needsRecovery: "Discard" (the saved pieces of audio are deleted).</summary>
    Task DiscardAsync(Guid id);
}

/// <summary>The signed-in session as the Account page shows it (spec 05 section 5, spec 07 section 4).</summary>
public interface IAccountSource
{
    bool SignedIn { get; }

    /// <summary>The account email; null for an account without one.</summary>
    string? Email { get; }

    /// <summary>The last usage answer; null when not loaded or failed.</summary>
    CloudUsage? Usage { get; }

    /// <summary>
    /// Google sign-in is available: GET /auth/google/config answered with a client id. True until a check says it is off
    /// or fails (<see cref="RefreshGoogleAvailabilityAsync"/>).
    /// </summary>
    bool GoogleAvailable { get; }

    /// <summary>The linked Google account (name, email, photo) for the signed-in header and Sign-in methods; null when none.</summary>
    Core.Session.GoogleAccount? Google { get; }

    /// <summary>The Telegram username of the bot link, for the header of an account without email; null when unknown.</summary>
    string? TelegramUsername { get; }

    /// <summary>Google is open in a browser and the app waits for the redirect (sign-in or link).</summary>
    bool IsWaitingForGoogle { get; }

    /// <summary>While waiting: the Google page, to copy into any browser. Never log it.</summary>
    Uri? GoogleAuthorizationUrl { get; }

    /// <summary>Raised when any property changed. Any thread.</summary>
    event EventHandler? Changed;

    /// <summary>GET /auth/google/config: sets <see cref="GoogleAvailable"/>.</summary>
    Task RefreshGoogleAvailabilityAsync();

    /// <summary>Opens Google in the browser and signs in (spec 07 section 4.3). Null on success; GoogleCancelled is silent.</summary>
    Task<Core.Session.AuthError?> SignInWithGoogleAsync();

    /// <summary>Links Google to the signed-in account (POST /auth/google/link). Null on success.</summary>
    Task<Core.Session.AuthError?> LinkGoogleAsync();

    /// <summary>DELETE /auth/google/link. Null on success.</summary>
    Task<Core.Session.AuthError?> UnlinkGoogleAsync();

    /// <summary>While waiting: opens the Google page in the browser again.</summary>
    void ReopenGoogle();

    /// <summary>Stops waiting for Google.</summary>
    void CancelGoogle();

    /// <summary>POST /auth/messenger/start for Telegram: the bot link (https://t.me only) or the failure. Never log the link.</summary>
    Task<(Core.Session.MessengerSignIn? Login, Core.Session.AuthError? Error)> StartTelegramSignInAsync();

    /// <summary>POST /auth/messenger/verify with the 6 digits from the bot. Null on success (signed in).</summary>
    Task<Core.Session.AuthError?> VerifyTelegramSignInAsync(string loginId, string code);

    /// <summary>POST /api/v1/auth/send-otp.</summary>
    Task<AccountCallResult> SendCodeAsync(string email);

    /// <summary>POST /api/v1/auth/verify-otp; on success stores the session and raises <see cref="Changed"/>.</summary>
    Task<AccountCallResult> VerifyCodeAsync(string email, string code);

    /// <summary>Clears the tokens first, then POST /auth/logout (spec 07 section 4.4).</summary>
    Task SignOutAsync();

    /// <summary>GET /api/v1/usage/me now.</summary>
    Task RefreshUsageAsync();
}

/// <summary>One capture device for the General page's Input picker.</summary>
public sealed record MicrophoneDevice(string Id, string Name);

/// <summary>The capture devices (Native MicCapture.ListDevices, or a fake).</summary>
public interface IMicrophoneList
{
    IReadOnlyList<MicrophoneDevice> Devices { get; }

    /// <summary>A device was added or removed. Any thread.</summary>
    event EventHandler? Changed;
}

/// <summary>The microphone privacy switch for desktop apps (spec 05 section 4.2).</summary>
public interface IMicrophonePermission
{
    /// <summary>True = allowed, false = denied, null = unknown.</summary>
    bool? IsAllowed();

    /// <summary>Opens ms-settings:privacy-microphone.</summary>
    void OpenSettings();
}

/// <summary>The HKCU Run value behind "Launch at login" (spec 08 section 9).</summary>
public interface IStartupRegistration
{
    void Apply(bool enabled);
}

/// <summary>Puts copied transcript text on the clipboard (Native ClipboardWriter).</summary>
public interface ITextClipboard
{
    bool SetText(string text);
}
