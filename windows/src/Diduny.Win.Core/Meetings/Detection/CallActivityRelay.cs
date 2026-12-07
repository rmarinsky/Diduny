namespace Diduny.Win.Core.Meetings.Detection;

/// <summary>
/// The call detector as the meeting controller's <see cref="ICallActivity"/> (spec 11 section 8 silence hold). The app
/// builds the detector after the controller (the prompt starts meetings through it), so the controller gets this relay
/// and the detector is attached later. No call until then. No Mac counterpart (the Mac reads a shared monitor).
/// </summary>
public sealed class CallActivityRelay : ICallActivity
{
    private ICallActivity? source;

    public event Action<CallEvent>? Changed;

    public bool IsCallActive => source?.IsCallActive == true;

    /// <summary>Reads <paramref name="activity"/> from now on and forwards its changes. Call once.</summary>
    public void Attach(ICallActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        source = activity;
        activity.Changed += change => Changed?.Invoke(change);
    }
}
