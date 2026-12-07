namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixTargetSession (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift). Windows: the
// UIA snapshot at the first key of a word and the foreground app id stand in for the AX element and the pid.
internal sealed record AutoFixTargetSession(FieldSnapshot? Snapshot, string AppId);

// Port of: AutoFixTargetValidation (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift)
internal sealed record AutoFixTargetValidation(AutoFixTargetValidation.Kind State, string? Reason = null)
{
    public enum Kind
    {
        Verified,
        Changed,
        Unverifiable,
    }

    public static AutoFixTargetValidation Verified { get; } = new(Kind.Verified);

    public bool CanMutate => State == Kind.Verified;

    public static AutoFixTargetValidation Changed(string reason) => new(Kind.Changed, reason);

    public static AutoFixTargetValidation Unverifiable(string reason) => new(Kind.Unverifiable, reason);
}

// Port of: TextReplacementResult (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift)
/// <summary>A committed rewrite. <see cref="RecoveryAnchor"/> finds the replacement again for undo; null on the blind
/// path, where nothing can be read back and so nothing is offered for undo.</summary>
internal sealed record TextReplacementResult(TextReplacementAnchor? RecoveryAnchor);

// Port of: AutoFixTargetValidator (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift), rebuilt
// over IFocusedField and ITextWriter (spec 13 sections 6.6-6.7).
/// <summary>
/// Pins a typed word to the focused field and rewrites it. There is no AX range on Windows: the anchor is the text
/// before the caret. The verified path reads it back, finds <c>source + boundary</c> (at the end, or once at a word
/// start with the characters typed since after it), deletes from there and retypes. The blind path (no readback) is
/// only for a word just ended by Space, at most 48 graphemes, with no key since: delete and type, no undo.
/// </summary>
internal sealed class TypingTargetValidator(IFocusedField focusedField, ITextWriter writer)
{
    /// <summary>How much text before the caret one readback asks for.</summary>
    public const int ReadbackLength = 1024;

    /// <summary>The blind path never deletes more than this many graphemes plus the boundary.</summary>
    public const int BlindMaxGraphemes = 48;

    private TextReplacementAnchor? blindAnchor;
    private int blindAnchorGeneration;
    private int boundaryGeneration;
    private int keysSinceBoundary = 1;

    public AutoFixTargetSession? Session { get; private set; }

    /// <summary>Mac <c>lastFailureReason</c>: why the last anchor capture failed.</summary>
    public string? LastFailureReason { get; private set; }

    /// <summary>Mac <c>lastReplaceFailureReason</c>: why the last rewrite failed.</summary>
    public string? LastReplaceFailureReason { get; private set; }

    /// <summary>True once a write was sent; the controller then calls <see cref="ITextWriter.ReleaseHeldKeys"/>.</summary>
    public bool Wrote { get; private set; }

    public void StartSession(string appId) => Session = new AutoFixTargetSession(focusedField.Snapshot(), appId);

    public void Reset() => Session = null;

    /// <summary>Every key, before it is handled. Kills a blind anchor: its text is no longer just before the caret.</summary>
    public void NoteKeystroke() => keysSinceBoundary += 1;

    /// <summary>A boundary key, before the word it ends is judged.</summary>
    public void NoteBoundaryKey()
    {
        keysSinceBoundary = 0;
        boundaryGeneration += 1;
    }

    /// <summary>Releases the keys the writer held, when a write was sent since the last call.</summary>
    public void ReleaseIfWritten()
    {
        if (!Wrote)
        {
            return;
        }

        Wrote = false;
        writer.ReleaseHeldKeys();
    }

    // Port of: AutoFixTargetValidator.validateCurrentTarget
    public AutoFixTargetValidation ValidateCurrentTarget(string expectedAppId, string source, string boundary)
    {
        if (Session is not { } session)
        {
            return AutoFixTargetValidation.Unverifiable("missing_session");
        }

        if (!string.Equals(session.AppId, expectedAppId, StringComparison.Ordinal))
        {
            return AutoFixTargetValidation.Changed("bundle_changed");
        }

        if (session.Snapshot is not { } initial)
        {
            return AutoFixTargetValidation.Unverifiable("missing_initial_focused_element");
        }

        if (focusedField.Snapshot() is not { } current)
        {
            return AutoFixTargetValidation.Unverifiable("missing_current_focused_element");
        }

        return current.Signature == initial.Signature
            ? AutoFixTargetValidation.Verified
            : AutoFixTargetValidation.Changed("focused_element_changed");
    }

