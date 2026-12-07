using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Presentation;

namespace Diduny.Win.Main;

// In-memory fakes of the page interfaces for the --main-demo harness (screenshots, manual checks). Demo data only.

/// <summary>A fixed set of rows that covers every row state, with a real FLAC file so playback works.</summary>
public sealed class FakeRecordingsSource : IRecordingsSource
{
    private readonly string audioDirectory;
    private readonly object gate = new();
    private List<RecordingRowItem> items;

    public FakeRecordingsSource(string audioDirectory, bool empty = false)
    {
        this.audioDirectory = audioDirectory;
        items = empty ? [] : Sample(DateTimeOffset.Now);
    }

    public event EventHandler? Changed;

    public IReadOnlyList<RecordingRowItem> Items
    {
        get
        {
            lock (gate)
            {
                return [.. items];
            }
        }
    }

    public static List<RecordingRowItem> Sample(DateTimeOffset now)
    {
        var today = now.Date;
        DateTimeOffset At(int daysAgo, int hour, int minute) => new(today.AddDays(-daysAgo).AddHours(hour).AddMinutes(minute));
        return
        [
            new(Guid.NewGuid(), now.AddMinutes(-1), null, RecordingRowKind.Voice, RecordingRowStatus.Recording, 42, StatusDetail: null, HasPlayableAudio: false),
            new(Guid.NewGuid(), At(0, 9, 41), At(0, 9, 42), RecordingRowKind.Voice, RecordingRowStatus.Transcribed, 23,
                TranscriptText: "Let's move the review to Thursday and send the draft to the team before lunch."),
            new(Guid.NewGuid(), At(0, 9, 12), At(0, 9, 13), RecordingRowKind.Translation, RecordingRowStatus.Translated, 14,
                TranscriptText: "Good morning, let's start the review.", TranslationTarget: "en",
                TranscriptSource: TranscriptSourceKind.Translation, ProcessedAt: At(0, 9, 13)),
            new(Guid.NewGuid(), At(0, 8, 30), At(0, 8, 31), RecordingRowKind.Voice, RecordingRowStatus.Processing, 48, Progress: 0.4),
            new(Guid.NewGuid(), At(0, 8, 5), At(0, 8, 6), RecordingRowKind.Voice, RecordingRowStatus.Processing, 31, Queued: true),
            new(Guid.NewGuid(), At(1, 17, 2), At(1, 17, 9), RecordingRowKind.Voice, RecordingRowStatus.NeedsRecovery, 412, Recovered: true, HasPlayableAudio: false),
            new(Guid.NewGuid(), At(1, 14, 0), At(1, 14, 12), RecordingRowKind.Meeting, RecordingRowStatus.NeedsRecovery, 727, Recovered: true, HasPlayableAudio: false),
            DemoMeeting(At(1, 11, 0)),
            new(Guid.NewGuid(), At(3, 15, 20), At(3, 15, 21), RecordingRowKind.Voice, RecordingRowStatus.Failed, 37, ErrorMessage: null),
            new(Guid.NewGuid(), At(4, 10, 10), At(4, 10, 11), RecordingRowKind.Voice, RecordingRowStatus.Unprocessed, 19),
            new(Guid.NewGuid(), At(12, 14, 0), At(12, 14, 2), RecordingRowKind.Translation, RecordingRowStatus.Transcribed, 95,
                TranscriptText: "Дякую, побачимося завтра."),
        ];
    }

