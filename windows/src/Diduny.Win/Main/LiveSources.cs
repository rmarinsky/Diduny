using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Session;
using Diduny.Win.Native.Shell;
using Diduny.Win.Services;

namespace Diduny.Win.Main;

/// <summary>The Recordings page on the real library (spec 05 section 3); Process and Save go through
/// <see cref="DictationRecovery"/>.</summary>
public sealed class LibraryRecordingsSource : IRecordingsSource
{
    private readonly RecordingsLibrary library;
    private readonly DictationRecovery recovery;
    private readonly Localizer strings;
    private volatile IReadOnlyList<RecordingRowItem> items = [];

    public LibraryRecordingsSource(RecordingsLibrary library, DictationRecovery recovery, Localizer strings)
    {
        this.library = library;
        this.recovery = recovery;
        this.strings = strings;
        library.Changed += (_, _) => Refresh();
        Refresh();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<RecordingRowItem> Items => items;

    public string? AudioPath(Guid id) =>
        library.Items.FirstOrDefault(r => r.Id == id) is { HasAttachedAudio: true } recording && File.Exists(library.AudioPath(recording))
            ? library.AudioPath(recording)
            : null;

    /// <summary>OPEN-QUESTION Q12: the audio goes to the Recycle Bin. The library delete is a journaled transaction
    /// that removes its own files, so a copy of each audio file (with its own name) goes to the Recycle Bin after
    /// the delete committed; a failed delete changes nothing.</summary>
    public async Task DeleteAsync(IReadOnlyList<Guid> ids)
    {
        var targets = library.Items.Where(r => ids.Contains(r.Id)).ToList();
        if (targets.Any(r => r.Status == ProcessingStatus.Recording))
        {
            throw new InvalidOperationException("A recording that records now cannot be deleted.");
        }

        var staging = Path.Combine(Path.GetTempPath(), "Diduny-recycle-" + Guid.NewGuid().ToString("N"));
        var copies = await Task.Run(() => CopyForRecycleBin(targets, staging));
        try
        {
            if (!await library.DeleteAsync(ids.ToList()))
            {
                throw new IOException("The recordings could not be deleted.");
            }

            await Task.Run(() =>
            {
                if (copies.Count > 0 && !RecycleBin.Send(copies))
                {
                    Log.App.Warning($"recycle bin refused {copies.Count} files: deleted permanently");
                }
            });
        }
        finally
        {
            TryDeleteDirectory(staging);
        }

        Log.App.Info($"recordings deleted count={ids.Count}");
    }

    /// <summary>Meeting rows (P3): recovery of the in-progress chunks and the after-Stop transcription.</summary>
    public MeetingRecoveryService? MeetingRecovery { get; set; }

    public IMeetingTranscriptionQueue? MeetingQueue { get; set; }

    public Task ProcessAsync(Guid id)
    {
        if (Meeting(id) is not { } meeting)
        {
            return recovery.ProcessAsync(id);
        }

        if (meeting.Status == ProcessingStatus.NeedsRecovery)
        {
            return MeetingRecovery!.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.ProcessNow);
        }

        MeetingQueue?.Enqueue(id, QueueJournalEntry.QueueAction.TranscribeDiarize);
        return Task.CompletedTask;
    }

