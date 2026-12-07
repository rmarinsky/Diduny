using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Hints;

/// <summary>The hint contents. No logic: <see cref="HintWindow"/> fills it.</summary>
public sealed partial class HintView : UserControl
{
    public HintView()
    {
        InitializeComponent();
    }

    internal void Apply(string text, HintStyle style)
    {
        Message.Text = text;
        WorkingRing.IsActive = style == HintStyle.Working;
        WorkingRing.Visibility = style == HintStyle.Working ? Visibility.Visible : Visibility.Collapsed;
        InfoGlyph.Visibility = style == HintStyle.Info ? Visibility.Visible : Visibility.Collapsed;
        SuccessGlyph.Visibility = style == HintStyle.Success ? Visibility.Visible : Visibility.Collapsed;
        FailureGlyph.Visibility = style == HintStyle.Failure ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Screen readers hear the hint (the Mac posts an accessibility announcement); a failure interrupts.</summary>
    internal void Announce(string text, HintStyle style)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(this) ?? FrameworkElementAutomationPeer.CreatePeerForElement(this);
        peer?.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            style == HintStyle.Failure ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent,
            text,
            "DidunyHint");
    }
}
