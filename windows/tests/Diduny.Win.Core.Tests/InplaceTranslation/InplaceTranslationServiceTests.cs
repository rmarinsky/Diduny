using Diduny.Win.Core.InplaceTranslation;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Tests.InplaceTranslation;

// Port of: InplaceTranslationPolicyTests (DidunyTests/InplaceTranslationTests.swift), the toast mapping.
// Not ported: withTimeout (Windows: TranslationClient owns the 8 s timeout and throws TimeoutException, covered by
// TranslationClientTests), the PushToTalkKey reserved/blocks helpers (the keyboard engine in Diduny.Win.Native), and
// InplaceTranslationAnchorTests (AppKit geometry; Windows places the badge with HintPlacement).
// The flow tests below cover spec 02 section 1.B steps 1-13 with fakes.
public sealed class InplaceTranslationServiceTests
{
    [Fact]
    public void QuotaErrorMapsToQuotaToast() =>
        Assert.Equal(InplaceTranslationToast.QuotaFailure, InplaceTranslationService.ToastFor(new TranslationException(TranslationError.QuotaExceeded, 402)));

    [Fact]
    public void OtherErrorsMapToNetworkToast()
    {
        Assert.Equal(InplaceTranslationToast.NetworkFailure, InplaceTranslationService.ToastFor(new HttpRequestException()));
        Assert.Equal(InplaceTranslationToast.NetworkFailure, InplaceTranslationService.ToastFor(new TimeoutException()));
        Assert.Equal(InplaceTranslationToast.NetworkFailure, InplaceTranslationService.ToastFor(new InplaceFocusChangedException()));
        Assert.Equal(InplaceTranslationToast.NetworkFailure, InplaceTranslationService.ToastFor(new TranslationException(TranslationError.EmptyResult)));
    }

    [Fact]
    public void TimingsMatchTheMac()
    {
        Assert.Equal(TimeSpan.FromSeconds(8), InplaceTranslationService.TranslationTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(400), InplaceTranslationService.ClipboardRestoreDelay);
        Assert.Equal(TimeSpan.FromSeconds(1.2), InplaceTranslationService.SuccessHold);
        Assert.Equal(TimeSpan.FromSeconds(3), InplaceTranslationService.VisibleTime(InplaceTranslationToast.NetworkFailure));
        Assert.Equal(TimeSpan.FromSeconds(3), InplaceTranslationService.VisibleTime(InplaceTranslationToast.QuotaFailure));
        Assert.Equal(TimeSpan.FromSeconds(2), InplaceTranslationService.VisibleTime(InplaceTranslationToast.NothingSelected));
    }

    [Fact]
    public async Task SelectionIsTranslatedAndPastedIntoTheSameApp()
    {
        var h = new Harness { CaptureText = "  Good morning \n" };
        await h.Service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(("Good morning", "en", "uk"), h.Translator.Requests.Single());
        Assert.Equal(InplaceTranslationService.TranslationTimeout, h.Translator.Timeout);
        Assert.Equal(("Доброго ранку", 7u, TimeSpan.FromMilliseconds(400)), h.Platform.Pastes.Single());
        Assert.Equal(["working(mouse)", "working(100,200)", "success(100,200,1.2)"], h.Feedback.Events);
        Assert.True(h.Platform.ClipboardReleased);
        Assert.False(h.Service.IsRunning);
    }

    [Fact]
    public async Task OnlyAPastedTranslationIsRecordedInTheClipboardHistory()
    {
        var h = new Harness();
        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Доброго ранку"], h.Delivered);

        var blocked = new Harness();
        blocked.Platform.PasteOutcome = InplacePasteOutcome.CopiedOnlyElevated;
        await blocked.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(blocked.Delivered);
    }

