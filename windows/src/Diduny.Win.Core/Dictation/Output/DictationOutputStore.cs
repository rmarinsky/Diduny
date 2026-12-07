using System.Text;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Dictation.Output;

/// <summary>The latest text-translated preview of the spoken words.</summary>
public sealed record ConvertedPreview(DictationOutput Output, string Source, string Text);

// Port of: LiveDictationOverlayStore (Diduny/Features/DictationOverlay/LiveDictationOverlayStore.swift), the dictation
// and voice translation part: the live text with its spoken-words fallback, the output picker state, spoken commands,
// the converted preview, the cut (commitProvisional) and the Copy mark. Meeting turns stay in the meeting panel (P6).
/// <summary>What the live panel of a dictation or voice translation shows. Pure; call it on one thread.</summary>
public sealed class DictationOutputStore
{
    /// <summary>The translation endpoint carries the text; past this the preview cannot refresh, so the panel goes back
    /// to the spoken words instead of freezing on an old translation; Stop translates the final text.</summary>
    public const int MaxPreviewSourceBytes = 1500;

    private string fallbackFinalText = string.Empty;
    private string fallbackProvisionalText = string.Empty;
    private (string Settled, string Tail)? copyMark;

    /// <summary>Voice translation: tokens that are not translation output are the spoken words.</summary>
    public bool IsTranslationMode { get; private set; }

    /// <summary>Recording (the Swift <c>canStop</c>); after Stop the panel is static.</summary>
    public bool IsRecording { get; set; }

    /// <summary>The pasted result replaces the live text (Swift phase <c>.pasted</c>).</summary>
    public bool IsPasted { get; set; }

    public string FinalText { get; set; } = string.Empty;

    public string ProvisionalText { get; set; } = string.Empty;

    /// <summary>What the live stream produces for this session.</summary>
    public DictationOutput NativeOutput { get; private set; } = DictationOutput.Original;

    /// <summary>Output of the session or picked in the panel, before any spoken command.</summary>
    public DictationOutput PickedOutput { get; private set; } = DictationOutput.Original;

    /// <summary>"Translate into X" said as the first or last final words.</summary>
    public VoiceTranslationCommand? VoiceCommand { get; private set; }

    /// <summary>Off after Undo or a manual pick, and when voice commands are off or unavailable.</summary>
    public bool ListensForVoiceCommands { get; private set; }

    /// <summary>Empty hides the output picker.</summary>
    public IReadOnlyList<DictationOutput> OutputOptions { get; private set; } = [];

    public ConvertedPreview? ConvertedPreview { get; set; }

    public bool IsCopied { get; private set; }

    /// <summary>Output for the whole recording at Stop.</summary>
    public DictationOutput SelectedOutput => VoiceCommand?.Output ?? PickedOutput;

    /// <summary>The output the title and caption follow.</summary>
    public DictationOutput DisplayedOutput => OutputOptions.Count > 0 ? SelectedOutput : NativeOutput;

    /// <summary>Title "Translating" (else "Dictating").</summary>
    public bool IsTranslating => !DisplayedOutput.IsOriginal;

    public string VisibleText
    {
        get
        {
            if (SelectedOutput == NativeOutput || IsPasted)
            {
                return BestText(includeProvisional: true);
            }

            if (SelectedOutput.IsOriginal)
            {
                return SpokenText;
            }

            return IsShowingConvertedPreview && ConvertedPreview is { } preview ? preview.Text : SpokenText;
        }
    }

    public bool HasText => VisibleText.Length > 0;

    /// <summary>Spoken words still waiting for a text-translated preview, or null when the stream already produces the
    /// selected output.</summary>
    public string? OutputSourceText
    {
        get
        {
            if (SelectedOutput == NativeOutput || SelectedOutput.IsOriginal)
            {
                return null;
            }

            var text = VoiceCommand?.RemainingText ?? SpokenText;
            return text.Length == 0 ? null : text;
        }
    }

    public bool IsPreviewable => Encoding.UTF8.GetByteCount(OutputSourceText ?? string.Empty) <= MaxPreviewSourceBytes;

    /// <summary>The caption says "Translation after Stop".</summary>
    public bool PreviewPastLimit => SelectedOutput != NativeOutput && !IsPreviewable;

    /// <summary>True while the panel shows the text-translated preview instead of the spoken words.</summary>
    public bool IsShowingConvertedPreview =>
        !IsPasted && SelectedOutput != NativeOutput && !SelectedOutput.IsOriginal && ConvertedPreview?.Output == SelectedOutput && IsPreviewable;

    /// <summary>A preview request is due (Swift <c>needsOutputPreview</c>).</summary>
    public bool NeedsOutputPreview
    {
        get
        {
            if (!IsRecording || SelectedOutput.TargetLanguage is null || OutputSourceText is not { } source || !IsPreviewable)
            {
                return false;
            }

            return ConvertedPreview is not { } preview || preview.Output != SelectedOutput || preview.Source != source;
        }
    }

