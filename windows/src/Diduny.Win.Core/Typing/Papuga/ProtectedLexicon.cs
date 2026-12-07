using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: ProtectedLexiconCategory (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public enum ProtectedLexiconCategory
{
    Brand,
    Product,
    Domain,
    Acronym,
    Command,
    Person,
    Organization,
    LocalTerm,
}

// Port of: ProtectedLexiconMatchMode (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public enum ProtectedLexiconMatchMode
{
    Exact,
    CaseInsensitive,
    DomainLabel,
    AcronymCaseSensitive,
}

// Port of: ProtectedLexiconAction (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public enum ProtectedLexiconAction
{
    ProtectSource,
    BoostCandidate,
    PreserveCasing,
    DidunyVocabularyHint,
    DidunyPostprocess,
    GrammarPredictionHint,
    SpellingPredictionHint,
}

// Port of: ProtectedLexiconEntry (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public sealed record ProtectedLexiconEntry(
    string Id,
    string Canonical,
    IReadOnlyList<string> Aliases,
    ProtectedLexiconCategory Category,
    IReadOnlyList<ProtectedLexiconMatchMode> MatchModes,
    IReadOnlyList<ProtectedLexiconAction> Actions,
    IReadOnlyList<string> Languages,
    string Source,
    double Confidence,
    int Version)
{
    public bool Equals(ProtectedLexiconEntry? other) =>
        other is not null
        && Id == other.Id
        && Canonical == other.Canonical
        && Aliases.SequenceEqual(other.Aliases)
        && Category == other.Category
        && MatchModes.SequenceEqual(other.MatchModes)
        && Actions.SequenceEqual(other.Actions)
        && Languages.SequenceEqual(other.Languages)
        && Source == other.Source
        && Confidence.Equals(other.Confidence)
        && Version == other.Version;

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
}

// Port of: ProtectedLexiconPack (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public sealed record ProtectedLexiconPack(
    int SchemaVersion,
    string PackId,
    string Version,
    IReadOnlyDictionary<string, string> SourceRevisions,
    IReadOnlyList<ProtectedLexiconEntry> Entries)
{
    /// <summary>Decodes the Mac Codable JSON (keys schemaVersion, packID, version, sourceRevisions, entries). Null when
    /// any part is missing or invalid (Mac: <c>try? JSONDecoder().decode</c>).</summary>
    public static ProtectedLexiconPack? Decode(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root)
            {
                return null;
            }

            var revisions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in (JsonObject)root["sourceRevisions"]!)
            {
                revisions[key] = value!.GetValue<string>();
            }

            var entries = new List<ProtectedLexiconEntry>();
            foreach (var node in (JsonArray)root["entries"]!)
            {
                var item = (JsonObject)node!;
                entries.Add(new ProtectedLexiconEntry(
                    Id: item["id"]!.GetValue<string>(),
                    Canonical: item["canonical"]!.GetValue<string>(),
                    Aliases: Strings(item["aliases"]),
                    Category: Parse<ProtectedLexiconCategory>(item["category"]!.GetValue<string>()),
                    MatchModes: [.. Strings(item["matchModes"]).Select(Parse<ProtectedLexiconMatchMode>)],
                    Actions: [.. Strings(item["actions"]).Select(Parse<ProtectedLexiconAction>)],
                    Languages: Strings(item["languages"]),
                    Source: item["source"]!.GetValue<string>(),
                    Confidence: item["confidence"]!.GetValue<double>(),
                    Version: item["version"]!.GetValue<int>()));
            }

            return new ProtectedLexiconPack(
                root["schemaVersion"]!.GetValue<int>(),
                root["packID"]!.GetValue<string>(),
                root["version"]!.GetValue<string>(),
                revisions,
                entries);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or InvalidCastException
            or NullReferenceException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static string[] Strings(JsonNode? node) => [.. ((JsonArray)node!).Select(n => n!.GetValue<string>())];

    private static T Parse<T>(string raw)
        where T : struct, Enum => SwiftRawValue.Parse<T>(raw) ?? throw new FormatException("Unknown lexicon value");
}

