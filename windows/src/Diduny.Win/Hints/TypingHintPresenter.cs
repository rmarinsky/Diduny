using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Hints;

// Port of: TypingHintPresenter (Diduny/Features/TypingHints/TypingHintPresenter.swift)
/// <summary>
/// The typing engine's hints near the cursor (spec 13 section 7): the undo hint, the recovery hint, the deferred chip
/// and the proposal. Durations and hide paths are Papuga's. Called on the typing worker: every window change is posted
/// to the UI thread; the <c>IsMouseOver*</c> answers come from flags and the window rectangles, without waiting.
/// Actions run on the UI thread, once, after the hint is hidden. The proposal key gate goes down on every hide path.
/// </summary>
public sealed class TypingHintPresenter : IHintPresenter, IDisposable
{
    /// <summary>Papuga's defaults.</summary>
    public static readonly TimeSpan UndoHintDuration = TimeSpan.FromSeconds(2.5);

    /// <summary>A hint with nothing to click ("Swapped", a fix that cannot be undone): shorter.</summary>
    public static readonly TimeSpan ReceiptDuration = TimeSpan.FromSeconds(1.2);

    public static readonly TimeSpan RecoveryDuration = TimeSpan.FromSeconds(10);

    private readonly DispatcherQueue dispatcher;
    private readonly Func<bool> isUndoHintEnabled;
    private readonly Action<bool> setGateArmed;
    private readonly TimeSpan undoHintDuration;
    private readonly TimeSpan receiptDuration;
    private readonly TimeSpan recoveryDuration;

    /// <summary>The undo hint and the recovery hint share one window, so quick fixes do not pile up.</summary>
    private readonly TypingHintSurface toast;

    /// <summary>The chip has its own window and lifetime: it survives typing.</summary>
    private readonly TypingHintSurface chip;
    private readonly TypingHintSurface proposal;

    // UI-thread state.
    private int toastTimer;
    private int chipTimer;
    private int proposalTimer;
    private TypingProposalActions? proposalActions;

    // Read on the worker.
    private volatile bool toastTakesClicks;

    public TypingHintPresenter(
        DispatcherQueue dispatcher,
        Localizer strings,
        Func<bool> isUndoHintEnabled,
        Action<bool>? setGateArmed = null,
        TimeSpan? undoHintDuration = null,
        TimeSpan? receiptDuration = null,
        TimeSpan? recoveryDuration = null)
    {
        this.dispatcher = dispatcher;
        this.isUndoHintEnabled = isUndoHintEnabled;
        this.setGateArmed = setGateArmed ?? (armed =>
        {
            if (armed)
            {
                TypingProposalKeyGate.Arm();
            }
            else
            {
                TypingProposalKeyGate.Disarm();
            }
        });
        this.undoHintDuration = undoHintDuration ?? UndoHintDuration;
        this.receiptDuration = receiptDuration ?? ReceiptDuration;
        this.recoveryDuration = recoveryDuration ?? RecoveryDuration;
        toast = new TypingHintSurface(strings, "typingHint.toast");
        chip = new TypingHintSurface(strings, "typingHint.chip");
        proposal = new TypingHintSurface(strings, "typingHint.proposal");
    }

    /// <summary>The DEV preview places the hints at a fixed point instead of the pointer.</summary>
    internal (int X, int Y)? FixedPoint { get; set; }

    // MARK: Undo hint and recovery hint

    public void ShowFixToast(CaretRect? caret, Action? onUndo)
    {
        // The engine checks the same setting; this keeps the hint off even if it did not.
        if (!isUndoHintEnabled())
        {
            return;
        }

        var point = Pointer();
        Post(() =>
        {
            toastTakesClicks = onUndo is not null;
            Action? click = onUndo is null ? null : () =>
            {
                DismissToastNow();
                onUndo();
            };
            toast.Show(new TypingHintContent.Undo(click), point, caret);
            toastTimer = After(onUndo is null ? receiptDuration : undoHintDuration, ++toastTimer, () => toastTimer, DismissToastNow);
        });
    }

    public void ShowSwapHint(CaretRect? caret)
    {
        if (!isUndoHintEnabled())
        {
            return;
        }

        var point = Pointer();
        Post(() =>
        {
            toastTakesClicks = false;
            toast.Show(new TypingHintContent.Swapped(), point, caret);
            toastTimer = After(receiptDuration, ++toastTimer, () => toastTimer, DismissToastNow);
        });
    }

    public void ShowRecovery(TypingRecoveryHint hint, Action onClick)
    {
        var point = Pointer();
        Post(() =>
        {
            toastTakesClicks = true;
            toast.Show(new TypingHintContent.Recovery(hint, () =>
            {
                DismissToastNow();
                onClick();
            }), point, null);
            toastTimer = After(recoveryDuration, ++toastTimer, () => toastTimer, DismissToastNow);
        });
    }

