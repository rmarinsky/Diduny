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

/// <summary>Result of an email sign-in call (spec 07 sections 3 and 4.1).</summary>
public enum AccountCallResult
{
    Ok,

    /// <summary>The address is not valid (checked before the call too).</summary>
    InvalidEmail,

    /// <summary>verify-otp answered 401: wrong or expired code.</summary>
    WrongCode,

    /// <summary>429: too many attempts.</summary>
    TooManyAttempts,

    /// <summary>Any other failure: network, 5xx, other 4xx.</summary>
    Failed,
}

/// <summary>GET /api/v1/usage/me (spec 07 section 9.1). Unlimited = isUnlimited or isWhitelisted.</summary>
public sealed record CloudUsage(double UsedHours, double? LimitHours, bool Unlimited)
{
    /// <summary>Spec 07 section 9.1: the free limit fallback.</summary>
    public const double FreeLimitHours = 2;

    public double EffectiveLimitHours => LimitHours ?? FreeLimitHours;
}

/// <summary>The signed-in session as the Account page shows it (spec 05 section 5, spec 07 section 4).</summary>
public interface IAccountSource
{
    bool SignedIn { get; }

    /// <summary>The account email; null for an account without one.</summary>
    string? Email { get; }

    /// <summary>The last usage answer; null when not loaded or failed.</summary>
    CloudUsage? Usage { get; }

    /// <summary>Google sign-in is available (GET /auth/google/config answered with a client id).</summary>
    bool GoogleAvailable { get; }

    /// <summary>Raised when any property changed. Any thread.</summary>
    event EventHandler? Changed;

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