// Port of: ProtectedLexiconMatch (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public sealed record ProtectedLexiconMatch(ProtectedLexiconEntry Entry, string Token, string MatchedValue, ProtectedLexiconMatchMode Mode)
{
    public bool ProtectsSource => Entry.Actions.Contains(ProtectedLexiconAction.ProtectSource);

    public bool BoostsCandidate => Entry.Actions.Contains(ProtectedLexiconAction.BoostCandidate);

    public bool PreservesCasing => Entry.Actions.Contains(ProtectedLexiconAction.PreserveCasing);

    public bool SupportsGrammarPrediction => Entry.Actions.Contains(ProtectedLexiconAction.GrammarPredictionHint);

    public bool SupportsSpellingPrediction => Entry.Actions.Contains(ProtectedLexiconAction.SpellingPredictionHint);
}

// Port of: ProtectedLexiconMatcher (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public sealed class ProtectedLexiconMatcher
{
    private static readonly char[] TokenEdgePunctuation =
        [' ', '\t', '\n', '\r', '.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '<', '>', '"', '\'', '`', '“', '”', '‘', '’'];

    private static readonly HashSet<string> KnownTlds =
        ["ai", "app", "biz", "co", "com", "dev", "de", "edu", "fr", "io", "me", "net", "org", "ua", "uk", "us"];

    private readonly IReadOnlyList<ProtectedLexiconEntry> entries;
    private readonly Dictionary<string, ProtectedLexiconEntry> exactIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProtectedLexiconEntry> foldedIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProtectedLexiconEntry> domainLabelIndex = new(StringComparer.Ordinal);

    public ProtectedLexiconMatcher(IReadOnlyList<ProtectedLexiconEntry> entries)
    {
        this.entries = entries;
        foreach (var entry in entries)
        {
            foreach (var value in entry.Aliases.Prepend(entry.Canonical))
            {
                var normalized = NormalizedToken(value);
                if (normalized.Length == 0)
                {
                    continue;
                }

                if (entry.MatchModes.Contains(ProtectedLexiconMatchMode.Exact) || entry.MatchModes.Contains(ProtectedLexiconMatchMode.AcronymCaseSensitive))
                {
                    exactIndex[normalized] = entry;
                }

                if (entry.MatchModes.Contains(ProtectedLexiconMatchMode.CaseInsensitive))
                {
                    foldedIndex[normalized.ToLowerInvariant()] = entry;
                }

                if (entry.MatchModes.Contains(ProtectedLexiconMatchMode.DomainLabel))
                {
                    if (DomainLabel(normalized) is { } label)
                    {
                        domainLabelIndex[label.ToLowerInvariant()] = entry;
                    }

                    domainLabelIndex[normalized.ToLowerInvariant()] = entry;
                }
            }
        }
    }

    public static ProtectedLexiconMatcher Empty { get; } = new([]);

    public IReadOnlyList<ProtectedLexiconEntry> AllEntries => entries;

    public ProtectedLexiconMatch? Match(string token)
    {
        var normalized = NormalizedToken(token);
        if (normalized.Length == 0)
        {
            return null;
        }

        if (exactIndex.TryGetValue(normalized, out var exact))
        {
            return new ProtectedLexiconMatch(
                exact,
                token,
                normalized,
                exact.MatchModes.Contains(ProtectedLexiconMatchMode.AcronymCaseSensitive) ? ProtectedLexiconMatchMode.AcronymCaseSensitive : ProtectedLexiconMatchMode.Exact);
        }

        var folded = normalized.ToLowerInvariant();
        if (foldedIndex.TryGetValue(folded, out var foldedEntry))
        {
            return new ProtectedLexiconMatch(foldedEntry, token, folded, ProtectedLexiconMatchMode.CaseInsensitive);
        }

        if (DomainLabel(normalized)?.ToLowerInvariant() is { } label
            && (domainLabelIndex.TryGetValue(label, out var domain) || domainLabelIndex.TryGetValue(folded, out domain)))
        {
            return new ProtectedLexiconMatch(domain, token, label, ProtectedLexiconMatchMode.DomainLabel);
        }

        return null;
    }

    public bool IsProtectedSource(string token) => Match(token)?.ProtectsSource == true;

    public bool IsBoostedCandidate(string token) => Match(token)?.BoostsCandidate == true;

    public IReadOnlyList<string> VocabularyHints(
        IReadOnlySet<string> languages,
        int limit,
        ProtectedLexiconAction action = ProtectedLexiconAction.DidunyVocabularyHint) =>
        [.. entries
            .Where(e => e.Actions.Contains(action))
            .Where(e => languages.Count == 0 || e.Languages.Any(languages.Contains))
            .OrderByDescending(e => e.Confidence)
            .ThenBy(e => e.Canonical, StringComparer.InvariantCultureIgnoreCase)
            .Take(limit)
            .Select(e => e.Canonical)];

    public static string NormalizedToken(string token) => token.Trim().Trim(TokenEdgePunctuation);

    public static bool IsUrlLike(string token)
    {
        var normalized = NormalizedToken(token).ToLowerInvariant();
        return normalized.Contains("://", StringComparison.Ordinal)
            || normalized.StartsWith("www.", StringComparison.Ordinal)
            || normalized.StartsWith("http:", StringComparison.Ordinal)
            || normalized.StartsWith("https:", StringComparison.Ordinal);
    }

    public static bool IsEmailLike(string token)
    {
        var normalized = NormalizedToken(token);
        if (!normalized.Contains('@', StringComparison.Ordinal) || normalized.StartsWith('@') || normalized.EndsWith('@'))
        {
            return false;
        }

        return normalized.Split('@', StringSplitOptions.RemoveEmptyEntries).Length == 2;
    }

    public static bool IsDomainLike(string token) => DomainLabel(NormalizedToken(token)) is not null;

    public static string? DomainLabel(string token)
    {
        var normalized = token.ToLowerInvariant();
        if (!normalized.Contains('.', StringComparison.Ordinal)
            || normalized.Contains("..", StringComparison.Ordinal)
            || normalized.Contains('@', StringComparison.Ordinal)
            || normalized.Contains("://", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !KnownTlds.Contains(parts[^1]))
        {
            return null;
        }

        var label = parts[^2];
        return label.Length == 0 ? null : label;
    }
}

// Port of: ProtectedLexiconStore (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift)
public static class ProtectedLexiconStore
{
    private const string BundledResourceName = "Diduny.papuga.ProtectedLexicon.protected-lexicon-core.json";

    private static readonly Lazy<ProtectedLexiconMatcher> SharedMatcher = new(() => new ProtectedLexiconMatcher(LoadEntries()));

    /// <summary>Directory of cached lexicon packs. Null (default) = none. Set before the first use of <see cref="Shared"/>.</summary>
    public static string? CachedPacksDirectory { get; set; }

    public static ProtectedLexiconMatcher Shared => SharedMatcher.Value;

    public static ProtectedLexiconMatcher MakeForTesting(IReadOnlyList<ProtectedLexiconEntry> entries) => new(entries);

    private static List<ProtectedLexiconEntry> LoadEntries()
    {
        var bundledEntries = LoadBundledPack()?.Entries ?? BuiltInProtectedLexicon.Entries;
        var cachedEntries = LoadCachedPacks().SelectMany(p => p.Entries).ToList();
        if (cachedEntries.Count == 0)
        {
            return [.. bundledEntries];
        }

        return MergeEntries(bundledEntries.Concat(cachedEntries));
    }

    private static List<ProtectedLexiconEntry> MergeEntries(IEnumerable<ProtectedLexiconEntry> entries)
    {
        var index = new Dictionary<string, ProtectedLexiconEntry>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var entry in entries)
        {
            if (!index.ContainsKey(entry.Id))
            {
                order.Add(entry.Id);
            }

            index[entry.Id] = entry;
        }

        return [.. order.Select(id => index[id])];
    }

    private static ProtectedLexiconPack? LoadBundledPack()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BundledResourceName);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return ProtectedLexiconPack.Decode(reader.ReadToEnd());
    }

    private static IEnumerable<ProtectedLexiconPack> LoadCachedPacks()
    {
        if (CachedPacksDirectory is not { } directory || !Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            return [.. Directory.GetFiles(directory, "*.json")
                .Select(path =>
                {
                    try
                    {
                        return ProtectedLexiconPack.Decode(File.ReadAllText(path));
                    }
                    catch (IOException)
                    {
                        return null;
                    }
                })
                .OfType<ProtectedLexiconPack>()];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

// Port of: BuiltInProtectedLexicon (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift). The fallback
// when the bundled pack cannot be read.
public static class BuiltInProtectedLexicon
{
    public static IReadOnlyList<ProtectedLexiconEntry> Entries { get; } =
    [
        Entry("brand.payoneer", "Payoneer", ["payoneer", "payoneer.com"], ProtectedLexiconCategory.Brand, 0.98),
        Entry("brand.github", "GitHub", ["github", "github.com"], ProtectedLexiconCategory.Product, 0.98),
        Entry("brand.openai", "OpenAI", ["openai", "open ai", "openai.com"], ProtectedLexiconCategory.Organization, 0.98),
        Entry("product.chatgpt", "ChatGPT", ["chatgpt", "chat gpt"], ProtectedLexiconCategory.Product, 0.97),
        Entry("product.ios", "iOS", ["ios"], ProtectedLexiconCategory.Product, 0.97),
        Entry("product.macos", "macOS", ["macos"], ProtectedLexiconCategory.Product, 0.97),
        Entry("product.watchos", "watchOS", ["watchos"], ProtectedLexiconCategory.Product, 0.95),
        Entry("product.tvos", "tvOS", ["tvos"], ProtectedLexiconCategory.Product, 0.95),
        Entry("product.swiftui", "SwiftUI", ["swiftui", "swift ui"], ProtectedLexiconCategory.Product, 0.97),
        Entry("product.appkit", "AppKit", ["appkit", "app kit"], ProtectedLexiconCategory.Product, 0.96),
        Entry("product.uikit", "UIKit", ["uikit", "ui kit"], ProtectedLexiconCategory.Product, 0.96),
        Entry("product.xcode", "Xcode", ["xcode"], ProtectedLexiconCategory.Product, 0.96),
        Entry("product.vscode", "VS Code", ["vscode", "vs code", "visual studio code"], ProtectedLexiconCategory.Product, 0.95),
        Entry("product.typescript", "TypeScript", ["typescript", "ts"], ProtectedLexiconCategory.Product, 0.95),
        Entry("product.javascript", "JavaScript", ["javascript", "js"], ProtectedLexiconCategory.Product, 0.95),
        Entry("product.nodejs", "Node.js", ["node.js", "nodejs", "node"], ProtectedLexiconCategory.Product, 0.94),
        Entry("product.react", "React", ["react", "react.js", "reactjs"], ProtectedLexiconCategory.Product, 0.93),
        Entry("product.nextjs", "Next.js", ["next.js", "nextjs"], ProtectedLexiconCategory.Product, 0.93),
        Entry("brand.wayforpay", "WayForPay", ["wayforpay", "way for pay", "wayforpay.com"], ProtectedLexiconCategory.Brand, 0.95),
        Entry("brand.monobank", "Monobank", ["monobank", "mono", "monobank.ua"], ProtectedLexiconCategory.Brand, 0.95),
        Entry("brand.liqpay", "LiqPay", ["liqpay", "liq pay", "liqpay.ua"], ProtectedLexiconCategory.Brand, 0.94),
        Entry("brand.figma", "Figma", ["figma", "figma.com"], ProtectedLexiconCategory.Product, 0.95),
        Entry("brand.cursor", "Cursor", ["cursor", "cursor.com"], ProtectedLexiconCategory.Product, 0.92),
        Acronym("acronym.api", "API"),
        Acronym("acronym.rest", "REST"),
        Acronym("acronym.json", "JSON"),
        Acronym("acronym.yaml", "YAML"),
        Acronym("acronym.http", "HTTP"),
        Acronym("acronym.https", "HTTPS"),
        Acronym("acronym.oauth", "OAuth"),
        Acronym("acronym.jwt", "JWT"),
        Acronym("acronym.qa", "QA"),
        Acronym("acronym.ci", "CI"),
        Acronym("acronym.cd", "CD"),
        Acronym("acronym.cli", "CLI"),
        Acronym("acronym.ui", "UI"),
        Acronym("acronym.ux", "UX"),
    ];

    private static ProtectedLexiconEntry Entry(string id, string canonical, string[] aliases, ProtectedLexiconCategory category, double confidence) =>
        new(
            id,
            canonical,
            aliases,
            category,
            [ProtectedLexiconMatchMode.Exact, ProtectedLexiconMatchMode.CaseInsensitive, ProtectedLexiconMatchMode.DomainLabel],
            [
                ProtectedLexiconAction.ProtectSource,
                ProtectedLexiconAction.BoostCandidate,
                ProtectedLexiconAction.PreserveCasing,
                ProtectedLexiconAction.DidunyVocabularyHint,
                ProtectedLexiconAction.DidunyPostprocess,
                ProtectedLexiconAction.GrammarPredictionHint,
                ProtectedLexiconAction.SpellingPredictionHint,
            ],
            ["en", "uk"],
            "built_in_seed",
            confidence,
            1);

    private static ProtectedLexiconEntry Acronym(string id, string canonical) =>
        new(
            id,
            canonical,
            [],
            ProtectedLexiconCategory.Acronym,
            [ProtectedLexiconMatchMode.Exact, ProtectedLexiconMatchMode.AcronymCaseSensitive],
            [
                ProtectedLexiconAction.ProtectSource,
                ProtectedLexiconAction.BoostCandidate,
                ProtectedLexiconAction.PreserveCasing,
                ProtectedLexiconAction.GrammarPredictionHint,
                ProtectedLexiconAction.SpellingPredictionHint,
            ],
            ["en", "uk"],
            "built_in_seed",
            0.96,
            1);
}

// Port of: ProtectedLexiconPredictionAdjustment (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexiconPredictionScorer.swift)
public sealed record ProtectedLexiconPredictionAdjustment(
    ProtectedLexiconMatch? OriginalMatch,
    ProtectedLexiconMatch? CandidateMatch,
    double AdjustedCandidateScore,
    double AdjustedThreshold,
    bool ShouldSuppress,
    IReadOnlyList<string> Reasons)
{
    public bool HasCandidateBoost => CandidateMatch?.BoostsCandidate == true;
}

// Port of: ProtectedLexiconPredictionScorer (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexiconPredictionScorer.swift)
public static class ProtectedLexiconPredictionScorer
{
    public const double DefaultCandidateBoost = 0.24;
    public const double DefaultBoostedThreshold = 0.12;

    public static ProtectedLexiconPredictionAdjustment Adjustment(
        string original,
        string candidate,
        double scoreCandidate,
        double threshold,
        ProtectedLexiconMatcher? matcher = null)
    {
        matcher ??= ProtectedLexiconStore.Shared;
        var originalMatch = matcher.Match(original);
        var candidateMatch = matcher.Match(candidate);
        var reasons = new List<string>();

        if (originalMatch?.ProtectsSource == true)
        {
            reasons.Add("protected_source");
        }

        var adjustedScore = scoreCandidate;
        var adjustedThreshold = threshold;

        if (candidateMatch is { BoostsCandidate: true })
        {
            adjustedScore = Math.Min(1.0, adjustedScore + (DefaultCandidateBoost * candidateMatch.Entry.Confidence));
            adjustedThreshold = Math.Min(threshold, DefaultBoostedThreshold);
            reasons.Add("boosted_candidate");
        }

        if (candidateMatch?.PreservesCasing == true)
        {
            reasons.Add("preserve_casing");
        }

        return new ProtectedLexiconPredictionAdjustment(
            originalMatch,
            candidateMatch,
            adjustedScore,
            adjustedThreshold,
            originalMatch?.ProtectsSource == true,
            reasons);
    }

    public static IReadOnlyList<string> GrammarPromptHints(string text, ProtectedLexiconMatcher? matcher = null, int limit = 24)
    {
        matcher ??= ProtectedLexiconStore.Shared;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hints = new List<string>();

        foreach (var token in Tokenize(text))
        {
            if (matcher.Match(token) is not { } match || !(match.SupportsGrammarPrediction || match.SupportsSpellingPrediction))
            {
                continue;
            }

            var canonical = match.Entry.Canonical;
            if (!seen.Add(canonical.ToLowerInvariant()))
            {
                continue;
            }

            hints.Add(canonical);
            if (hints.Count >= limit)
            {
                break;
            }
        }

        return hints;
    }

    private static IEnumerable<string> Tokenize(string text)
    {
        var current = new System.Text.StringBuilder();
        foreach (var element in Graphemes.Of(text))
        {
            if (Graphemes.IsWhitespace(element))
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                continue;
            }

            current.Append(element);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}

// Port of: AutoFixTokenKind (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixMixedLanguagePolicy.swift)
public enum AutoFixTokenKind
{
    Ordinary,
    Acronym,
    ProductTerm,
    Identifier,
    CodeLike,
    VersionLike,
}

// Port of: MixedLanguageDecision (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixMixedLanguagePolicy.swift)
public abstract record MixedLanguageDecision
{
    private MixedLanguageDecision()
    {
    }

    public static MixedLanguageDecision AutoReplace { get; } = new AutoReplaceDecision();

    public static MixedLanguageDecision Propose { get; } = new ProposeDecision();

    public sealed record AutoReplaceDecision : MixedLanguageDecision;

    public sealed record ProposeDecision : MixedLanguageDecision;

    public sealed record SkipAsIntentional(AutoFixTokenKind Kind) : MixedLanguageDecision;
}

// Port of: AutoFixTokenClassifier (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixMixedLanguagePolicy.swift)
public static class AutoFixTokenClassifier
{
    private static readonly HashSet<string> KnownCodeTerms =
        ["git", "npm", "pnpm", "yarn", "node", "swift", "xcodebuild", "localhost", "ssh", "json", "yaml", "http", "https", "api", "rest", "graphql"];

    private static readonly HashSet<string> CodeFileExtensions =
        ["swift", "js", "ts", "tsx", "jsx", "json", "yaml", "yml", "md", "html", "css", "py", "java", "kt", "go", "rs"];

    public static AutoFixTokenKind Classify(string token)
    {
        var trimmed = token.Trim();
        if (trimmed.Length == 0)
        {
            return AutoFixTokenKind.Ordinary;
        }

        if (IsKnownProductTerm(trimmed))
        {
            return AutoFixTokenKind.ProductTerm;
        }

        if (IsAcronym(trimmed))
        {
            return AutoFixTokenKind.Acronym;
        }

        if (IsVersionLike(trimmed))
        {
            return AutoFixTokenKind.VersionLike;
        }

        if (IsIdentifierLike(trimmed))
        {
            return AutoFixTokenKind.Identifier;
        }

        if (IsCodeLike(trimmed))
        {
            return AutoFixTokenKind.CodeLike;
        }

        return AutoFixTokenKind.Ordinary;
    }

    public static bool IsIntentionalMixedLanguageToken(string token) => Classify(token) != AutoFixTokenKind.Ordinary;

    /// <summary>CharacterSet.uppercaseLetters: Lu and Lt.</summary>
    private static bool IsUppercaseScalar(System.Text.Rune rune) =>
        System.Text.Rune.GetUnicodeCategory(rune) is UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter;

    /// <summary>CharacterSet.alphanumerics: letters, marks and numbers.</summary>
    private static bool IsAlphanumericScalar(System.Text.Rune rune) =>
        System.Text.Rune.IsLetterOrDigit(rune)
        || System.Text.Rune.IsNumber(rune)
        || System.Text.Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool IsAcronym(string token)
    {
        var scalars = token.EnumerateRunes().ToList();
        if (scalars.Count is < 2 or > 12)
        {
            return false;
        }

        if (!scalars.All(s => IsUppercaseScalar(s) || s.Value == '&'))
        {
            return false;
        }

        return scalars.Any(IsUppercaseScalar);
    }

    private static bool IsKnownProductTerm(string token)
    {
        if (ProtectedLexiconStore.Shared.Match(token) is not { } match)
        {
            return false;
        }

        return match.ProtectsSource && match.Entry.Category is ProtectedLexiconCategory.Brand
            or ProtectedLexiconCategory.Product
            or ProtectedLexiconCategory.Organization
            or ProtectedLexiconCategory.Domain;
    }

    private static bool IsVersionLike(string token)
    {
        if (!Graphemes.Of(token).Any(Graphemes.IsNumber))
        {
            return false;
        }

        return token.EnumerateRunes().All(r => IsAlphanumericScalar(r) || r.Value is '.' or '-' or '/' or '+' or '_');
    }

    private static bool IsIdentifierLike(string token)
    {
        if (token.Contains('_', StringComparison.Ordinal) || token.Contains('-', StringComparison.Ordinal))
        {
            return token.EnumerateRunes().All(r => IsAlphanumericScalar(r) || r.Value is '_' or '-');
        }

        var chars = Graphemes.Of(token);
        if (chars.Length < 3)
        {
            return false;
        }

        if (!chars.Any(Graphemes.IsLowercase) || !chars.Any(Graphemes.IsUppercase))
        {
            return false;
        }

        // camelCase / PascalCase; all-caps acronyms are handled above.
        return token.EnumerateRunes().All(IsAlphanumericScalar);
    }

    private static bool IsCodeLike(string token)
    {
        var lower = token.ToLowerInvariant();
        if (KnownCodeTerms.Contains(lower))
        {
            return true;
        }

        if (lower.StartsWith('/') || lower.StartsWith("~/", StringComparison.Ordinal) || lower.StartsWith("./", StringComparison.Ordinal) || lower.StartsWith("../", StringComparison.Ordinal))
        {
            return true;
        }

        if (lower.Contains('/', StringComparison.Ordinal) && !lower.Contains("://", StringComparison.Ordinal))
        {
            return true;
        }

        if (lower.Contains('.', StringComparison.Ordinal))
        {
            var parts = lower.Split('.', StringSplitOptions.RemoveEmptyEntries);
            var suffix = parts.Length > 0 ? parts[^1] : string.Empty;
            if (CodeFileExtensions.Contains(suffix))
            {
                return true;
            }
        }

        return false;
    }
}

// Port of: AutoFixMixedLanguagePolicy (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixMixedLanguagePolicy.swift)
public static class AutoFixMixedLanguagePolicy
{
    public static MixedLanguageDecision Decision(
        string original,
        string candidate,
        string currentLanguage,
        string targetLanguage,
        double scoreOriginal,
        double scoreCandidate,
        double threshold,
        bool verifiedLayoutWord = false)
    {
        var kind = AutoFixTokenClassifier.Classify(original);
        var characters = Graphemes.Of(original);
        var isNaturalWordShape = !original.Contains('_', StringComparison.Ordinal) && (
            original.Contains('-', StringComparison.Ordinal)
            || (characters.Length > 0 && Graphemes.IsUppercase(characters[0]) && characters.Skip(1).All(c => !Graphemes.IsUppercase(c))));
        var verifiedNaturalWord = verifiedLayoutWord && kind == AutoFixTokenKind.Identifier && isNaturalWordShape;
        if (kind != AutoFixTokenKind.Ordinary && !verifiedNaturalWord && AutoFixDecision.ContainsLatinLetter(original))
        {
            return new MixedLanguageDecision.SkipAsIntentional(kind);
        }

        var margin = scoreCandidate - scoreOriginal;
        if (margin > 0 && margin < threshold)
        {
            return MixedLanguageDecision.Propose;
        }

        return MixedLanguageDecision.AutoReplace;
    }
}
