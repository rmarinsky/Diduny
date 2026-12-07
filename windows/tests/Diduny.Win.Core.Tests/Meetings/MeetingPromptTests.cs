using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.Core.Settings;
using static Diduny.Win.Core.Meetings.MeetingEngineIds;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: the meeting suggestion part of EdgeCommandPanelModelTests (DidunyTests/EdgeCommandPanelModelTests.swift):
// promptPresetFromModes (3 cases), promptSegmentClickScope, promptEnginePickScope, keepSuggestingIsTheSameSetting,
// startUsesPromptSegmentAndEngine, meetingSuggestionControllerStartsOnce, unavailableCloudOpensOnThisMac,
// disablingTrackingDoesNotDismissCurrentSuggestion. Not ported: the notch / compact surface test (no notch on Windows),
// panel geometry and usage tests (other specs). Plus the coordinator rules of spec 11 sections 7.3-7.5.
public sealed class MeetingPromptTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-prompt-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static MeetingSuggestion Resolve(MeetingPromptDefaults? defaults = null, bool cloud = true, bool local = true) =>
        MeetingSuggestion.Resolve(Guid.NewGuid(), defaults ?? MeetingPromptDefaults.Standard, cloud, local);

    [Theory]
    [InlineData(MeetingSegment.ThisPc, Whisper, false)]
    [InlineData(MeetingSegment.Cloud, DidunyCloud, false)]
    [InlineData(MeetingSegment.RecordOnly, Whisper, true)]
    public void Prompt_is_preset_from_Modes_starts_in(MeetingSegment segment, string engine, bool afterStop)
    {
        var suggestion = Resolve(MeetingPromptDefaults.Standard with { StartsIn = segment });

        Assert.Equal(segment, suggestion.SelectedSegment);
        Assert.Equal(engine, suggestion.Engine);
        Assert.Equal(afterStop, suggestion.IsEngineAfterStop);
    }

    [Fact]
    public void A_segment_click_applies_to_this_meeting_only()
    {
        var model = new MeetingPromptModel();
        model.Present(Resolve());

        Assert.True(model.SelectSegment(MeetingSegment.RecordOnly));

        Assert.Equal(MeetingSegment.RecordOnly, model.Suggestion!.SelectedSegment);
        Assert.Equal(Whisper, model.Suggestion.Engine);
        Assert.Equal(MeetingSegment.Cloud, model.Suggestion.Defaults.StartsIn);
    }

    [Fact]
    public void An_engine_picked_in_the_prompt_applies_to_its_segment_and_this_meeting_only()
    {
        var model = new MeetingPromptModel();
        model.Present(Resolve());
        Assert.True(model.SelectSegment(MeetingSegment.RecordOnly));

        model.SelectEngine(Parakeet);

        Assert.Equal(new MeetingPromptStart(MeetingSegment.RecordOnly, Parakeet), model.Suggestion!.Start);
        Assert.Equal(Whisper, model.Suggestion.Defaults.Engine(MeetingSegment.RecordOnly));
        Assert.True(model.SelectSegment(MeetingSegment.Cloud));
        Assert.Equal(DidunyCloud, model.Suggestion.Engine); // Other segments keep their engine.
        Assert.True(model.SelectSegment(MeetingSegment.RecordOnly));
        Assert.Equal(Parakeet, model.Suggestion.Engine); // The pick stays when coming back to the segment.
    }

    [Fact]
    public void Keep_suggesting_is_the_Settings_value_and_posts_one_change()
    {
        var settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));
        Assert.True(settings.MeetingSuggestionsEnabled); // Unset reads true.
        var posts = 0;
        settings.Changed += key => posts += key == SettingsStore.Keys.MeetingSuggestionsEnabled ? 1 : 0;
        var (coordinator, _) = Coordinator(setEnabled: on => settings.MeetingSuggestionsEnabled = on);

        coordinator.SetSuggestionsEnabled(false);

        Assert.False(settings.MeetingSuggestionsEnabled);
        Assert.False(SettingsStore.Load(Path.Combine(dir, "settings.json")).MeetingSuggestionsEnabled);
        Assert.Equal(1, posts);
    }

    [Fact]
    public async Task Start_uses_the_prompt_segment_and_its_default_engine()
    {
        var (coordinator, fake) = Coordinator();
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Teams));

        coordinator.SelectSegment(MeetingSegment.RecordOnly);
        await coordinator.StartAsync();

        Assert.Equal([new MeetingStartRequest(MeetingKind.Meeting, MeetingSegment.RecordOnly, Whisper)], fake.Starts);
    }

    [Fact]
    public async Task Start_carries_the_engine_override_and_runs_once()
    {
        var (coordinator, fake) = Coordinator();
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Zoom));

        coordinator.SelectSegment(MeetingSegment.ThisPc);
        coordinator.SelectEngine(Whisper);
        await coordinator.StartAsync();
        await coordinator.StartAsync();

        Assert.Equal([new MeetingStartRequest(MeetingKind.Meeting, MeetingSegment.ThisPc, Whisper)], fake.Starts);
        Assert.Equal(0, fake.PromptsOpen);
    }

    [Fact]
    public void Cloud_unavailable_opens_on_Local_and_Cloud_cannot_be_chosen()
    {
        var model = new MeetingPromptModel();
        model.Present(Resolve(cloud: false));

        Assert.Equal(MeetingSegment.ThisPc, model.Suggestion!.SelectedSegment);
        Assert.False(model.SelectSegment(MeetingSegment.Cloud));
        Assert.True(model.SelectSegment(MeetingSegment.RecordOnly));
    }

    [Fact]
    public void Local_not_ready_opens_on_Record_only()
    {
        Assert.Equal(MeetingSegment.RecordOnly, Resolve(cloud: false, local: false).SelectedSegment);
        Assert.Equal(MeetingSegment.Cloud, Resolve(cloud: true, local: false).SelectedSegment);
    }

    [Fact]
    public void Disabling_future_suggestions_keeps_the_current_suggestion_open()
    {
        var enabled = true;
        var (coordinator, fake) = Coordinator(setEnabled: on => enabled = on);
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Teams));
        var shown = coordinator.Suggestion;

        coordinator.SetSuggestionsEnabled(false);

        Assert.False(enabled);
        Assert.Same(shown, coordinator.Suggestion);
        Assert.Equal(1, fake.PromptsOpen);
    }

    [Fact]
    public void No_prompt_while_a_recording_runs_and_ended_closes_the_prompt()
    {
        var (coordinator, fake) = Coordinator();
        fake.Busy = true;
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Zoom));
        Assert.Null(coordinator.Suggestion);
        Assert.Equal(0, fake.PromptsOpen);

        fake.Busy = false;
        var id = Guid.NewGuid();
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, id, CallClient.Zoom));
        Assert.Equal(1, fake.PromptsOpen);
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Ended, id, CallClient.Zoom));
        Assert.Equal(0, fake.PromptsOpen);
        Assert.False(fake.OfferShowing); // Nothing records: no offer.
    }

    [Fact]
    public void Not_now_and_a_recording_start_close_the_prompt()
    {
        var (coordinator, fake) = Coordinator();
        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Zoom));
        coordinator.NotNow();
        Assert.Equal(0, fake.PromptsOpen);
        Assert.Null(coordinator.Suggestion);

        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Zoom));
        coordinator.RecordingStarted();
        Assert.Equal(0, fake.PromptsOpen);
    }

    [Fact]
    public async Task Call_ended_offer_stops_only_the_same_recording_and_rejoin_says_back_in_the_call()
    {
        var (coordinator, fake) = Coordinator();
        fake.Busy = true;
        fake.MeetingId = Guid.NewGuid();
        var call = Guid.NewGuid();

        coordinator.Handle(new DetectedCallEvent(CallEventKind.Ended, call, CallClient.Teams));
        Assert.True(fake.OfferShowing);
        Assert.Equal("Microsoft Teams", fake.OfferClient);

        coordinator.Handle(new DetectedCallEvent(CallEventKind.Joined, Guid.NewGuid(), CallClient.Teams));
        Assert.False(fake.OfferShowing);
        Assert.Equal(1, fake.BackInCall);
        Assert.Equal(0, fake.PromptsOpen); // Still recording: no prompt.

        coordinator.Handle(new DetectedCallEvent(CallEventKind.Ended, call, CallClient.Teams));
        fake.MeetingId = Guid.NewGuid(); // Another recording by now.
        fake.OfferStop!();
        await Task.Yield();
        Assert.Equal(0, fake.Stops);

        coordinator.Handle(new DetectedCallEvent(CallEventKind.Ended, call, CallClient.Teams));
        fake.OfferStop!();
        await Task.Yield();
        Assert.Equal(1, fake.Stops);
    }

    [Fact]
    public void Engine_field_is_static_with_one_engine_and_hides_engines_this_PC_cannot_run()
    {
        EngineReadiness Ready(string id) => new(id switch
        {
            ElevenLabs => EngineReadinessState.NeedsKey,
            Parakeet => EngineReadinessState.UnsupportedHardware,
            _ => EngineReadinessState.Ready,
        });

        var local = PromptEngineField.For(MeetingSegment.ThisPc, Whisper, Ready);
        Assert.True(local.IsStatic);
        Assert.Equal(Whisper, local.Engine);

        var cloud = PromptEngineField.For(MeetingSegment.Cloud, DidunyCloud, Ready);
        Assert.True(cloud.IsStatic);

        var recordOnly = PromptEngineField.For(MeetingSegment.RecordOnly, Parakeet, Ready);
        Assert.False(recordOnly.IsStatic);
        Assert.Equal([Whisper, DidunyCloud], recordOnly.Rows.Select(r => r.Engine));
        Assert.Equal(Whisper, recordOnly.Engine); // Parakeet not offered: Whisper makes the transcript.
    }

    private static (CallPromptCoordinator Coordinator, FakePromptHost Fake) Coordinator(Action<bool>? setEnabled = null)
    {
        var fake = new FakePromptHost();
        return (new CallPromptCoordinator(fake, fake, fake, setEnabled ?? (_ => { })), fake);
    }

    private sealed class FakePromptHost : ICallPromptHost, ICallPromptSurface, ICallEndedOffer
    {
        public List<MeetingStartRequest> Starts { get; } = [];

        public bool Busy { get; set; }

        public Guid? MeetingId { get; set; }

        public int PromptsOpen { get; private set; }

        public int BackInCall { get; private set; }

        public int Stops { get; private set; }

        public bool OfferShowing { get; private set; }

        public string? OfferClient { get; private set; }

        public Action? OfferStop { get; private set; }

        public bool IsAnyRecordingInProgress => Busy;

        public bool IsMeetingRecording => Busy && MeetingId is not null;

        public Guid? MeetingRecordingId => MeetingId;

        public bool CanOfferCloud => true;

        public bool IsLocalReady => true;

        public bool IsShowing => OfferShowing;

        public MeetingPromptDefaults PromptDefaults() => MeetingPromptDefaults.Standard;

        public Task StartMeetingAsync(MeetingStartRequest request)
        {
            Starts.Add(request);
            return Task.CompletedTask;
        }

        public Task StopMeetingAsync()
        {
            Stops++;
            return Task.CompletedTask;
        }

        public void ShowPrompt(MeetingSuggestion suggestion) => PromptsOpen = 1;

        public void ClosePrompt() => PromptsOpen = 0;

        public void ShowBackInCall() => BackInCall++;

        public void Show(string clientName, Action stop)
        {
            OfferShowing = true;
            OfferClient = clientName;
            OfferStop = stop;
        }

        public void Close() => OfferShowing = false;
    }
}
