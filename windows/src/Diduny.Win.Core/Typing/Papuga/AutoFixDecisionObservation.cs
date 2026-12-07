using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixDecisionSignalKind (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift).
// Display names stay with the UI (resw).
public enum AutoFixDecisionSignalKind
{
    Replacement,
    Proposal,
    NearThreshold,
    SpellingSuggestion,
    LayoutIncident,
    MutationFailure,
}

// Port of: AutoFixDecisionCandidateOrigin (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift)
public enum AutoFixDecisionCandidateOrigin
{
    KeyboardLayout,
    Spelling,
    CustomRule,
}

// Port of: AutoFixDecisionMarginBand (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift)
public enum AutoFixDecisionMarginBand
{
    Unavailable,
    FarNegative,
    NonPositive,
    BelowWindow,
    NearThreshold,
    MetThreshold,
}

// Port of: AutoFixDecisionObservation.Outcome
public enum AutoFixDecisionOutcome
{
    Replaced,
    Proposed,
    RuleApplied,
    Skipped,
}

// Port of: AutoFixDecisionObservation.Scope
public enum AutoFixDecisionScope
{
    Word,
    Phrase,
    CustomRule,
}

// Port of: AutoFixDecisionObservation.ProposalContext
public sealed record AutoFixProposalContext(string Kind, string SourceCore, string LeadingPunctuation, string TrailingPunctuation);

// Port of: AutoFixScoredCandidate (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift)
public sealed record AutoFixScoredCandidate
{
    public AutoFixScoredCandidate(string text, string targetLayoutId, string language, double score)
    {
        Text = AutoFixDecisionObservation.Truncated(text);
        TargetLayoutId = targetLayoutId;
        Language = language;
        Score = score;
    }

    public string Text { get; }

    public string TargetLayoutId { get; }

    public string Language { get; }

    public double Score { get; }

    public string Id => $"{TargetLayoutId}:{Text}";
}

// Port of: AutoFixDecisionObservation (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift)
/// <summary>
/// One judged word or phrase, a line of <c>auto-fix-decisions.jsonl</c>. Source and candidates are cut to 80 characters.
/// JSON: the Mac Codable keys (sourceLayoutID, targetLayoutID, bundleID, ...), ISO-8601 dates, nil fields left out.
/// Windows: <see cref="BundleId"/> holds the process image name.
/// </summary>
public sealed record AutoFixDecisionObservation
{
    public const int MaxStoredCharacterCount = 80;

    private static readonly HashSet<string> MutationFailureReasons =
    [
        AutoFixSkipReason.TargetChanged.RawValue(),
        AutoFixSkipReason.TargetUnverifiable.RawValue(),
        AutoFixSkipReason.ReplacementNotCommitted.RawValue(),
    ];

    private readonly string source = string.Empty;
    private readonly string? selectedCandidate;
    private readonly double? confidence;

    public Guid Id { get; init; } = Guid.NewGuid();

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public required string Source { get => source; init => source = Truncated(value); }

    public string? SelectedCandidate { get => selectedCandidate; init => selectedCandidate = value is null ? null : Truncated(value); }

    public IReadOnlyList<AutoFixScoredCandidate> Candidates { get; init; } = [];

    public double? OriginalScore { get; init; }

    public double? RawCandidateScore { get; init; }

    public double? EffectiveCandidateScore { get; init; }

    public double? Confidence { get => confidence; init => confidence = value is { } c ? Math.Min(1, Math.Max(0, c)) : null; }

    public required double Threshold { get; init; }

    public required double ProposalWindow { get; init; }

    public required double CandidateSeparation { get; init; }

    public required int MinimumWordLength { get; init; }

    /// <summary>Swift <c>LanguageScorerAlgorithm</c> raw value; always "appleNL" on Windows.</summary>
    public string Algorithm { get; init; } = TypingSettings.AppleNlAlgorithm;

    public required AutoFixDecisionOutcome Outcome { get; init; }

