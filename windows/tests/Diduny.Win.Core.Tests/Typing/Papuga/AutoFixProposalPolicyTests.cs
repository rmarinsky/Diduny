using System.Text.Json.Nodes;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: AutoFixProposalPolicyTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixProposalPolicyTests.swift), 11 tests.
public sealed class AutoFixProposalPolicyTests
{
    [Fact]
    public void Controller_persists_the_presented_candidate_and_its_identity()
    {
        using var harness = new ControllerHarness(withDecisionStore: true);
        var proposal = MakeProposal(AutoFixProposalKind.Compound, "ghbdsn", "привіт", scoreOriginal: 0.12, threshold: 0.5);

        harness.Controller.RecordProposalPresentation(proposal);

        var observation = Assert.Single(harness.DecisionEntries());
        Assert.Equal(proposal.Id, observation.Id);
        Assert.Equal("привіт", observation.SelectedCandidate);
        Assert.Equal("compound", observation.ProposalContext?.Kind);
        Assert.Equal(0.12, observation.OriginalScore);
        Assert.Equal(0.5, observation.Threshold);
        Assert.Null(observation.EffectiveCandidateScore);
    }

    [Fact]
    public void Presented_proposal_round_trips_the_actual_candidate_and_shared_id()
    {
        foreach (var kind in Enum.GetValues<AutoFixProposalKind>())
        {
            var proposal = MakeProposal(kind, "(ghbds!)", "(привіт!)");
            var observation = proposal.DecisionObservation(0.35, 0.15, 2);
            var restored = AutoFixDecisionObservation.FromJson(JsonNode.Parse(observation.ToJson().ToJsonString()));
            Assert.NotNull(restored);
            Assert.Equal(proposal.Id, restored.Id);
            Assert.Equal("(привіт!)", restored.SelectedCandidate);
            Assert.Equal("(ghbds!)", restored.Source);
            Assert.Equal("ghbds", restored.ProposalContext?.SourceCore);
            Assert.Equal("(", restored.ProposalContext?.LeadingPunctuation);
            Assert.Equal("!)", restored.ProposalContext?.TrailingPunctuation);
            Assert.Equal(char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..], restored.ProposalContext?.Kind);
            Assert.Equal(AutoFixDecisionOutcome.Proposed, restored.Outcome);
            if (kind == AutoFixProposalKind.Compound)
            {
                Assert.Null(restored.EffectiveCandidateScore);
            }
        }
    }

    [Fact]
    public void Legacy_observations_without_proposal_context_still_decode()
    {
        var proposal = MakeProposal(AutoFixProposalKind.Detected);
        var json = proposal.DecisionObservation(0.35, 0.15, 2).ToJson();
        json.Remove("proposalContext");
        var legacy = AutoFixDecisionObservation.FromJson(JsonNode.Parse(json.ToJsonString()));
        Assert.NotNull(legacy);
        Assert.Null(legacy.ProposalContext);
        Assert.Equal(proposal.Original, legacy.Source);
        Assert.Equal(proposal.Candidate, legacy.SelectedCandidate);
    }

    [Fact]
    public void Spelling_proposal_is_occurrence_only_and_does_not_switch_layout()
    {
        var proposal = MakeProposal(AutoFixProposalKind.Spelling);
        Assert.False(proposal.CreatesRuleOnAcceptance);
        Assert.False(proposal.ChangesInputLayout);
        Assert.Equal(AutoFixDecisionCandidateOrigin.Spelling, proposal.CandidateOrigin);
    }

    [Fact]
    public void Detected_layout_proposal_keeps_existing_layout_behavior()
    {
        var proposal = MakeProposal(AutoFixProposalKind.Detected);
        Assert.True(proposal.CreatesRuleOnAcceptance);
        Assert.True(proposal.ChangesInputLayout);
        Assert.Equal(AutoFixDecisionCandidateOrigin.KeyboardLayout, proposal.CandidateOrigin);
    }

    [Fact]
    public void Only_never_replace_persists_an_ignore_decision()
    {
        Assert.False(TypingProposalOutcome.Dismissed.ShouldAddToAllowlist());
        Assert.False(TypingProposalOutcome.TimedOut.ShouldAddToAllowlist());
        Assert.False(TypingProposalOutcome.Accepted.ShouldAddToAllowlist());
        Assert.True(TypingProposalOutcome.NeverReplace.ShouldAddToAllowlist());
    }

    [Fact]
    public void Dismiss_and_timeout_offer_recovery()
    {
        Assert.True(TypingProposalOutcome.Dismissed.ShouldOfferRecovery());
        Assert.True(TypingProposalOutcome.TimedOut.ShouldOfferRecovery());
        Assert.False(TypingProposalOutcome.Accepted.ShouldOfferRecovery());
        Assert.False(TypingProposalOutcome.NeverReplace.ShouldOfferRecovery());
    }

    [Fact]
    public void Suggests_when_candidate_is_below_threshold_but_inside_window() =>
        Assert.True(AutoFixProposalPolicy.ShouldSuggest(0.30, 0.56, 0.30, 0.05));

    [Fact]
    public void Does_not_suggest_when_candidate_already_meets_auto_fix_threshold() =>
        Assert.False(AutoFixProposalPolicy.ShouldSuggest(0.20, 0.55, 0.30, 0.12));

    [Fact]
    public void Does_not_suggest_when_candidate_is_too_far_from_threshold() =>
        Assert.False(AutoFixProposalPolicy.ShouldSuggest(0.30, 0.40, 0.30, 0.08));

    [Fact]
    public void Does_not_suggest_when_candidate_is_not_better_than_original() =>
        Assert.False(AutoFixProposalPolicy.ShouldSuggest(0.50, 0.49, 0.30, 0.12));

    internal static AutoFixProposal MakeProposal(
        AutoFixProposalKind kind,
        string original = "важлво",
        string candidate = "важливо",
        double scoreOriginal = 0,
        double threshold = 0.35) =>
        new(
            Original: original,
            Candidate: candidate,
            Boundary: " ",
            FromLayoutId: "uk",
            TargetLayoutId: kind == AutoFixProposalKind.Spelling ? "uk" : "en",
            ScoreOriginal: scoreOriginal,
            ScoreCandidate: 1,
            Threshold: threshold,
            CurrentLang: "uk",
            TargetLang: kind == AutoFixProposalKind.Spelling ? "uk" : "en",
            BundleId: "notepad.exe",
            CreatedAt: 100,
            ReplacementAnchor: new TextReplacementAnchor(
                new FieldSignature(10, "notepad.exe", 0x1234, 50004, string.Empty),
                "важлво",
                1,
                AllowsKeyboardFallback: false),
            Kind: kind);
}
