using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Overlay;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Diduny.Win.EdgePanel;

// Port of: EdgeCommandPanelController.dragPanel / finishDraggingPanel
// (Diduny/Features/EdgeCommandPanel/EdgeCommandPanelController.swift) and the header DragGesture(minimumDistance: 2)
// of EdgeCommandExpandedView, LivePanelView and EdgeCommandMeetingSuggestionView.
/// <summary>
/// Spec 04 section 3.3: the home, live, outcome and prompt headers drag the expanded panel (not their buttons and
/// links, which take the press themselves). The window follows the pointer; on release it docks to the nearest edge
/// with the tab's rule (<see cref="EdgeTabWindow.DockAt"/>), the host saves the dock, the panel snaps there and the
/// tab follows. No collapse while a drag runs. The panel stays a no-activate window, so the user's app keeps focus.
/// </summary>
public sealed partial class EdgePanelController
{
    private readonly WindowDrag headerDrag = new();
    private DispatcherQueueTimer? dragTimer;
    private double placedHeightEpx;

    private void WireHeaderDrag()
    {
        foreach (var header in new FrameworkElement[] { view.HomeHeader, view.LiveHeader, view.OutcomeHeader, view.PromptHeader })
        {
            header.PointerPressed += OnHeaderPressed;
            header.PointerMoved += OnHeaderMoved;
            header.PointerReleased += OnHeaderReleased;
            header.PointerCaptureLost += OnHeaderCaptureLost;
        }

        ToolTipService.SetToolTip(view.LiveHeader, strings["Panel_DragToEdge"]);

        // XAML sends PointerMoved in bursts while the window moves under the pointer; a frame timer keeps the panel on
        // the pointer and ends the drag if the button-up never arrives.
        dragTimer = Timer(16, OnDragTick);
    }

    private void OnHeaderPressed(object sender, PointerRoutedEventArgs e)
    {
        var header = (UIElement)sender;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var (x, y) = NoActivateWindow.CursorPosition();
        var frame = window.Frame;
        headerDrag.Press(x, y, frame.Left, frame.Top);
        header.CapturePointer(e.Pointer);
        dragTimer?.Start();
    }

    private void OnHeaderMoved(object sender, PointerRoutedEventArgs e)
    {
        if (FollowPointer())
        {
            e.Handled = true;
        }
    }

    private void OnDragTick()
    {
        if (!headerDrag.IsPressed)
        {
            dragTimer?.Stop();
            return;
        }

        if (!NoActivateWindow.IsLeftButtonDown())
        {
            dragTimer?.Stop();
            if (headerDrag.Release())
            {
                FinishHeaderDrag();
            }

            return;
        }

        FollowPointer();
    }

    /// <summary>Moves the window with the pointer once the drag passed the threshold. Screen pixels from GetCursorPos:
    /// the window moves under the pointer, so element coordinates would feed back.</summary>
    private bool FollowPointer()
    {
        var (x, y) = NoActivateWindow.CursorPosition();
        if (headerDrag.Move(x, y, view.XamlRoot?.RasterizationScale ?? tab.Scale) is not { } origin)
        {
            return false;
        }

        window.MoveTo(origin.Left, origin.Top);
        return true;
    }

    private void OnHeaderReleased(object sender, PointerRoutedEventArgs e)
    {
        dragTimer?.Stop();
        var dragged = headerDrag.Release();
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
        if (dragged)
        {
            e.Handled = true;
            FinishHeaderDrag();
        }
    }

    private void OnHeaderCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        dragTimer?.Stop();
        if (headerDrag.Release())
        {
            FinishHeaderDrag();
        }
    }

    private void FinishHeaderDrag()
    {
        if (content == Content.None || !window.IsShown)
        {
            return;
        }

        tab.DockAt(window.Frame);
        Log.Ui.Info($"edge panel dragged content={content}");
        Place(placedHeightEpx);

        // The hover-out timer of home counts from now: the snapped panel may sit away from the pointer.
        pointerOutsideSince = 0;
    }
}