    public string? Reason { get; init; }

    public required AutoFixDecisionScope Scope { get; init; }

    public string? SourceLayoutId { get; init; }

    public string? TargetLayoutId { get; init; }

    public string? SourceLanguage { get; init; }

    public string? TargetLanguage { get; init; }

    public string? BundleId { get; init; }

    public AutoFixDecisionSignalKind? SignalKind { get; init; }

    public AutoFixDecisionCandidateOrigin? CandidateOrigin { get; init; }

    /// <summary>Captured incident tokens contribute only to anonymous tuning aggregates. Null on old records.</summary>
    public bool? AggregateOnly { get; init; } = false;

    /// <summary>Null on older records. The observation id is the proposal id in resolution events.</summary>
    public AutoFixProposalContext? ProposalContext { get; init; }

    public double? Margin => OriginalScore is { } original && EffectiveCandidateScore is { } effective ? effective - original : null;

    public double? ResolvedConfidence
    {
        get
        {
            if (Confidence is { } value)
            {
                return value;
            }

            if (Outcome == AutoFixDecisionOutcome.RuleApplied || Scope == AutoFixDecisionScope.CustomRule || CandidateOrigin == AutoFixDecisionCandidateOrigin.CustomRule)
            {
                return 1;
            }

            if (CandidateOrigin != AutoFixDecisionCandidateOrigin.Spelling || SelectedCandidate is not { } selected)
            {
                return null;
            }

            var distance = AutoFixDecision.SpellingEditDistance(Source.ToLowerInvariant(), selected.ToLowerInvariant());
            return AutoFixDecision.SpellingConfidence(Source, selected, distance);
        }
    }

    public double? ThresholdGap => Margin is { } margin ? margin - Threshold : null;

    public bool ClearedReplacementThreshold => ThresholdGap is { } gap && gap >= 0;

    public bool IsInsideProposalWindow =>
        Margin is { } margin && margin > 0 && margin < Threshold && Threshold - margin <= ProposalWindow;

    public AutoFixDecisionSignalKind? ResolvedSignalKind
    {
        get
        {
            if (SignalKind is { } kind)
            {
                return kind;
            }

            switch (Outcome)
            {
                case AutoFixDecisionOutcome.Replaced:
                case AutoFixDecisionOutcome.RuleApplied:
                    return AutoFixDecisionSignalKind.Replacement;
                case AutoFixDecisionOutcome.Proposed:
                    return CandidateOrigin == AutoFixDecisionCandidateOrigin.Spelling ? AutoFixDecisionSignalKind.SpellingSuggestion : AutoFixDecisionSignalKind.Proposal;
            }

            if (MutationFailureReasons.Contains(Reason ?? string.Empty))
            {
                return AutoFixDecisionSignalKind.MutationFailure;
            }

            // A valid word in the active source language is a completed safety check, not a tuning signal.
            if (Reason == AutoFixSkipReason.OriginalIsRealWord.RawValue())
            {
                return null;
            }

            return IsInsideProposalWindow ? AutoFixDecisionSignalKind.NearThreshold : null;
        }
    }

    public bool IsReviewableSignal => AggregateOnly != true && ResolvedSignalKind is not null;

    /// <summary>Only a proposed or completed mutation with a concrete, different replacement candidate.</summary>
    public bool IsDisplayableHistorySignal =>
        IsReviewableSignal
        && Outcome != AutoFixDecisionOutcome.Skipped
        && SelectedCandidate is { Length: > 0 } selected
        && !Graphemes.EqualsIgnoringCase(selected, Source);

    public AutoFixDecisionMarginBand AggregateMarginBand
    {
        get
        {
            if (Margin is not { } margin)
            {
                return AutoFixDecisionMarginBand.Unavailable;
            }

            if (margin <= -0.5)
            {
                return AutoFixDecisionMarginBand.FarNegative;
            }

            if (margin <= 0)
            {
                return AutoFixDecisionMarginBand.NonPositive;
            }

            if (margin >= Threshold)
            {
                return AutoFixDecisionMarginBand.MetThreshold;
            }

            return IsInsideProposalWindow ? AutoFixDecisionMarginBand.NearThreshold : AutoFixDecisionMarginBand.BelowWindow;
        }
    }