    /// <summary>A transcribed meeting with speakers, segments and two chapters (the detail pane screenshots).</summary>
    private static RecordingRowItem DemoMeeting(DateTimeOffset start)
    {
        TimedTranscriptSegment[] segments =
        [
            new() { StartMilliseconds = 0, Speaker = "1", Text = "Thanks everyone for joining. Let's start with the release plan." },
            new() { StartMilliseconds = 14_000, Speaker = "2", Text = "The build is ready. We still wait for the signed installer." },
            new() { StartMilliseconds = 41_000, Speaker = "1", Text = "Good. Then the review moves to Thursday." },
            new() { StartMilliseconds = 312_000, Speaker = "3", Text = "I can send the notes to the team before lunch." },
            new() { StartMilliseconds = 2_405_000, Speaker = "2", Text = "One more thing: the onboarding text needs a second look." },
            new() { StartMilliseconds = 3_790_000, Speaker = "1", Text = "Thanks, see you next week." },
        ];
        MeetingChapter[] chapters =
        [
            new() { Id = Guid.NewGuid(), TimestampSeconds = 0, Label = "Chapter 1", CreatedAt = start },
            new() { Id = Guid.NewGuid(), TimestampSeconds = 310, Label = "Chapter 2", CreatedAt = start },
            new() { Id = Guid.NewGuid(), TimestampSeconds = 2400, Label = "Chapter 3", CreatedAt = start },
        ];
        return new(Guid.NewGuid(), start, start.AddSeconds(3842), RecordingRowKind.Meeting, RecordingRowStatus.Transcribed, 3842,
            Title: "Weekly sync", TranscriptText: TimedTranscriptRenderer.Render(segments, string.Empty), Recovered: true,
            Segments: segments, Chapters: chapters, ProcessedAt: start.AddSeconds(3900));
    }

    public string? AudioPath(Guid id)
    {
        var path = Path.Combine(audioDirectory, "demo-tone.flac");
        if (!File.Exists(path))
        {
            WriteTone(path);
        }

        return path;
    }

    public Task DeleteAsync(IReadOnlyList<Guid> ids)
    {
        Update(list => list.RemoveAll(i => ids.Contains(i.Id) && i.Status != RecordingRowStatus.Recording));
        return Task.CompletedTask;
    }

    public async Task ProcessAsync(Guid id)
    {
        Update(list => Replace(list, id, i => i with { Status = RecordingRowStatus.Processing, Queued = false, Progress = 0.2 }));
        await Task.Delay(1500);
        Update(list => Replace(list, id, i => i with
        {
            Status = RecordingRowStatus.Transcribed,
            Progress = null,
            HasPlayableAudio = true,
            TranscriptText = "The transcript of the demo recording.",
        }));
    }

    public Task SaveAudioOnlyAsync(Guid id)
    {
        Update(list => Replace(list, id, i => i with { Status = RecordingRowStatus.Unprocessed, HasPlayableAudio = true }));
        return Task.CompletedTask;
    }

    public Task DiscardAsync(Guid id)
    {
        Update(list => list.RemoveAll(i => i.Id == id));
        return Task.CompletedTask;
    }

    private static void Replace(List<RecordingRowItem> list, Guid id, Func<RecordingRowItem, RecordingRowItem> change)
    {
        var index = list.FindIndex(i => i.Id == id);
        if (index >= 0)
        {
            list[index] = change(list[index]);
        }
    }

    /// <summary>P9 batches demo: adds a row (a YouTube file row with captions) at the top.</summary>
    public void Add(RecordingRowItem item) => Update(list => list.Insert(0, item));

    private void Update(Action<List<RecordingRowItem>> change)
    {
        lock (gate)
        {
            var copy = new List<RecordingRowItem>(items);
            change(copy);
            items = copy;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Two seconds of a 440 Hz tone, 16 kHz mono FLAC (the recording format).</summary>
    private static void WriteTone(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const int rate = 16000;
        var samples = new short[rate * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 6000);
        }

        using var stream = File.Create(path);
        using var writer = new FlacWriter(stream, rate, 1);
        writer.Write(samples);
        writer.Finish();
    }
}

/// <summary>Sign-in fake: code "123456" signs in, "000000" is a wrong code, "429429" is too many attempts.</summary>
public sealed class FakeAccountSource(bool signedIn, bool quotaUsed = false) : IAccountSource
{
    public bool SignedIn { get; private set; } = signedIn;

    public string? Email { get; private set; } = signedIn ? "tester@example.com" : null;