    // Port of: AutoFixTargetValidator.typedWordStandsAloneRejection
    /// <summary>Null when the field proves the word stands alone (start of the text, or after whitespace).</summary>
    public string? TypedWordStandsAloneRejection(string source, string boundary)
    {
        var text = focusedField.TextBeforeCaret(ReadbackLength);
        if (text is null)
        {
            return "value_unreadable";
        }

        foreach (var rendering in Renderings(boundary))
        {
            var needle = source + rendering;
            if (!text.EndsWith(needle, StringComparison.Ordinal))
            {
                continue;
            }

            var start = text.Length - needle.Length;
            return start == 0 || char.IsWhiteSpace(text[start - 1]) ? null : "glued_to_text";
        }

        return "word_not_in_value";
    }

    // Port of: AutoFixTargetValidator.captureReplacementAnchor
    public TextReplacementAnchor? CaptureReplacementAnchor(
        AutoFixTargetSession session,
        string expectedAppId,
        string source,
        string boundary,
        bool allowsKeyboardFallback = true)
    {
        LastFailureReason = null;
        if (FieldFailure(session, expectedAppId) is { } failure)
        {
            LastFailureReason = failure;
            return null;
        }

        var text = focusedField.TextBeforeCaret(ReadbackLength);
        if (text is not null)
        {
            if (Locate(text, source, boundary) is null)
            {
                LastFailureReason = "word_not_in_value";
                return null;
            }

            return new TextReplacementAnchor(session.Snapshot?.Signature, source, boundary.Length, AllowsKeyboardFallback: false)
            {
                Boundary = boundary,
            };
        }

        var graphemes = Graphemes.Count(source);
        if (!allowsKeyboardFallback || boundary != " " || graphemes is 0 or > BlindMaxGraphemes || keysSinceBoundary != 0)
        {
            LastFailureReason = "value_unreadable";
            return null;
        }

        var anchor = new TextReplacementAnchor(session.Snapshot?.Signature, source, 1, AllowsKeyboardFallback: true) { Boundary = " " };
        blindAnchor = anchor;
        blindAnchorGeneration = boundaryGeneration;
        return anchor;
    }

    // Port of: AutoFixTargetValidator.isReplacementAnchorValid
    public bool IsReplacementAnchorValid(TextReplacementAnchor anchor)
    {
        if (anchor.AllowsKeyboardFallback)
        {
            return IsBlindAnchorLive(anchor);
        }

        if (!SameField(anchor.Field))
        {
            return false;
        }

        var text = focusedField.TextBeforeCaret(ReadbackLength);
        return text is not null && Locate(text, anchor.ExpectedSource, BoundaryOf(anchor)) is not null;
    }

    // Port of: AutoFixTargetValidator.captureRetroactiveAnchor
    /// <summary>Finds a run the user typed past by its text: once, at a word start, before the caret.</summary>
    public TextReplacementAnchor? CaptureRetroactiveAnchor(string expectedAppId, FieldSignature? expectedField, string source, string boundary)
    {
        if (Session is { } session && !string.Equals(session.AppId, expectedAppId, StringComparison.Ordinal))
        {
            return null;
        }

        if (!SameField(expectedField))
        {
            return null;
        }

        var text = focusedField.TextBeforeCaret(ReadbackLength);
        if (text is null || Locate(text, source, boundary) is null)
        {
            return null;
        }

        return new TextReplacementAnchor(expectedField, source, boundary.Length, AllowsKeyboardFallback: false) { Boundary = boundary };
    }

    // Port of: AutoFixTargetValidator.replaceAnchoredText
    public TextReplacementResult? ReplaceAnchoredText(TextReplacementAnchor anchor, string replacement)
    {
        LastReplaceFailureReason = null;
        if (focusedField.IsPassword())
        {
            LastReplaceFailureReason = "secure_field";
            return null;
        }

        return anchor.AllowsKeyboardFallback ? ReplaceBlind(anchor, replacement) : ReplaceVerified(anchor, replacement);
    }

    /// <summary>The ways a typed boundary can read back: Enter as "\r", "\n" or "\r\n".</summary>
    internal static IReadOnlyList<string> Renderings(string boundary) => boundary switch
    {
        "\r" or "\n" or "\r\n" => ["\r\n", "\n", "\r"],
        _ => [boundary],
    };