    /// <summary>At most 80 graphemes: 79 and an ellipsis.</summary>
    public static string Truncated(string text) =>
        Graphemes.Count(text) <= MaxStoredCharacterCount ? text : Graphemes.Prefix(text, MaxStoredCharacterCount - 1) + "…";

    public JsonObject ToJson()
    {
        var json = new JsonObject();
        if (ProposalContext is { } context)
        {
            json["proposalContext"] = new JsonObject
            {
                ["kind"] = context.Kind,
                ["sourceCore"] = context.SourceCore,
                ["leadingPunctuation"] = context.LeadingPunctuation,
                ["trailingPunctuation"] = context.TrailingPunctuation,
            };
        }

        json["id"] = Id.ToString().ToUpperInvariant();
        json["timestamp"] = PapugaJson.FormatDate(Timestamp);
        json["source"] = Source;
        PapugaJson.AddIfPresent(json, "selectedCandidate", SelectedCandidate);
        json["candidates"] = new JsonArray([.. Candidates.Select(c => (JsonNode)new JsonObject
        {
            ["text"] = c.Text,
            ["targetLayoutID"] = c.TargetLayoutId,
            ["language"] = c.Language,
            ["score"] = c.Score,
        })]);
        PapugaJson.AddIfPresent(json, "originalScore", OriginalScore);
        PapugaJson.AddIfPresent(json, "rawCandidateScore", RawCandidateScore);
        PapugaJson.AddIfPresent(json, "effectiveCandidateScore", EffectiveCandidateScore);
        PapugaJson.AddIfPresent(json, "confidence", Confidence);
        json["threshold"] = Threshold;
        json["proposalWindow"] = ProposalWindow;
        json["candidateSeparation"] = CandidateSeparation;
        json["minimumWordLength"] = MinimumWordLength;
        json["algorithm"] = Algorithm;
        json["outcome"] = SwiftRawValue.Of(Outcome);
        PapugaJson.AddIfPresent(json, "reason", Reason);
        json["scope"] = SwiftRawValue.Of(Scope);
        PapugaJson.AddIfPresent(json, "sourceLayoutID", SourceLayoutId);
        PapugaJson.AddIfPresent(json, "targetLayoutID", TargetLayoutId);
        PapugaJson.AddIfPresent(json, "sourceLanguage", SourceLanguage);
        PapugaJson.AddIfPresent(json, "targetLanguage", TargetLanguage);
        PapugaJson.AddIfPresent(json, "bundleID", BundleId);
        PapugaJson.AddIfPresent(json, "signalKind", SignalKind is { } kind ? SwiftRawValue.Of(kind) : null);
        PapugaJson.AddIfPresent(json, "candidateOrigin", CandidateOrigin is { } origin ? SwiftRawValue.Of(origin) : null);
        PapugaJson.AddIfPresent(json, "aggregateOnly", AggregateOnly);
        return json;
    }