    public CloudUsage? Usage { get; private set; } = signedIn ? new CloudUsage(quotaUsed ? 2 : 0.6, 2, false) : null;

    public bool GoogleAvailable => true;

    /// <summary>Demo <c>--google</c>: the account has a linked Google account (the Mac UI-testing profile).</summary>
    public Core.Session.GoogleAccount? Google { get; set; }

    /// <summary>Demo <c>--telegram</c>: the bot link's username, for the header of an account without email.</summary>
    public string? TelegramUsername { get; set; }

    /// <summary>Demo <c>--google-waiting</c> shows the waiting row at once.</summary>
    public bool IsWaitingForGoogle { get; set; }

    public Uri? GoogleAuthorizationUrl => IsWaitingForGoogle ? new Uri("https://accounts.google.com/o/oauth2/v2/auth?client_id=demo") : null;

    public event EventHandler? Changed;

    private TaskCompletionSource<bool>? googleWait;

    public Task RefreshGoogleAvailabilityAsync() => Task.CompletedTask;

    /// <summary>Waits 2 s "in the browser" (Cancel stops it), then signs in with the demo Google profile. No browser opens.</summary>
    public async Task<Core.Session.AuthError?> SignInWithGoogleAsync()
    {
        if (!await WaitForGoogleAsync())
        {
            return Core.Session.AuthError.GoogleCancelled;
        }

        SignedIn = true;
        Email = "tester@example.com";
        Google = new Core.Session.GoogleAccount("tester@example.com", "Olena Kovalenko", null);
        Usage = new CloudUsage(0.6, 2, false);
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public async Task<Core.Session.AuthError?> LinkGoogleAsync()
    {
        if (!await WaitForGoogleAsync())
        {
            return Core.Session.AuthError.GoogleCancelled;
        }

        Google = new Core.Session.GoogleAccount("olena.google@example.com", "Olena Kovalenko", null);
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public async Task<Core.Session.AuthError?> UnlinkGoogleAsync()
    {
        await Task.Delay(300);
        Google = null;
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public void ReopenGoogle()
    {
    }

    public void CancelGoogle() => googleWait?.TrySetResult(false);

    public async Task<(Core.Session.MessengerSignIn? Login, Core.Session.AuthError? Error)> StartTelegramSignInAsync()
    {
        await Task.Delay(400);
        return (new Core.Session.MessengerSignIn("demo-login", new Uri("https://t.me/example_test_bot?start=demo"), 0), null);
    }

    /// <summary>"123456" signs in (an account without email), "000000" is a wrong code, "111111" not started, else expired.</summary>
    public async Task<Core.Session.AuthError?> VerifyTelegramSignInAsync(string loginId, string code)
    {
        await Task.Delay(400);
        switch (code)
        {
            case "123456":
                SignedIn = true;
                Email = null;
                TelegramUsername = "olena_test";
                Usage = new CloudUsage(0.6, 2, false);
                Changed?.Invoke(this, EventArgs.Empty);
                return null;
            case "000000":
                return Core.Session.AuthError.MessengerWrongCode;
            case "111111":
                return Core.Session.AuthError.MessengerNotStarted;
            default:
                return Core.Session.AuthError.MessengerExpired;
        }
    }

    private async Task<bool> WaitForGoogleAsync()
    {
        googleWait = new TaskCompletionSource<bool>();
        IsWaitingForGoogle = true;
        Changed?.Invoke(this, EventArgs.Empty);
        var finished = await Task.WhenAny(googleWait.Task, Task.Delay(2000)) != googleWait.Task || await googleWait.Task;
        IsWaitingForGoogle = false;
        Changed?.Invoke(this, EventArgs.Empty);
        return finished;
    }

    /// <summary>P6 S5 demo: <c>--no-email</c> (an account made through Telegram), then Add an email sets it.</summary>
    public void SetEmail(string? email)
    {
        Email = email;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<AccountCallResult> SendCodeAsync(string email)
    {
        await Task.Delay(400);
        return SignInInput.IsValidEmail(email) ? AccountCallResult.Ok : AccountCallResult.InvalidEmail;
    }

    public async Task<AccountCallResult> VerifyCodeAsync(string email, string code)
    {
        await Task.Delay(400);
        switch (code)
        {
            case "123456":
                SignedIn = true;
                Email = email;
                Changed?.Invoke(this, EventArgs.Empty);
                return AccountCallResult.Ok;
            case "429429":
                return AccountCallResult.TooManyAttempts;
            default:
                return AccountCallResult.WrongCode;
        }
    }

    public Task SignOutAsync()
    {
        SignedIn = false;
        Email = null;
        Google = null;
        TelegramUsername = null;
        Usage = null;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public async Task RefreshUsageAsync()
    {
        await Task.Delay(300);
        if (SignedIn)
        {
            Usage = new CloudUsage(0.6, 2, false);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

public sealed class FakeMicrophoneList : IMicrophoneList
{
    public IReadOnlyList<MicrophoneDevice> Devices { get; } =
    [
        new("demo-mic-a", "Test Mic A"),
        new("demo-mic-b", "Test Mic B"),
    ];

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

public sealed class FakeMicrophonePermission(bool? allowed) : IMicrophonePermission
{
    public bool? IsAllowed() => allowed;

    public void OpenSettings()
    {
    }
}

public sealed class FakeStartupRegistration : IStartupRegistration
{
    public void Apply(bool enabled)
    {
    }
}

public sealed class FakeTextClipboard : ITextClipboard
{
    public bool SetText(string text) => true;
}

/// <summary>
/// Billing fake for the demo: "offline" (the Mac reference: could not connect), "free" (the billing.me fixture), "pro"
/// (an active monthly Pro). Checkout logs and opens nothing.
/// </summary>
public sealed class FakeBillingService(string mode) : Core.Billing.IBillingService
{
    private static readonly Core.Billing.BillingPlan[] Plans =
    [
        new() { BillingInterval = Core.Billing.BillingInterval.Monthly, Amount = 5, Currency = "USD", ProductName = "Diduny Pro" },
        new() { BillingInterval = Core.Billing.BillingInterval.Yearly, Amount = 50, Currency = "USD", ProductName = "Diduny Pro" },
    ];

    public Core.Billing.BillingState? State { get; private set; }

    public bool IsLoading { get; private set; }

    public Core.Billing.BillingFailure? Failure { get; private set; }

    public bool NeedsEmail => false;

    public bool CheckoutAvailable => true;

    public event EventHandler? Changed;

    public Task RefreshIfStaleAsync() => State is null && Failure is null ? RefreshAsync() : Task.CompletedTask;

    public async Task RefreshAsync(bool sync = false)
    {
        IsLoading = true;
        Changed?.Invoke(this, EventArgs.Empty);
        await Task.Delay(300);
        IsLoading = false;
        if (mode == "offline")
        {
            Failure = Core.Billing.BillingFailure.Network;
        }
        else
        {
            State = new Core.Billing.BillingState
            {
                Plan = mode == "pro" ? "pro" : "free",
                Status = mode == "pro" ? "active" : "inactive",
                BillingInterval = mode == "pro" ? Core.Billing.BillingInterval.Monthly : null,
                ActiveUntil = mode == "pro" ? "2027-01-07T10:00:00Z" : null,
                RenewsAt = mode == "pro" ? "2027-01-07T10:00:00Z" : null,
                CancelAtPeriodEnd = false,
                Plans = Plans,
                CheckoutAvailable = true,
            };
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task<Uri?> CheckoutAsync(Core.Billing.BillingSelection selection)
    {
        Core.Logging.Log.Ui.Info($"demo: checkout product={selection.Product} interval={selection.Interval}");
        return Task.FromResult<Uri?>(null);
    }

    public Task<bool> AbandonCheckoutAsync() => Task.FromResult(true);

    public Task<Uri?> SetRenewalAsync(bool enabled) => Task.FromResult<Uri?>(null);

    public void Reset()
    {
        State = null;
        Failure = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
