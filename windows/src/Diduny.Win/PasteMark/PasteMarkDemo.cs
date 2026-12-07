using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Services;

namespace Diduny.Win.PasteMark;

/// <summary>
/// Dev-only harness (DEV and TEST builds): <c>--paste-mark-demo</c> plays a dictation's end without audio or network,
/// through the real presenter, caret lookup, mark window and paste. Every 8 s: Recording, then Stop (the mark waits
/// at the caret of the app in front, or the panel header plays) for 3 s, then the fixture text is pasted and lands.
/// Focus Notepad for the caret, the desktop for the header fallback.
/// </summary>
internal static class PasteMarkDemo
{
    public const string Flag = "--paste-mark-demo";

    // Fixture text, not UI text.
    private const string Text = " Hello from Diduny.";

    public static bool IsRequested() =>
        AppInfo.Channel.AllowsEndpointOverride() && Environment.GetCommandLineArgs().Contains(Flag);

    public static async void Run(IDictationFeedback feedback, IDictationDelivery delivery)
    {
        Log.Ui.Info($"paste mark demo");
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                feedback.ShowState(DictationState.Recording, null, null);
                await Task.Delay(TimeSpan.FromSeconds(1));
                var target = delivery.ForegroundProcessId();
                feedback.ShowState(DictationState.Processing, null, null);
                await Task.Delay(TimeSpan.FromSeconds(3));
                await delivery.CopyAndPasteAsync(Text, paste: true, target, CancellationToken.None);
                feedback.ShowState(DictationState.Success, null, Text);
                await Task.Delay(TimeSpan.FromSeconds(1.5));
                feedback.ShowState(DictationState.Idle, null, null);
            }
        }
        catch (Exception ex)
        {
            Log.Ui.Error($"paste mark demo failed {Log.Error(ex)}");
        }
    }
}
