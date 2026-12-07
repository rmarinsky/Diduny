namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixTargetCandidate (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixCandidateGenerator.swift)
/// <summary>One transliteration candidate for a target layout, paired with its language score.</summary>
public sealed record AutoFixTargetCandidate(
    string TargetId,
    string TargetLang,
    string Candidate,
    double ScoreCandidate,
    ReplacementPlan? ReplacementPlan = null,
    bool IsInterpretationAmbiguous = false);

// Port of: AutoFixCandidateGenerator (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixCandidateGenerator.swift)
/// <summary>Picks the best target layout among several candidates and detects a too-close-to-call pair.</summary>
public static class AutoFixCandidateGenerator
{
    /// <summary>Orders by margin, then by score, then by input order. Null when there are no candidates.</summary>
    public static Selection? Select(IReadOnlyList<AutoFixTargetCandidate> candidates, double scoreOriginal, double threshold, double separation)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var ordered = candidates
            .Select((candidate, offset) => (candidate, offset))
            .OrderByDescending(x => x.candidate.ScoreCandidate - scoreOriginal)
            .ThenByDescending(x => x.candidate.ScoreCandidate)
            .ThenBy(x => x.offset)
            .Select(x => x.candidate)
            .ToList();

        var best = ordered[0];
        var runnerUp = ordered.Count > 1 ? ordered[1] : null;

        var ambiguous = runnerUp is not null
            && AutoFixDecision.ShouldReplace(scoreOriginal, best.ScoreCandidate, threshold)
            && AutoFixDecision.ShouldReplace(scoreOriginal, runnerUp.ScoreCandidate, threshold)
            && Math.Abs(best.ScoreCandidate - runnerUp.ScoreCandidate) < separation;

        return new Selection(best, runnerUp, ambiguous);
    }

    /// <param name="Best">The top candidate.</param>
    /// <param name="RunnerUp">The second candidate, if any.</param>
    /// <param name="IsAmbiguous">Both top candidates clear the threshold yet sit within the separation.</param>
    public sealed record Selection(AutoFixTargetCandidate Best, AutoFixTargetCandidate? RunnerUp, bool IsAmbiguous);
}