    public void DismissFixToast() => Post(DismissToastNow);

    /// <summary>A click on the hint itself must still find the pending undo.</summary>
    public bool IsMouseOverToast() => toast.IsVisible && toastTakesClicks && toast.ContainsMouse;

    // MARK: Deferred chip

    public void ShowDeferredChip(string original, string candidate, TimeSpan timeToLive, Action onApply, Action onDismiss, Action onExpire)
    {
        var point = Pointer();
        Post(() =>
        {
            chip.Show(new TypingHintContent.Chip(
                original,
                candidate,
                timeToLive,
                () =>
                {
                    DismissChipNow();
                    onApply();
                },
                () =>
                {
                    DismissChipNow();
                    onDismiss();
                }), point, null);
            chipTimer = After(timeToLive, ++chipTimer, () => chipTimer, () =>
            {
                DismissChipNow();
                onExpire();
            });
        });
    }

    public void DismissChip() => Post(DismissChipNow);

    public bool IsMouseOverChip() => chip.IsVisible && chip.ContainsMouse;

    // MARK: Proposal

    public void ShowProposal(TypingProposalHint hint, TimeSpan duration, TypingProposalActions actions)
    {
        ArgumentNullException.ThrowIfNull(hint);
        var point = Pointer();
        setGateArmed(true);
        Post(() =>
        {
            proposalActions = actions;
            proposal.Show(new TypingHintContent.Proposal(
                hint,
                () => CompleteProposal(TypingProposalOutcome.Accepted),
                () => CompleteProposal(TypingProposalOutcome.Dismissed),
                () => CompleteProposal(TypingProposalOutcome.NeverReplace)), point, null);
            setGateArmed(true);
            proposalTimer = After(duration, ++proposalTimer, () => proposalTimer, () => CompleteProposal(TypingProposalOutcome.TimedOut));
        });
    }

    public void DismissProposal(TypingProposalOutcome? outcome) => Post(() =>
    {
        if (outcome is { } value)
        {
            CompleteProposal(value);
        }
        else
        {
            HideProposal();
        }
    });

    public bool HandleProposalKey(TypingProposalKey key)
    {
        if (!proposal.IsVisible)
        {
            // Nothing on screen: take the gate down so Enter and Esc reach the apps again.
            setGateArmed(false);
            Post(HideProposal);
            return false;
        }

        Post(() => CompleteProposal(key == TypingProposalKey.Accept ? TypingProposalOutcome.Accepted : TypingProposalOutcome.Dismissed));
        return true;
    }

    public bool IsMouseOverProposal() => proposal.IsVisible && proposal.ContainsMouse;

    public void Dispose()
    {
        // An armed gate with no presenter would swallow Enter and Esc in every app.
        setGateArmed(false);
        Post(() =>
        {
            toast.Dispose();
            chip.Dispose();
            proposal.Dispose();
        });
    }

    // MARK: UI thread

    private void DismissToastNow()
    {
        toastTimer++;
        toast.Hide();
    }

    private void DismissChipNow()
    {
        chipTimer++;
        chip.Hide();
    }

    private void CompleteProposal(TypingProposalOutcome outcome)
    {
        if (!proposal.IsVisible || proposalActions is not { } actions)
        {
            // Nothing on screen: this takes the gate down with it.
            HideProposal();
            return;
        }

        HideProposal();
        var action = outcome switch
        {
            TypingProposalOutcome.Accepted => actions.Replace,
            TypingProposalOutcome.Dismissed => actions.Dismiss,
            TypingProposalOutcome.TypedOver => actions.TypedOver,
            TypingProposalOutcome.TimedOut => actions.TimedOut,
            _ => actions.NeverReplace,
        };
        action();
    }

    /// <summary>The only way the proposal leaves the screen, so the gate is never left armed.</summary>
    private void HideProposal()
    {
        proposalTimer++;
        proposalActions = null;
        setGateArmed(false);
        proposal.Hide();
    }

    /// <summary>Runs <paramref name="action"/> after <paramref name="delay"/> unless the timer moved on.</summary>
    private int After(TimeSpan delay, int token, Func<int> current, Action action)
    {
        _ = FireLaterAsync(delay, token, current, action);
        return token;
    }

    private async Task FireLaterAsync(TimeSpan delay, int token, Func<int> current, Action action)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        Post(() =>
        {
            if (current() == token)
            {
                action();
            }
        });
    }

    private (int X, int Y) Pointer() => FixedPoint ?? HintPlacement.CursorPosition();

    private void Post(Action action) => dispatcher.TryEnqueue(() => action());
}