    /// <summary>Null when a required key is missing or invalid (the Mac skips such a line).</summary>
    public static AutoFixDecisionObservation? FromJson(JsonNode? node)
    {
        try
        {
            if (node is not JsonObject json
                || PapugaJson.ParseDate(json["timestamp"]?.GetValue<string>()) is not { } timestamp
                || SwiftRawValue.Parse<AutoFixDecisionOutcome>(json["outcome"]?.GetValue<string>()) is not { } outcome
                || SwiftRawValue.Parse<AutoFixDecisionScope>(json["scope"]?.GetValue<string>()) is not { } scope
                || !Guid.TryParse(json["id"]?.GetValue<string>(), out var id))
            {
                return null;
            }

            AutoFixProposalContext? context = null;
            if (json["proposalContext"] is JsonObject c)
            {
                context = new AutoFixProposalContext(
                    c["kind"]!.GetValue<string>(),
                    c["sourceCore"]!.GetValue<string>(),
                    c["leadingPunctuation"]!.GetValue<string>(),
                    c["trailingPunctuation"]!.GetValue<string>());
            }

            var signalRaw = json["signalKind"]?.GetValue<string>();
            var originRaw = json["candidateOrigin"]?.GetValue<string>();
            var signal = SwiftRawValue.Parse<AutoFixDecisionSignalKind>(signalRaw);
            var origin = SwiftRawValue.Parse<AutoFixDecisionCandidateOrigin>(originRaw);
            if ((signalRaw is not null && signal is null) || (originRaw is not null && origin is null))
            {
                return null;
            }

            return new AutoFixDecisionObservation
            {
                Id = id,
                Timestamp = timestamp,
                Source = json["source"]!.GetValue<string>(),
                SelectedCandidate = json["selectedCandidate"]?.GetValue<string>(),
                Candidates = [.. ((JsonArray)json["candidates"]!).Select(n => new AutoFixScoredCandidate(
                    n!["text"]!.GetValue<string>(),
                    n["targetLayoutID"]!.GetValue<string>(),
                    n["language"]!.GetValue<string>(),
                    n["score"]!.GetValue<double>()))],
                OriginalScore = json["originalScore"]?.GetValue<double>(),
                RawCandidateScore = json["rawCandidateScore"]?.GetValue<double>(),
                EffectiveCandidateScore = json["effectiveCandidateScore"]?.GetValue<double>(),
                Confidence = json["confidence"]?.GetValue<double>(),
                Threshold = json["threshold"]!.GetValue<double>(),
                ProposalWindow = json["proposalWindow"]!.GetValue<double>(),
                CandidateSeparation = json["candidateSeparation"]!.GetValue<double>(),
                MinimumWordLength = json["minimumWordLength"]!.GetValue<int>(),
                Algorithm = json["algorithm"]!.GetValue<string>(),
                Outcome = outcome,
                Reason = json["reason"]?.GetValue<string>(),
                Scope = scope,
                SourceLayoutId = json["sourceLayoutID"]?.GetValue<string>(),
                TargetLayoutId = json["targetLayoutID"]?.GetValue<string>(),
                SourceLanguage = json["sourceLanguage"]?.GetValue<string>(),
                TargetLanguage = json["targetLanguage"]?.GetValue<string>(),
                BundleId = json["bundleID"]?.GetValue<string>(),
                SignalKind = signal,
                CandidateOrigin = origin,
                AggregateOnly = json["aggregateOnly"]?.GetValue<bool>(),
                ProposalContext = context,
            };
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or NullReferenceException
            or InvalidCastException or JsonException)
        {
            return null;
        }
    }

    public bool Equals(AutoFixDecisionObservation? other) =>
        other is not null && ToJson().ToJsonString() == other.ToJson().ToJsonString();

    public override int GetHashCode() => Id.GetHashCode();
}