    /// <summary>What Copy copies: only the text since the last copy, the unfinished line again (Swift <c>textSinceCopy</c>).</summary>
    public string TextSinceCopy => copyMark is { } mark ? TextAfter(VisibleText, mark.Settled) : VisibleText;

    /// <summary>False when "Copy new" would copy nothing, or only the same unfinished line again.</summary>
    public bool HasNewSinceCopy
    {
        get
        {
            var text = TextSinceCopy;
            return text.Length > 0 && text != copyMark?.Tail;
        }
    }

    private string SpokenFinalText => (NativeOutput.IsOriginal ? FinalText : fallbackFinalText).Trim();

    private string SpokenText => NativeOutput.IsOriginal
        ? BestText(includeProvisional: true)
        : (fallbackFinalText + fallbackProvisionalText).Trim();

    public void Reset(bool translationMode)
    {
        IsTranslationMode = translationMode;
        IsRecording = false;
        IsPasted = false;
        FinalText = string.Empty;
        ProvisionalText = string.Empty;
        fallbackFinalText = string.Empty;
        fallbackProvisionalText = string.Empty;
        copyMark = null;
        IsCopied = false;
        NativeOutput = DictationOutput.Original;
        PickedOutput = DictationOutput.Original;
        VoiceCommand = null;
        ListensForVoiceCommands = false;
        OutputOptions = [];
        ConvertedPreview = null;
    }

    public void ConfigureOutput(DictationOutput native, IReadOnlyList<DictationOutput> options, bool listensForVoiceCommands)
    {
        NativeOutput = native;
        PickedOutput = native;
        VoiceCommand = null;
        ListensForVoiceCommands = listensForVoiceCommands;
        OutputOptions = options;
        ConvertedPreview = null;
    }

    /// <summary>A manual pick, or Undo, wins over spoken commands for the rest of the recording.</summary>
    public void PickOutput(DictationOutput output)
    {
        PickedOutput = output;
        VoiceCommand = null;
        ListensForVoiceCommands = false;
    }

    /// <summary>Re-checks the start and end of the final words for a spoken command.</summary>
    public void UpdateVoiceCommand(VoiceTranslationCommandPosition position, IReadOnlySet<string> languages)
    {
        if (ListensForVoiceCommands)
        {
            ApplyVoiceCommand(VoiceTranslationCommand.Detect(SpokenFinalText, position, languages));
        }
    }

    public void ApplyVoiceCommand(VoiceTranslationCommand? command)
    {
        if (ListensForVoiceCommands && command != VoiceCommand)
        {
            VoiceCommand = command;
        }
    }

    public void ProcessTokens(IReadOnlyList<RealtimeToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var provisionalPrimary = string.Empty;
        var provisionalFallback = string.Empty;
        foreach (var token in tokens)
        {
            if (token.Text.Length == 0)
            {
                continue;
            }

            var primary = !IsTranslationMode || token.IsTranslationOutput;
            if (token.IsFinal)
            {
                if (primary)
                {
                    FinalText += token.Text;
                }
                else
                {
                    fallbackFinalText += token.Text;
                }
            }
            else if (primary)
            {
                provisionalPrimary += token.Text;
            }
            else
            {
                provisionalFallback += token.Text;
            }
        }

        if (provisionalPrimary.Length > 0 || provisionalFallback.Length > 0)
        {
            ProvisionalText = provisionalPrimary;
            fallbackProvisionalText = provisionalFallback;
        }
        else if (tokens.Any(token => token.IsFinal))
        {
            ProvisionalText = string.Empty;
            fallbackProvisionalText = string.Empty;
        }
    }

    /// <summary>At a cut: the old engine's provisional text stays (ADR-0013 D1, C6).</summary>
    public void CommitProvisional()
    {
        FinalText += ProvisionalText;
        ProvisionalText = string.Empty;
    }

    public string BestText(bool includeProvisional)
    {
        var primary = (FinalText + (includeProvisional ? ProvisionalText : string.Empty)).Trim();
        return primary.Length > 0
            ? primary
            : (fallbackFinalText + (includeProvisional ? fallbackProvisionalText : string.Empty)).Trim();
    }

    /// <summary>Copy: "Copied" stays until the next recording (<see cref="Reset"/>), whatever text comes after.</summary>
    public void MarkCopied()
    {
        IsCopied = true;
        var settled = BestText(includeProvisional: false);
        copyMark = (settled, TextAfter(VisibleText, settled));
    }

    private static string TextAfter(string text, string settled) =>
        text.StartsWith(settled, StringComparison.Ordinal) ? text[settled.Length..].Trim() : text;
}
