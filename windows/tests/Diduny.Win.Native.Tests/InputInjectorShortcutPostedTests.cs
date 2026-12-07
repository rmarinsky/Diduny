using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Tests;

/// <summary>
/// P9 integration (P8 leftover): Diduny's own paste, copy or submit reaches the typing engine as an external edit
/// (Mac <c>ClipboardService.onShortcutPosted</c> → <c>TypingEngineHost.noteExternalEdit</c>, spec 13 section 8). No input
/// is sent: the test raises the notification the chord senders raise after their key-down.
/// </summary>
public sealed class InputInjectorShortcutPostedTests
{
    [Fact]
    public void Posted_shortcut_notifies_each_subscriber_until_it_unsubscribes()
    {
        var calls = 0;
        void Count() => calls++;

        InputInjector.ShortcutPosted += Count;
        try
        {
            InputInjector.NotifyShortcutPosted();
            Assert.Equal(1, calls);
        }
        finally
        {
            InputInjector.ShortcutPosted -= Count;
        }

        InputInjector.NotifyShortcutPosted();
        Assert.Equal(1, calls);
    }
}
