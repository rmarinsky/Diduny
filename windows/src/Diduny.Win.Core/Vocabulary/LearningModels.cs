using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Vocabulary;

// P8 S5 (spec 13 section 11.2). The data of vocabulary learning: the two side files and what the page shows. The
// typed words in here are personal: never logged.

// Port of: VocabularySignal (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>Why a word or a replacement is on the Vocabulary page.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VocabularySignal>))]
public enum VocabularySignal
{
    /// <summary>Typed and left alone by the layout fixer (S2).</summary>
    [JsonStringEnumMemberName("typed")]
    Typed,

    /// <summary>The user undid its layout fix (S1).</summary>
    [JsonStringEnumMemberName("undo")]
    Undo,

    /// <summary>Switched to the other layout by hand with Convert (S4).</summary>
    [JsonStringEnumMemberName("manualSwitch")]
    ManualSwitch,
}

// Port of: VocabularyEvidence (Diduny/Core/Vocabulary/VocabularyLearning.swift)
public sealed record VocabularyEvidence(VocabularySignal Signal, int Count, int Days);

// Port of: VocabularyWordMeta.Source (Diduny/Core/Vocabulary/VocabularyLearning.swift)
[JsonConverter(typeof(JsonStringEnumConverter<VocabularyWordSource>))]
public enum VocabularyWordSource
{
    [JsonStringEnumMemberName("fromTyping")]
    FromTyping,

    [JsonStringEnumMemberName("addedAutomatically")]
    AddedAutomatically,
}

// Port of: VocabularyWordMeta (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>What the side file says about a word on the list. A word with no entry was typed into the add field.</summary>
public sealed record VocabularyWordMeta(VocabularyWordSource Source, DateTimeOffset AddedAt, VocabularyEvidence? Evidence);

// Port of: VocabularyPendingItem.Kind (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>A waiting word, or a waiting replacement. Equal by value, as the Swift enum.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Word), "word")]
[JsonDerivedType(typeof(Replacement), "replacement")]
public abstract record VocabularyPendingKind
{
    private VocabularyPendingKind()
    {
    }

    public sealed record Word(string Text) : VocabularyPendingKind;

    /// <summary>Scope is always typing: the only replacement signal built is Convert (S4).</summary>
    public sealed record Replacement(string From, string To) : VocabularyPendingKind;
}

// Port of: VocabularyPendingItem (Diduny/Core/Vocabulary/VocabularyLearning.swift) and the VocabularyPendingItem
// extension of VocabularyText.swift (isWord, title).
public sealed record VocabularyPendingItem
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required VocabularyPendingKind Kind { get; init; }

    public required VocabularyEvidence Evidence { get; init; }

    public required DateTimeOffset ProposedAt { get; init; }

    /// <summary>The key an "Ignore" remembers, in Papuga's shape.</summary>
    [JsonIgnore]
    public string IgnoreKey => Kind switch
    {
        VocabularyPendingKind.Word word => VocabularyRules.WordKey(word.Text),
        VocabularyPendingKind.Replacement rule => VocabularyRules.RuleKey(rule.From, rule.To),
        _ => string.Empty,
    };

    [JsonIgnore]
    public bool IsWord => Kind is VocabularyPendingKind.Word;

    /// <summary>The word, or the source of a replacement: names the row for screen readers.</summary>
    [JsonIgnore]
    public string Title => Kind switch
    {
        VocabularyPendingKind.Word word => word.Text,
        VocabularyPendingKind.Replacement rule => rule.From,
        _ => string.Empty,
    };
}

// Port of: VocabularyExtras (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary><c>vocabulary_extras.json</c>: everything <c>speechVocabularyTerms</c> (a string array) cannot hold.</summary>
public sealed class VocabularyExtras
{
    public int Version { get; set; } = 1;

    /// <summary>Key: the term, lowercased.</summary>
    public Dictionary<string, VocabularyWordMeta> Meta { get; set; } = [];

    public List<VocabularyPendingItem> Pending { get; set; } = [];

    /// <summary>Keys of items answered with "Ignore".</summary>
    public List<string> Ignored { get; set; } = [];

    /// <summary>Lowercased words deleted after an automatic add. Never added or proposed again.</summary>
    public List<string> RemovedAuto { get; set; } = [];
}

// Port of: VocabularyCounter (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>One counter in <c>vocabulary_evidence.json</c>.</summary>
public sealed class VocabularyCounter
{
    public required string Spelling { get; set; }

    /// <summary>Only for <see cref="VocabularySignal.ManualSwitch"/>: what the token became.</summary>
    public string? Target { get; set; }

    public int Count { get; set; }

    /// <summary>Calendar days as "yyyy-MM-dd".</summary>
    public List<string> Days { get; set; } = [];

    public required DateTimeOffset LastSeen { get; set; }

    [JsonIgnore]
    public (int Count, int Days) Evidence => (Count, Days.Count);
}