    public Task SaveAudioOnlyAsync(Guid id) => Meeting(id) is { Status: ProcessingStatus.NeedsRecovery }
        ? MeetingRecovery!.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.SaveAudioOnly)
        : recovery.SaveAudioOnlyAsync(id);

    public async Task DiscardAsync(Guid id)
    {
        var deleted = Meeting(id) is not null
            ? await MeetingRecovery!.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.Discard) == MeetingRecoveryService.Outcome.Completed
            : await library.DeleteAsync([id]);
        if (!deleted)
        {
            throw new IOException("The recording could not be discarded.");
        }
    }

    private Recording? Meeting(Guid id) => MeetingRecovery is null
        ? null
        : library.Items.FirstOrDefault(r => r.Id == id && r.Type.IsMeetingLike());

    private void Refresh()
    {
        var rows = RecordingRowMapper.ToRows(library.Items, r => r.HasAttachedAudio && File.Exists(library.AudioPath(r)));
        items = [.. rows.Select(Localize)];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private RecordingRowItem Localize(RecordingRowItem row) => row with
    {
        ErrorMessage = RecordingRowMapper.IsMessageKey(row.ErrorMessage) ? strings[row.ErrorMessage!] : row.ErrorMessage,
        StatusDetail = RecordingRowMapper.IsMessageKey(row.StatusDetail) ? strings[row.StatusDetail!] : row.StatusDetail,
    };

    private List<string> CopyForRecycleBin(IEnumerable<Recording> targets, string staging)
    {
        var copies = new List<string>();
        foreach (var recording in targets.Where(r => r.HasAttachedAudio))
        {
            var source = library.AudioPath(recording);
            if (!File.Exists(source))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(staging);
                var copy = Path.Combine(staging, Path.GetFileName(source));
                File.Copy(source, copy, overwrite: true);
                copies.Add(copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.App.Warning($"recycle copy failed {Log.Error(ex)}");
            }
        }

        return copies;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>The Account page on <see cref="AuthService"/> and <see cref="UsageService"/> (spec 05 section 5, spec 07 section 4).</summary>
public sealed class AuthAccountSource : IAccountSource
{
    private readonly AuthService auth;
    private readonly UsageService usage;
    private CloudUsage? lastUsage;
    private bool? googleAvailable;

    public AuthAccountSource(AuthService auth, UsageService usage)
    {
        this.auth = auth;
        this.usage = usage;
        auth.Changed += (_, _) =>
        {
            if (!auth.IsLoggedIn)
            {
                lastUsage = null;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Changed;

    public bool SignedIn => auth.IsLoggedIn;

    public string? Email => auth.UserEmail;

    public CloudUsage? Usage => lastUsage;

    // Unknown shows the row: it hides only when the config says Google is off, or the check failed (spec 07 section 4.3).
    public bool GoogleAvailable => googleAvailable ?? true;

    public GoogleAccount? Google => auth.GoogleAccount;

    public string? TelegramUsername => auth.TelegramLink?.Username;

    public bool IsWaitingForGoogle => auth.IsWaitingForGoogle;

    public Uri? GoogleAuthorizationUrl => auth.GoogleAuthorizationUrl;

    public async Task RefreshGoogleAvailabilityAsync()
    {
        var available = await auth.IsGoogleAvailableAsync();
        if (available != googleAvailable)
        {
            googleAvailable = available;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task<AuthError?> SignInWithGoogleAsync() => RunGoogleAsync(auth.SignInWithGoogleAsync, "sign-in");

    public Task<AuthError?> LinkGoogleAsync() => RunGoogleAsync(auth.LinkGoogleAsync, "link");

    public async Task<AuthError?> UnlinkGoogleAsync()
    {
        try
        {
            await auth.UnlinkGoogleAsync();
            return null;
        }
        catch (Exception ex) when (AccountCallMapping.IsExpected(ex))
        {
            Log.Network.Warning($"[Account] google unlink failed {Log.Error(ex)}");
            return AuthError.GoogleUnlinkFailed;
        }
    }

    public void ReopenGoogle() => auth.ReopenGoogle();

    public void CancelGoogle() => auth.CancelGoogle();

    public async Task<(MessengerSignIn? Login, AuthError? Error)> StartTelegramSignInAsync()
    {
        try
        {
            return (await auth.StartMessengerSignInAsync("telegram"), null);
        }
        catch (Exception ex) when (AccountCallMapping.IsExpected(ex))
        {
            Log.Network.Warning($"[Account] telegram sign-in start failed {Log.Error(ex)}");
            return (null, ex is AuthException known ? known.Error : AuthError.TelegramOpenFailed);
        }
    }

    public async Task<AuthError?> VerifyTelegramSignInAsync(string loginId, string code)
    {
        try
        {
            await auth.VerifyMessengerSignInAsync(loginId, code);
            return null;
        }
        catch (Exception ex) when (AccountCallMapping.IsExpected(ex))
        {
            Log.Network.Warning($"[Account] telegram sign-in verify failed {Log.Error(ex)}");
            return ex is AuthException known ? known.Error : AuthError.CodeCheckFailed;
        }
    }

    public async Task<AccountCallResult> SendCodeAsync(string email)
    {
        try
        {
            await auth.SendOtpAsync(email);
            return AccountCallResult.Ok;
        }
        catch (Exception ex) when (AccountCallMapping.IsExpected(ex))
        {
            Log.Network.Warning($"[Account] send code failed {Log.Error(ex)}");
            return AccountCallMapping.FromException(ex, verifying: false);
        }
    }

    public async Task<AccountCallResult> VerifyCodeAsync(string email, string code)
    {
        try
        {
            await auth.VerifyOtpAsync(email.Trim(), code.Trim());
            return AccountCallResult.Ok;
        }
        catch (Exception ex) when (AccountCallMapping.IsExpected(ex))
        {
            Log.Network.Warning($"[Account] verify code failed {Log.Error(ex)}");
            return AccountCallMapping.FromException(ex, verifying: true);
        }
    }

    public async Task SignOutAsync()
    {
        await auth.LogoutAsync();
        lastUsage = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshUsageAsync()
    {
        if (!auth.IsLoggedIn)
        {
            return;
        }

        if (await usage.FetchAsync() is { } response)
        {
            lastUsage = CloudUsage.From(response);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<AuthError?> RunGoogleAsync(Func<CancellationToken, Task> call, string step)
    {
        try
        {
            await call(CancellationToken.None);
            return null;
        }
        catch (Exception ex) when (AccountCallMapping.IsExpected(ex))
        {
            Log.Network.Warning($"[Account] google {Log.Public(step)} failed {Log.Error(ex)}");
            if (ex is AuthException { Error: AuthError.GoogleUnavailable } && googleAvailable != false)
            {
                googleAvailable = false;
                Changed?.Invoke(this, EventArgs.Empty);
            }

            return ex is AuthException known ? known.Error : AuthError.GoogleFailed;
        }
    }
}
