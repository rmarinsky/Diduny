using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixWordEvaluation.Disposition (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixWordEvaluator.swift)
public enum AutoFixWordDispositionKind
{
    Keep,
    SourceWord,
    ShortWord,
    Uncertain,
    SuggestLayout,
    SuggestSpelling,
    SuggestCompound,

    /// <summary>A single finger slip in the current language (<see cref="NarrowTypoCorrector"/>).</summary>
    FixSpelling,
    Replace,
}

// Port of: AutoFixWordEvaluation.Disposition (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixWordEvaluator.swift).
// The Swift associated values: Keep → <see cref="KeepReason"/>, SuggestSpelling → <see cref="Typo"/>,
// SuggestCompound and FixSpelling → <see cref="Text"/>.
public sealed record AutoFixWordDisposition(
    AutoFixWordDispositionKind Kind,
    AutoFixSkipReason? KeepReason = null,
    SpellingTypoGuardAssessment? Typo = null,
    string? Text = null)
{
    public static AutoFixWordDisposition SourceWord { get; } = new(AutoFixWordDispositionKind.SourceWord);

    public static AutoFixWordDisposition ShortWord { get; } = new(AutoFixWordDispositionKind.ShortWord);

    public static AutoFixWordDisposition Uncertain { get; } = new(AutoFixWordDispositionKind.Uncertain);

    public static AutoFixWordDisposition SuggestLayout { get; } = new(AutoFixWordDispositionKind.SuggestLayout);

    public static AutoFixWordDisposition Replace { get; } = new(AutoFixWordDispositionKind.Replace);

    public static AutoFixWordDisposition Keep(AutoFixSkipReason reason) => new(AutoFixWordDispositionKind.Keep, KeepReason: reason);

    public static AutoFixWordDisposition SuggestSpelling(SpellingTypoGuardAssessment typo) => new(AutoFixWordDispositionKind.SuggestSpelling, Typo: typo);

    public static AutoFixWordDisposition SuggestCompound(string suggestion) => new(AutoFixWordDispositionKind.SuggestCompound, Text: suggestion);

    public static AutoFixWordDisposition FixSpelling(string fixedWord) => new(AutoFixWordDispositionKind.FixSpelling, Text: fixedWord);

    public override string ToString() => Kind switch
    {
        AutoFixWordDispositionKind.Keep => $"keep({KeepReason?.RawValue()})",
        AutoFixWordDispositionKind.SuggestCompound or AutoFixWordDispositionKind.FixSpelling => $"{Kind}(…)",
        _ => Kind.ToString(),
    };
}

// Port of: AutoFixWordEvaluation (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixWordEvaluator.swift)
/// <summary>The synchronous decision for one completed token.</summary>
public sealed record AutoFixWordEvaluation(
    AutoFixWordDisposition Disposition,
    double ScoreOriginal,
    IReadOnlyList<AutoFixTargetCandidate> Candidates,
    AutoFixCandidateGenerator.Selection? Selection,
    double EffectiveScore,
    double Threshold)
{
    public AutoFixTargetCandidate? Replacement =>
        Disposition.Kind == AutoFixWordDispositionKind.Replace ? Selection?.Best : null;
}

