using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings.Detection;

/// <summary>The edge panel's meeting prompt (spec 11 section 7.4). UI thread.</summary>
public interface ICallPromptSurface
{
    /// <summary>Shows the prompt, or redraws it after a segment or engine pick.</summary>
    void ShowPrompt(MeetingSuggestion suggestion);

    void ClosePrompt();

    /// <summary>"Back in the call — still recording" on the live panel for 3 s.</summary>
    void ShowBackInCall();
}

/// <summary>The call-ended offer window (spec 11 section 7.5). UI thread.</summary>
public interface ICallEndedOffer
{
    bool IsShowing { get; }

    /// <summary>Shows the offer for <paramref name="clientName"/>; <paramref name="stop"/> runs on "Stop recording".</summary>
    void Show(string clientName, Action stop);

    void Close();
}

/// <summary>What the coordinator reads from and asks of the app. UI thread.</summary>
public interface ICallPromptHost
{
    /// <summary>Any recording mode records or processes (Mac <c>hasAnyRecordingInProgress</c>).</summary>
    bool IsAnyRecordingInProgress { get; }

    /// <summary>A plain meeting records now (Mac <c>meetingRecordingState == .recording</c>).</summary>
    bool IsMeetingRecording { get; }

    /// <summary>The recording id of the meeting that records, if any.</summary>
    Guid? MeetingRecordingId { get; }

    /// <summary>Signed in, quota not known to be used up (Mac <c>canOfferCloudTranscription</c>).</summary>
    bool CanOfferCloud { get; }

    /// <summary>The Local segment's engine can run now.</summary>
    bool IsLocalReady { get; }

    MeetingPromptDefaults PromptDefaults();

    Task StartMeetingAsync(MeetingStartRequest request);

    Task StopMeetingAsync();
}

// Port of: AppDelegate.handleMeetingPresenceEvent (Diduny/App/AppDelegate.swift:515-528), offerStopAfterCallEnded,
// closeStopOfferAfterRejoin, stopMeetingRecording(ifCurrent:) (AppDelegate+Calendar.swift:66-90), and
// EdgeCommandPanelController.showMeetingSuggestion / dismissMeetingSuggestion / startMeetingRecording(fromSuggestionID:)
// / setMeetingSuggestionsEnabled (EdgeCommandPanelController.swift:251-314). The calendar acknowledgement is P7.
/// <summary>Turns joined / ended calls into the prompt, the call-ended offer and "Back in the call". UI thread.</summary>
public sealed class CallPromptCoordinator(
    ICallPromptHost host,
    ICallPromptSurface surface,
    ICallEndedOffer offer,
    Action<bool> setSuggestionsEnabled)
{
    private readonly MeetingPromptModel model = new();

    public MeetingSuggestion? Suggestion => model.Suggestion;

    public void Handle(DetectedCallEvent detected)
    {
        ArgumentNullException.ThrowIfNull(detected);
        switch (detected.Kind)
        {
            case CallEventKind.Joined:
                CloseOfferAfterRejoin();
                if (host.IsAnyRecordingInProgress)
                {
                    return;
                }

                var suggestion = MeetingSuggestion.Resolve(detected.CallId, host.PromptDefaults(), host.CanOfferCloud, host.IsLocalReady);
                model.Present(suggestion);
                Log.Ui.Info($"meeting prompt shown segment={suggestion.SelectedSegment}");
                surface.ShowPrompt(suggestion);
                break;
            case CallEventKind.Ended:
                Dismiss(detected.CallId);
                OfferStopAfterCallEnded(detected.Client);
                break;
        }
    }

    public void SelectSegment(MeetingSegment segment)
    {
        if (model.SelectSegment(segment))
        {
            surface.ShowPrompt(model.Suggestion!);
        }
    }

    public void SelectEngine(string engine)
    {
        model.SelectEngine(engine);
        if (model.Suggestion is { } suggestion)
        {
            surface.ShowPrompt(suggestion);
        }
    }

    /// <summary>Not now, ×, Esc: the prompt closes; the call stays "prompted", so no second prompt in this call.</summary>
    public void NotNow()
    {
        if (model.Suggestion is { } suggestion)
        {
            Log.Ui.Info($"meeting prompt not now");
            Dismiss(suggestion.CallId);
        }
    }

    /// <summary>Start recording / Enter: starts once with this prompt's segment and engine.</summary>
    public async Task StartAsync()
    {
        if (model.Suggestion is not { } current || model.ConsumeStart(current.CallId) is not { } suggestion)
        {
            return;
        }

        surface.ClosePrompt();
        if (host.IsAnyRecordingInProgress)
        {
            return;
        }

        var start = suggestion.Start;
        Log.Ui.Info($"meeting prompt start segment={start.Segment} engine={Log.Public(start.Engine)}");
        await host.StartMeetingAsync(start.ToRequest());
    }

    /// <summary>"Keep suggesting": writes the setting at once; the prompt that shows stays open.</summary>
    public void SetSuggestionsEnabled(bool enabled) => setSuggestionsEnabled(enabled);

    /// <summary>Any recording starts: the prompt closes.</summary>
    public void RecordingStarted()
    {
        if (model.Suggestion is { } suggestion)
        {
            Dismiss(suggestion.CallId);
        }
    }

    /// <summary>The detector stopped (setting off): no call any more, so no offer either.</summary>
    public void DetectorStopped()
    {
        if (offer.IsShowing)
        {
            offer.Close();
        }
    }

    private void Dismiss(Guid callId)
    {
        if (model.Dismiss(callId))
        {
            surface.ClosePrompt();
        }
    }

    private void OfferStopAfterCallEnded(CallClient client)
    {
        if (!host.IsMeetingRecording || host.MeetingRecordingId is not { } id)
        {
            return;
        }

        Log.Ui.Info($"call ended offer client={Log.Public(client.RawValue())}");
        offer.Show(client.DisplayName(), () => _ = StopMeetingIfCurrentAsync(id));
    }

    private void CloseOfferAfterRejoin()
    {
        if (!offer.IsShowing)
        {
            return;
        }

        offer.Close();
        if (host.IsMeetingRecording)
        {
            surface.ShowBackInCall();
        }
    }

    private async Task StopMeetingIfCurrentAsync(Guid id)
    {
        if (!host.IsMeetingRecording || host.MeetingRecordingId != id)
        {
            return;
        }

        try
        {
            await host.StopMeetingAsync();
        }
        catch (Exception ex)
        {
            Log.App.Error($"call ended stop failed {Log.Error(ex)}");
        }
    }
}