// Port of: AutoFixDecisionAggregate (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift)
/// <summary>Per-day counts with no text (<c>auto-fix-decision-aggregates.json</c>).</summary>
public sealed record AutoFixDecisionAggregate(
    DateTimeOffset Day,
    string? Reason,
    AutoFixDecisionScope Scope,
    AutoFixDecisionOutcome Outcome,
    AutoFixDecisionMarginBand MarginBand)
{
    public int Count { get; set; } = 1;

    /// <summary>Same parts as the Mac id: day seconds since 1970, reason or "none", scope, outcome, margin band.</summary>
    public string Id => string.Join(
        "|",
        (Day.ToUnixTimeMilliseconds() / 1000.0).ToString("0.0###", CultureInfo.InvariantCulture),
        Reason ?? "none",
        SwiftRawValue.Of(Scope),
        SwiftRawValue.Of(Outcome),
        SwiftRawValue.Of(MarginBand));

    /// <summary>Mac <c>init(observation:calendar:)</c>: the day is the start of the observation's local day.</summary>
    public static AutoFixDecisionAggregate From(AutoFixDecisionObservation observation, TimeZoneInfo? timeZone = null)
    {
        var zone = timeZone ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(observation.Timestamp, zone);
        var start = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var day = new DateTimeOffset(start, zone.GetUtcOffset(start));
        return new AutoFixDecisionAggregate(day, observation.Reason, observation.Scope, observation.Outcome, observation.AggregateMarginBand);
    }

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["day"] = PapugaJson.FormatDate(Day) };
        PapugaJson.AddIfPresent(json, "reason", Reason);
        json["scope"] = SwiftRawValue.Of(Scope);
        json["outcome"] = SwiftRawValue.Of(Outcome);
        json["marginBand"] = SwiftRawValue.Of(MarginBand);
        json["count"] = Count;
        return json;
    }

    public static AutoFixDecisionAggregate? FromJson(JsonNode? node)
    {
        try
        {
            if (node is not JsonObject json
                || PapugaJson.ParseDate(json["day"]?.GetValue<string>()) is not { } day
                || SwiftRawValue.Parse<AutoFixDecisionScope>(json["scope"]?.GetValue<string>()) is not { } scope
                || SwiftRawValue.Parse<AutoFixDecisionOutcome>(json["outcome"]?.GetValue<string>()) is not { } outcome
                || SwiftRawValue.Parse<AutoFixDecisionMarginBand>(json["marginBand"]?.GetValue<string>()) is not { } band)
            {
                return null;
            }

            return new AutoFixDecisionAggregate(day, json["reason"]?.GetValue<string>(), scope, outcome, band)
            {
                Count = json["count"]!.GetValue<int>(),
            };
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }
}

// Port of: AutoFixDecisionSummary (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecisionObservation.swift)
public sealed record AutoFixDecisionSummary
{
    public AutoFixDecisionSummary(IReadOnlyCollection<AutoFixDecisionObservation> entries)
    {
        Total = entries.Count;
        var margins = entries.Select(e => e.Margin).OfType<double>().ToList();
        var belowThresholdGaps = entries.Select(e => e.ThresholdGap).OfType<double>().Where(g => g < 0).ToList();
        Calculated = margins.Count;
        Replaced = entries.Count(e => e.Outcome is AutoFixDecisionOutcome.Replaced or AutoFixDecisionOutcome.RuleApplied);
        Proposed = entries.Count(e => e.Outcome == AutoFixDecisionOutcome.Proposed);
        Skipped = entries.Count(e => e.Outcome == AutoFixDecisionOutcome.Skipped);
        BelowThreshold = belowThresholdGaps.Count;
        AverageBelowThresholdGap = belowThresholdGaps.Count == 0 ? null : belowThresholdGaps.Sum() / belowThresholdGaps.Count;
    }

    public int Total { get; }

    public int Calculated { get; }

    public int Replaced { get; }

    public int Proposed { get; }

    public int Skipped { get; }

    public int BelowThreshold { get; }

    public double? AverageBelowThresholdGap { get; }
}

/// <summary>Foundation JSON conventions of the Papuga stores: <c>.iso8601</c> dates (seconds, "Z"), nil keys left out.</summary>
public static class PapugaJson
{
    public static string FormatDate(DateTimeOffset date) =>
        date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static DateTimeOffset? ParseDate(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;

    public static void AddIfPresent(JsonObject json, string key, string? value)
    {
        if (value is not null)
        {
            json[key] = value;
        }
    }

    public static void AddIfPresent(JsonObject json, string key, double? value)
    {
        if (value is { } number)
        {
            json[key] = number;
        }
    }

    public static void AddIfPresent(JsonObject json, string key, bool? value)
    {
        if (value is { } flag)
        {
            json[key] = flag;
        }
    }
}