// Port of: AutoFixWordEvaluator (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixWordEvaluator.swift)
/// <summary>
/// The production decision for one completed token (spec 13 section 5.1): mapping, dictionaries and safety gates. OS
/// focus, editor mutation and phrase timing belong to the controller. Windows: layouts are <see cref="LayoutInfo"/>
/// (the P2 character map instead of the Mac CharacterMapper cache), the layout language is
/// <see cref="LayoutInfo.LanguageTag"/>, and the personal model is an instance instead of <c>PersonalLayoutModel.shared</c>.
/// </summary>
public sealed class AutoFixWordEvaluator(
    ISpellCheckingClient spellChecker,
    ILanguageScorer scorer,
    PersonalLayoutModel? personalModel = null)
{
    private static readonly Dictionary<string, string> Wrappers = new(StringComparer.Ordinal)
    {
        ["("] = ")",
        ["["] = "]",
        ["{"] = "}",
        ["\""] = "\"",
        ["«"] = "»",
        ["“"] = "”",
    };

    private readonly PersonalLayoutModel model = personalModel ?? new PersonalLayoutModel(_ => null);

    public ISpellCheckingClient SpellChecker => spellChecker;

    public ILanguageScorer Scorer => scorer;

    public AutoFixWordEvaluation Evaluate(
        string word,
        LayoutInfo? source,
        IReadOnlyList<LayoutInfo> targets,
        Configuration config,
        string? previousWord = null)
    {
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(config);

        var originalScore = 0.0;
        var candidates = new List<AutoFixTargetCandidate>();
        AutoFixCandidateGenerator.Selection? selection = null;
        var effectiveScore = 0.0;
        var threshold = config.Threshold;
        AutoFixWordEvaluation Result(AutoFixWordDisposition disposition) =>
            new(disposition, originalScore, candidates, selection, effectiveScore, threshold);

        if (ProtectedLexiconStore.Shared.Match(word)?.ProtectsSource == true)
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.MixedLanguageIntentional));
        }

        var skip = AutoFixDecision.ShouldSkipWord(word, config.MinimumLength);
        if (skip is AutoFixDecision.SkipReason.ContainsDigits or AutoFixDecision.SkipReason.ContainsForbiddenChars)
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.ContainsDigits));
        }

        if (targets.Count == 0)
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.NoTargetLayout));
        }

        if (source is null)
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.MissingMaps));
        }

        var currentLanguage = source.LanguageTag;
        if (string.IsNullOrEmpty(currentLanguage))
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.MissingMaps));
        }

        originalScore = scorer.Score(word, currentLanguage);
        foreach (var target in targets)
        {
            var language = target.LanguageTag;
            if (string.IsNullOrEmpty(language))
            {
                continue;
            }

            var inner = word;
            var leadingWrapper = string.Empty;
            var trailingWrapper = string.Empty;
            while (Graphemes.Count(inner) > 2
                && Graphemes.First(inner) is { } first
                && Graphemes.Last(inner) is { } last
                && Wrappers.TryGetValue(first, out var closing)
                && closing == last)
            {
                leadingWrapper += first;
                trailingWrapper = last + trailingWrapper;
                inner = inner[first.Length..^last.Length];
            }

            var mapped = Convert(inner, source, target);
            if (mapped == inner)
            {
                continue;
            }

            var token = new BufferedToken(inner);
            var coreMapped = Convert(token.Core, source, target);
            var fullValid = IsLexicalToken(mapped) && spellChecker.MappedSpellingStatus(mapped, language) == MappedSpellingStatus.Correct;
            var coreValid = IsLexicalToken(coreMapped) && spellChecker.MappedSpellingStatus(coreMapped, language) == MappedSpellingStatus.Correct;
            var interpretation = LayoutInterpretationPolicy.Select(token, mapped, coreMapped, fullValid, coreValid, boundary: " ");
            var innerPlan = interpretation.Suggestions.Count > 0 ? interpretation.Suggestions[0] : null;
            var ambiguous = interpretation.IsSuggestionOnly;

            // Leading physical-letter keys (e.g. ];f -> їжа) are not English word punctuation. For a trailing key,
            // require a substantial frequency advantage to resolve two real words.
            if (ambiguous && fullValid && (token.LeadingEdge.Length != 0
                || spellChecker.LogFrequency(mapped, language) - spellChecker.LogFrequency(coreMapped, language) >= Math.Log10(4)))
            {
                ambiguous = false;
            }

            if (innerPlan is { } chosen)
            {
                innerPlan = new ReplacementPlan(
                    RawSource: word,
                    CorrectedCore: chosen.CorrectedCore,
                    PreservedLeadingPunctuation: leadingWrapper + chosen.PreservedLeadingPunctuation,
                    PreservedTrailingPunctuation: chosen.PreservedTrailingPunctuation + trailingWrapper,
                    RenderedReplacement: leadingWrapper + chosen.RenderedReplacement + trailingWrapper,
                    Boundary: " ",
                    InterpretationReason: chosen.InterpretationReason);
            }

            var scored = innerPlan?.CorrectedCore ?? mapped;
            candidates.Add(new AutoFixTargetCandidate(
                TargetId: target.Id,
                TargetLang: language,
                Candidate: innerPlan?.RenderedReplacement ?? (leadingWrapper + mapped + trailingWrapper),
                ScoreCandidate: Math.Min(1, scorer.Score(scored, language)
                    + model.Boost(inner, scored, source.Id, target.Id, previousWord)),
                ReplacementPlan: innerPlan,
                IsInterpretationAmbiguous: ambiguous));
        }

        // An unsupported target's language score cannot outrank an exact dictionary match.
        var attested = candidates.Where(c => c.ReplacementPlan is not null).ToList();
        selection = AutoFixCandidateGenerator.Select(attested.Count == 0 ? candidates : attested, originalScore, threshold, config.CandidateSeparation);
        if (selection is { } ranked && attested.Count != 0)
        {
            var meanings = attested.Select(c => c.TargetLang + ":" + c.Candidate).ToHashSet(StringComparer.Ordinal);
            var preferred = attested
                .Where(c => model.HasContextPreference(word, c.ReplacementPlan?.CorrectedCore ?? c.Candidate, source.Id, c.TargetId, previousWord))
                .ToList();
            if (meanings.Count > 1 && preferred.Count == 1)
            {
                var learned = preferred[0];
                selection = new AutoFixCandidateGenerator.Selection(learned, attested.FirstOrDefault(c => c.TargetId != learned.TargetId), false);
            }
            else
            {
                selection = new AutoFixCandidateGenerator.Selection(ranked.Best, ranked.RunnerUp, meanings.Count > 1);
            }
        }

        if (selection?.Best is not { } best)
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.IdenticalCandidate));
        }

        effectiveScore = best.ScoreCandidate;
        if (skip == AutoFixDecision.SkipReason.TooShort)
        {
            return Result(AutoFixWordDisposition.ShortWord);
        }

        var hasCore = new BufferedToken(word).Core.Length != 0;

        // Source spelling must not depend on whether a target interpretation succeeded. A comma or closing bracket
        // cannot invalidate a real word.
        var sourceToken = new BufferedToken(word);

        // A one-letter remainder is not evidence against a verified leading-key conversion such as ];f → їжа.
        var consumesLeadingLetterKeys = best.ReplacementPlan?.InterpretationReason == ReplacementInterpretationReason.LayoutFullToken
            && sourceToken.LeadingEdge.Length != 0 && Graphemes.Count(sourceToken.Core) == 1;
        var sourceWord = consumesLeadingLetterKeys ? word : sourceToken.Core;
        var lexicalCandidate = best.ReplacementPlan?.CorrectedCore ?? best.Candidate;

        // The system English dictionary accepts consonant-only abbreviations such as yt, wt and vtys. Only prefer a
        // frequent cross-script word when the short lowercase source has no English vowel and neither bundled nor
        // learned vocabulary attests it.
        var sourceCharacters = Graphemes.Of(sourceWord);
        var isUnattestedAbbreviation = currentLanguage == "en"
            && sourceCharacters.Length is >= 2 and <= 4
            && sourceCharacters.All(c => c.Length == 1 && c[0] is >= 'a' and <= 'z')
            && !sourceCharacters.Any(c => "aeiou".Contains(c, StringComparison.Ordinal))
            && !spellChecker.IsExplicitlyKnown(sourceWord, currentLanguage)
            && spellChecker.LogFrequency(lexicalCandidate, best.TargetLang) >= 3
            && AutoFixDecision.IsCrossScriptConversion(sourceWord, lexicalCandidate);
        if (hasCore && IsLexicalToken(sourceWord) && !isUnattestedAbbreviation
            && !spellChecker.IsMisspelled(sourceWord, currentLanguage))
        {
            return Result(AutoFixWordDisposition.SourceWord);
        }

        var spellingStatus = spellChecker.MappedSpellingStatus(lexicalCandidate, best.TargetLang);
        if (best.IsInterpretationAmbiguous)
        {
            return Result(AutoFixWordDisposition.SuggestLayout);
        }

        switch (AutoFixDecision.LayoutReplacementGateFor(spellingStatus, WordPlausibility.IsWordLike(lexicalCandidate)))
        {
            case LayoutReplacementGate.RequireProposal:
                return Result(AutoFixWordDisposition.SuggestLayout);
            case LayoutReplacementGate.Suppress:
                // A spell-check guess cannot establish that the layout was wrong. Require independent evidence before
                // asking the target dictionary.
                if (spellingStatus == MappedSpellingStatus.Misspelled
                    && IsLexicalToken(best.Candidate)
                    && AutoFixDecision.ShouldReplace(originalScore, best.ScoreCandidate, threshold)
                    && AutoFixDecision.CompoundLayoutSpellingSuggestion(
                        best.Candidate,
                        best.TargetLang,
                        (_, _) => true,
                        (w, l) => spellChecker.Guesses(w, l)) is { } suggestion)
                {
                    return Result(AutoFixWordDisposition.SuggestCompound(suggestion));
                }

                // Not a layout mistake at all: the mapped text is no word either.
                if (config.SpellingTypoGuardEnabled
                    && NarrowTypoCorrector.Correction(word, currentLanguage, spellChecker, character => KeyCode(source, character)) is { } fixedWord)
                {
                    return Result(AutoFixWordDisposition.FixSpelling(fixedWord));
                }

                // Slang and jargon are in no dictionary, so a missing dictionary entry cannot veto the conversion by
                // itself (IsUndictionariedLayoutSlip).
                if (!IsLexicalToken(sourceWord)
                    || !IsUndictionariedLayoutSlip(sourceWord, lexicalCandidate, originalScore, best.ScoreCandidate))
                {
                    return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.BelowThreshold));
                }

                return Result(selection?.IsAmbiguous == true ? AutoFixWordDisposition.SuggestLayout : AutoFixWordDisposition.Replace);
            default:
                break;
        }

        // A language score is not the probability that a word is spelled correctly. Exact cross-script dictionary
        // evidence remains useful even when the scorer cannot identify the language of a short, isolated word.
        var verifiedLayoutWord = spellingStatus == MappedSpellingStatus.Correct
            && Graphemes.Count(lexicalCandidate) >= 2
            && WordPlausibility.IsWordLike(lexicalCandidate)
            && (AutoFixDecision.IsCrossScriptConversion(word, best.Candidate)
                || (spellChecker.MappedSpellingStatus(sourceWord, currentLanguage) == MappedSpellingStatus.Misspelled
                    && targets.FirstOrDefault(t => t.Id == best.TargetId) is { } bestTarget
                    && Convert(best.Candidate, bestTarget, source) == word));

        // Only a plausible source-language token can be an ordinary spelling typo. Stripping physical layout keys
        // (e.g. lzre. -> lzre -> lure) invents a different word.
        if (config.SpellingTypoGuardEnabled && IsLexicalToken(word) && (!verifiedLayoutWord || originalScore >= 0.5))
        {
            var typo = AutoFixDecision.SpellingTypoGuardAssessmentFor(
                word,
                best.Candidate,
                currentLanguage,
                config.SpellingTypoGuardMinimumLength,
                config.SpellingTypoGuardMaximumDistance,
                (w, l) => !spellChecker.IsMisspelled(w, l),
                (w, l) => spellChecker.Guesses(w, l));
            if (typo.ShouldSuppressAutoReplace)
            {
                return Result(AutoFixWordDisposition.SuggestSpelling(typo));
            }
        }

        var adjustment = ProtectedLexiconPredictionScorer.Adjustment(word, best.Candidate, best.ScoreCandidate, threshold);
        effectiveScore = adjustment.AdjustedCandidateScore;
        threshold = adjustment.AdjustedThreshold;
        var mixed = AutoFixMixedLanguagePolicy.Decision(
            word,
            best.Candidate,
            currentLanguage,
            best.TargetLang,
            originalScore,
            effectiveScore,
            threshold,
            verifiedLayoutWord);
        if (mixed is MixedLanguageDecision.SkipAsIntentional)
        {
            return Result(AutoFixWordDisposition.Keep(AutoFixSkipReason.MixedLanguageIntentional));
        }

        if (!verifiedLayoutWord && !AutoFixDecision.ShouldReplace(originalScore, effectiveScore, threshold))
        {
            return Result(AutoFixWordDisposition.Uncertain);
        }

        if (!hasCore)
        {
            return Result(AutoFixWordDisposition.Uncertain);
        }

        if (!IsPlausibleAutomaticTarget(lexicalCandidate, best.TargetLang, spellChecker))
        {
            return Result(AutoFixWordDisposition.Uncertain);
        }

        return Result(selection?.IsAmbiguous == true ? AutoFixWordDisposition.SuggestLayout : AutoFixWordDisposition.Replace);
    }

    /// <summary>
    /// The system English dictionary accepts almost any two or three letters, and a language score says nothing about
    /// spelling. An automatic replacement must land on something that reads as a word; with only two letters it must
    /// also be attested by the frequency or learned vocabulary.
    /// </summary>
    public static bool IsPlausibleAutomaticTarget(string candidate, string language, ISpellCheckingClient spellChecker)
    {
        ArgumentNullException.ThrowIfNull(spellChecker);

        // An unplanned candidate still carries its edge punctuation (`роблю)`).
        var core = new BufferedToken(candidate).Core;
        if (spellChecker.IsExplicitlyKnown(core, language))
        {
            return true;
        }

        return Graphemes.Of(core).Count(Graphemes.IsLetter) > 2 && WordPlausibility.IsWordLike(core);
    }

    /// <summary>
    /// A word in neither dictionary that is still plainly typed in the wrong layout: the typed text scores as nothing
    /// while the mapped text reads as a word and scores clearly more.
    /// </summary>
    public static bool IsUndictionariedLayoutSlip(string source, string candidate, double scoreOriginal, double scoreCandidate) =>
        Graphemes.Count(source) >= 4
        && AutoFixDecision.IsCrossScriptConversion(source, candidate)
        && WordPlausibility.IsWordLike(candidate)

        // 0.03: correctly typed translit slang (`афтер`, 0.048) sits just above.
        && scoreOriginal <= 0.03
        && (scoreCandidate >= (3 * scoreOriginal) + 0.01 || !WordPlausibility.IsWordLike(source));

    /// <summary>
    /// A short source token that is a real word in the current language yet maps to a common word of the target one
    /// (`ot → ще`). Inside a wrong-layout run it must not count as a contradiction.
    /// </summary>
    public static bool IsAmbiguousShortSourceWord(string word, string candidate, string targetLanguage, ISpellCheckingClient spellChecker)
    {
        ArgumentNullException.ThrowIfNull(spellChecker);
        var core = new BufferedToken(word).Core;
        var mapped = new BufferedToken(candidate).Core;
        return Graphemes.Count(core) is >= 2 and <= 3
            && core == word
            && AutoFixDecision.IsCrossScriptConversion(core, mapped)
            && spellChecker.LogFrequency(mapped, targetLanguage) >= 2;
    }

    private static bool IsLexicalToken(string word)
    {
        var pieces = word.Split(['-', '\'', '’', 'ʼ']);
        return pieces.Length != 0 && pieces.All(p => p.Length != 0 && Graphemes.Of(p).All(Graphemes.IsLetter));
    }

    /// <summary>Mac <c>mapper.convert(text:fromSourceID:toSourceID:)</c>; the same layout returns the text.</summary>
    private static string Convert(string text, LayoutInfo from, LayoutInfo to) =>
        from.Id == to.Id ? text : CharacterMapper.Convert(text, from.Map, to.Map);

    /// <summary>Mac <c>mapper.mapping(for:sourceID:)?.keyCode</c>: the scan code that types the character.</summary>
    private static ushort? KeyCode(LayoutInfo layout, string character) =>
        layout.Map.TryGetStrokes(character, out var strokes) && strokes.Length != 0 ? strokes[^1].ScanCode : null;

    // Port of: AutoFixWordEvaluator.Configuration
    public sealed record Configuration
    {
        public int MinimumLength { get; init; } = 2;

        public double Threshold { get; init; } = 0.35;

        public double CandidateSeparation { get; init; } = 0.15;

        public bool SpellingTypoGuardEnabled { get; init; } = true;

        public int SpellingTypoGuardMinimumLength { get; init; } = 4;

        public int SpellingTypoGuardMaximumDistance { get; init; } = 1;
    }
}

// Port of: AutoFixKeyEventText (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixKeyEventText.swift). The flags
// argument of typesOverProposal becomes "Ctrl or Win held" (spec 13 section 6.1).
public static class AutoFixKeyEventText
{
    /// <summary>Drops control characters except Tab, LF and CR.</summary>
    public static string Sanitized(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new System.Text.StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsControl(rune) || rune.Value is 9 or 10 or 13)
            {
                result.Append(rune.ToString());
            }
        }

        return result.ToString();
    }

    /// <summary>Whether a keystroke types over an open proposal (demoting it to a chip) rather than dismissing it.</summary>
    public static bool TypesOverProposal(string text, bool ctrlOrWinHeld)
    {
        ArgumentNullException.ThrowIfNull(text);
        return !ctrlOrWinHeld && text.EnumerateRunes().Any(r => !IsControl(r));
    }

    /// <summary>Foundation <c>CharacterSet.controlCharacters</c>: Cc and Cf.</summary>
    private static bool IsControl(System.Text.Rune rune) =>
        System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format;
}
