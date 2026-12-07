namespace Diduny.Win.Core.Typing.Papuga;

// Port of: PhraseTokenAssessment (Packages/PapugaKit/Sources/PapugaKit/Core/PhraseLayoutPolicy.swift)
public abstract record PhraseTokenAssessment
{
    private PhraseTokenAssessment()
    {
    }

    public static PhraseTokenAssessment Keep { get; } = new KeepAssessment();

    public static PhraseTokenAssessment Ambiguous { get; } = new AmbiguousAssessment();

    public sealed record KeepAssessment : PhraseTokenAssessment;

    public sealed record SpellingCandidate(string Word) : PhraseTokenAssessment;

    public sealed record LayoutCandidate(string TargetLayoutId) : PhraseTokenAssessment;

    public sealed record AmbiguousAssessment : PhraseTokenAssessment;
}

// Port of: PhraseLayoutPolicy (Packages/PapugaKit/Sources/PapugaKit/Core/PhraseLayoutPolicy.swift)
public static class PhraseLayoutPolicy
{
    public static PhraseTokenAssessment Assess(
        string originalCore,
        string correctedCore,
        string sourceLanguage,
        string targetLanguage,
        string targetLayoutId,
        bool isAmbiguous,
        Func<string, string, bool> isKnownCorrect)
    {
        if (isAmbiguous || originalCore.Length == 0 || correctedCore.Length == 0)
        {
            return PhraseTokenAssessment.Ambiguous;
        }

        var originalToken = new BufferedToken(originalCore);
        var correctedToken = new BufferedToken(correctedCore);
        if (originalToken.Core.Length == 0 && correctedToken.Core.Length != 0 && isKnownCorrect(correctedCore, targetLanguage))
        {
            return new PhraseTokenAssessment.LayoutCandidate(targetLayoutId);
        }

        if (isKnownCorrect(originalCore, sourceLanguage))
        {
            return PhraseTokenAssessment.Keep;
        }

        if (!isKnownCorrect(correctedCore, targetLanguage))
        {
            return PhraseTokenAssessment.Ambiguous;
        }

        if (!AutoFixDecision.IsCrossScriptConversion(originalCore, correctedCore))
        {
            return new PhraseTokenAssessment.SpellingCandidate(correctedCore);
        }

        return new PhraseTokenAssessment.LayoutCandidate(targetLayoutId);
    }

    public static string? UnanimousTarget(IReadOnlyList<PhraseTokenAssessment> assessments)
    {
        if (assessments.Count < 3)
        {
            return null;
        }

        string? target = null;
        foreach (var assessment in assessments)
        {
            if (assessment is not PhraseTokenAssessment.LayoutCandidate candidate)
            {
                return null;
            }

            if (target is not null && target != candidate.TargetLayoutId)
            {
                return null;
            }

            target = candidate.TargetLayoutId;
        }

        return target;
    }
}