    [Fact]
    public async Task NoAnchorKeepsTheBadgeAtTheMouse()
    {
        var h = new Harness();
        h.Platform.Anchor = null;
        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["working(mouse)", "success(mouse,1.2)"], h.Feedback.Events);
    }

    [Fact]
    public async Task UkrainianSelectionGoesToEnglish()
    {
        var h = new Harness { CaptureText = "Доброго ранку" };
        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("Доброго ранку", "uk", "en"), h.Translator.Requests.Single());
    }

    [Theory]
    [InlineData(InplaceCaptureStatus.NoSelection, "x")]
    [InlineData(InplaceCaptureStatus.Failed, null)]
    [InlineData(InplaceCaptureStatus.Captured, "   ")]
    public async Task NothingSelectedHidesTheBadgeAndShowsTheHintFor2Seconds(InplaceCaptureStatus status, string? text)
    {
        var h = new Harness { CaptureStatus = status, CaptureText = text };
        await h.Service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(h.Translator.Requests);
        Assert.Empty(h.Platform.Pastes);
        Assert.Equal(["working(mouse)", "working(100,200)", "hide", "toast(NothingSelected,100,200,2)"], h.Feedback.Events);
    }

    [Fact]
    public async Task ElevatedTargetStopsBeforeAnythingShows()
    {
        var h = new Harness();
        h.Platform.Elevated = true;
        await h.Service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(h.Feedback.Events);
        Assert.False(h.Platform.CaptureCalled);
        Assert.False(h.Platform.ClipboardAcquired);
    }

    [Fact]
    public async Task ElevatedAtCaptureHidesTheBadgeAndShowsNothingElse()
    {
        var h = new Harness { CaptureStatus = InplaceCaptureStatus.TargetElevated };
        await h.Service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["working(mouse)", "working(100,200)", "hide"], h.Feedback.Events);
        Assert.Empty(h.Translator.Requests);
    }

    [Fact]
    public async Task FocusChangeWhileTranslatingNeverPastes()
    {
        var h = new Harness();
        h.Translator.OnTranslate = () => h.Platform.Foreground = 99;
        await h.Service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(h.Platform.Pastes);
        Assert.Equal("toast(NetworkFailure,100,200,3)", h.Feedback.Events[^1]);
    }

    [Fact]
    public async Task QuotaShowsTheLimitBadgeFor3Seconds()
    {
        var h = new Harness();
        h.Translator.Error = new TranslationException(TranslationError.QuotaExceeded, 402);
        await h.Service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(h.Platform.Pastes);
        Assert.Equal("toast(QuotaFailure,100,200,3)", h.Feedback.Events[^1]);
    }

    [Fact]
    public async Task TimeoutShowsTheFailureBadge()
    {
        var h = new Harness();
        h.Translator.Error = new TimeoutException();
        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal("toast(NetworkFailure,100,200,3)", h.Feedback.Events[^1]);
        Assert.True(h.Platform.ClipboardReleased);
    }

    [Theory]
    [InlineData(InplacePasteOutcome.ForegroundChanged)]
    [InlineData(InplacePasteOutcome.Failed)]
    public async Task PasteFailureShowsTheFailureBadge(InplacePasteOutcome outcome)
    {
        var h = new Harness();
        h.Platform.PasteOutcome = outcome;
        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal("toast(NetworkFailure,100,200,3)", h.Feedback.Events[^1]);
    }

    [Fact]
    public async Task PasteBlockedByUipiShowsTheCopiedToast()
    {
        var h = new Harness();
        h.Platform.PasteOutcome = InplacePasteOutcome.CopiedOnlyElevated;
        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["hide", "pasteElevated"], h.Feedback.Events[^2..]);
    }

    [Fact]
    public async Task OnlyOneRunAtATime()
    {
        var h = new Harness();
        var gate = new TaskCompletionSource();
        h.Translator.Wait = gate.Task;
        var first = h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.True(h.Service.IsRunning);

        await h.Service.RunAsync(TestContext.Current.CancellationToken);
        Assert.Single(h.Translator.Requests);

        gate.SetResult();
        await first;
        Assert.False(h.Service.IsRunning);
        Assert.Single(h.Platform.Pastes);
    }

    private sealed class Harness
    {
        public Harness()
        {
            Service = new InplaceTranslationService(Platform, Translator, Feedback, () => new TranslationLanguagePair("en", "uk"), Delivered.Add);
        }

        /// <summary>The clipboard history's "Translated" entries (P5 S4).</summary>
        public List<string> Delivered { get; } = [];

        public InplaceCaptureStatus CaptureStatus { set => Platform.CaptureStatus = value; }

        public string? CaptureText { set => Platform.CaptureText = value; }

        public FakePlatform Platform { get; } = new();

        public FakeTranslator Translator { get; } = new();

        public FakeFeedback Feedback { get; } = new();

        public InplaceTranslationService Service { get; }
    }

    private sealed class FakePlatform : IInplaceTranslationPlatform
    {
        public uint Foreground { get; set; } = 7;

        public bool Elevated { get; set; }

        public ScreenPoint? Anchor { get; set; } = new ScreenPoint(100, 200);

        public InplaceCaptureStatus CaptureStatus { get; set; } = InplaceCaptureStatus.Captured;

        public string? CaptureText { get; set; } = "Good morning";

        public InplacePasteOutcome PasteOutcome { get; set; } = InplacePasteOutcome.Pasted;

        public bool CaptureCalled { get; private set; }

        public bool ClipboardAcquired { get; private set; }

        public bool ClipboardReleased { get; private set; }

        public List<(string Text, uint ProcessId, TimeSpan RestoreDelay)> Pastes { get; } = [];

        public uint ForegroundProcessId() => Foreground;

        public bool CanSendInputTo(uint processId) => !Elevated;

        public Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken)
        {
            ClipboardAcquired = true;
            return Task.FromResult<IDisposable>(new Release(() => ClipboardReleased = true));
        }

        public Task<ScreenPoint?> SelectionAnchorAsync(CancellationToken cancellationToken) => Task.FromResult(Anchor);

        public Task<InplaceCapture> CaptureSelectionAsync(CancellationToken cancellationToken)
        {
            CaptureCalled = true;
            return Task.FromResult(new InplaceCapture(CaptureStatus, CaptureText, Foreground));
        }

        public Task<InplacePasteOutcome> ReplaceSelectionAsync(string text, uint processId, TimeSpan restoreDelay, CancellationToken cancellationToken)
        {
            Pastes.Add((text, processId, restoreDelay));
            return Task.FromResult(PasteOutcome);
        }

        private sealed class Release(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    private sealed class FakeTranslator : IInplaceTranslator
    {
        public List<(string Text, string Source, string Target)> Requests { get; } = [];

        public TimeSpan Timeout { get; private set; }

        public Exception? Error { get; set; }

        public Action? OnTranslate { get; set; }

        public Task? Wait { get; set; }

        public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Requests.Add((text, sourceLanguage, targetLanguage));
            Timeout = timeout;
            if (Wait is not null)
            {
                await Wait;
            }

            OnTranslate?.Invoke();
            return Error is null ? (targetLanguage == "uk" ? "Доброго ранку" : "Good morning") : throw Error;
        }
    }

    private sealed class FakeFeedback : IInplaceTranslationFeedback
    {
        public List<string> Events { get; } = [];

        public void ShowWorking(ScreenPoint? anchor) => Events.Add($"working({At(anchor)})");

        public void ShowSuccess(ScreenPoint? anchor, TimeSpan hold) => Events.Add($"success({At(anchor)},{hold.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)})");

        public void ShowToast(InplaceTranslationToast toast, ScreenPoint? anchor, TimeSpan visible) =>
            Events.Add($"toast({toast},{At(anchor)},{visible.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)})");

        public void ShowPasteElevated() => Events.Add("pasteElevated");

        public void Hide() => Events.Add("hide");

        private static string At(ScreenPoint? anchor) => anchor is { } p ? $"{p.X},{p.Y}" : "mouse";
    }
}