    /// <summary>
    /// Where <c>source + boundary</c> sits in <paramref name="text"/>: at its end (nothing typed since), else exactly
    /// once at a word start with only the characters typed since after it.
    /// </summary>
    internal static (string Needle, string Rendering, string TypedSince)? Locate(string text, string source, string boundary)
    {
        if (source.Length == 0)
        {
            return null;
        }

        foreach (var rendering in Renderings(boundary))
        {
            var needle = source + rendering;
            if (text.EndsWith(needle, StringComparison.Ordinal))
            {
                return (needle, rendering, string.Empty);
            }
        }

        (string, string, string)? found = null;
        foreach (var rendering in Renderings(boundary))
        {
            var needle = source + rendering;
            var index = text.IndexOf(needle, StringComparison.Ordinal);
            while (index >= 0)
            {
                if (index == 0 || char.IsWhiteSpace(text[index - 1]))
                {
                    if (found is not null)
                    {
                        return null;
                    }

                    found = (needle, rendering, text[(index + needle.Length)..]);
                }

                index = text.IndexOf(needle, index + 1, StringComparison.Ordinal);
            }

            if (found is not null)
            {
                return found;
            }
        }

        return found;
    }

    private static string BoundaryOf(TextReplacementAnchor anchor) =>
        anchor.Boundary ?? (anchor.BoundaryUtf16Length == 0 ? string.Empty : new string(' ', anchor.BoundaryUtf16Length));

    /// <summary>The characters typed since, as keys to send again: Enter as one "\r".</summary>
    private static string AsTyped(string text) => text.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');

    private bool IsBlindAnchorLive(TextReplacementAnchor anchor) =>
        ReferenceEquals(anchor, blindAnchor) && blindAnchorGeneration == boundaryGeneration && keysSinceBoundary == 0;

    private string? FieldFailure(AutoFixTargetSession session, string expectedAppId)
    {
        if (!string.Equals(session.AppId, expectedAppId, StringComparison.Ordinal))
        {
            return "bundle_changed";
        }

        if (session.Snapshot is not { } initial)
        {
            return "missing_initial_focused_element";
        }

        if (focusedField.Snapshot() is not { } current)
        {
            return "missing_current_focused_element";
        }

        if (current.Signature != initial.Signature)
        {
            return "focused_element_changed";
        }

        return current.IsPassword ? "secure_field" : null;
    }

    private bool SameField(FieldSignature? expected)
    {
        if (expected is null)
        {
            return true;
        }

        return focusedField.Snapshot() is { } current && current.Signature == expected.Value;
    }

    private TextReplacementResult? ReplaceBlind(TextReplacementAnchor anchor, string replacement)
    {
        if (!IsBlindAnchorLive(anchor))
        {
            LastReplaceFailureReason = "typed_past_blind_anchor";
            return null;
        }

        Wrote = true;
        var outcome = writer.Write(new TextWrite(Graphemes.Count(anchor.ExpectedSource) + 1, replacement + " ", ExpectedSuffix: null));
        blindAnchor = null;
        if (outcome is TextWriteOutcome.Sent or TextWriteOutcome.Committed)
        {
            return new TextReplacementResult(RecoveryAnchor: null);
        }

        LastReplaceFailureReason = "write_failed";
        return null;
    }

    private TextReplacementResult? ReplaceVerified(TextReplacementAnchor anchor, string replacement)
    {
        if (!SameField(anchor.Field))
        {
            LastReplaceFailureReason = "focused_element_changed";
            return null;
        }

        var text = focusedField.TextBeforeCaret(ReadbackLength);
        if (text is null)
        {
            LastReplaceFailureReason = "value_unreadable";
            return null;
        }

        var boundary = BoundaryOf(anchor);
        if (Locate(text, anchor.ExpectedSource, boundary) is not { } located)
        {
            LastReplaceFailureReason = "editor_content_mismatch";
            return null;
        }

        var boundaryAsTyped = AsTyped(located.Rendering);
        var write = new TextWrite(
            Graphemes.Count(located.Needle + located.TypedSince),
            replacement + boundaryAsTyped + AsTyped(located.TypedSince),
            replacement + located.Rendering + located.TypedSince);
        Wrote = true;
        var outcome = writer.Write(write);
        if (outcome != TextWriteOutcome.Committed)
        {
            LastReplaceFailureReason = outcome == TextWriteOutcome.NotConfirmed ? "replacement_not_confirmed" : "write_failed";
            return null;
        }

        var recovery = new TextReplacementAnchor(anchor.Field, replacement, boundary.Length, AllowsKeyboardFallback: false)
        {
            Boundary = anchor.Boundary ?? boundary,
        };
        return new TextReplacementResult(recovery);
    }
}
