using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Dictation.Output;

/// <summary>What <see cref="DictationOutput.Plan"/> says: use a text as it is, or translate it.</summary>
/// <param name="TargetLanguage">Null: use <paramref name="Text"/> as it is.</param>
public sealed record DictationOutputPlan(string Text, string? TargetLanguage = null)
{
    public bool Translates => TargetLanguage is not null;
}

// Port of: DictationOutput (Diduny/Core/Models/RecordingMode.swift)
/// <summary>
/// Output picked in the live panel while a dictation or translation records. The realtime config is fixed at connect,
/// so a different output is derived from the spoken words the stream already produces instead of reconnecting; the
/// selection applies to the whole recording.
/// </summary>
/// <param name="TargetLanguage">Null: Original (the spoken words).</param>
public sealed record DictationOutput(string? TargetLanguage)
{
    public static readonly DictationOutput Original = new((string?)null);

    public static DictationOutput Translation(string targetLanguage) => new(targetLanguage);

    public bool IsOriginal => TargetLanguage is null;

    /// <summary>Null when there are no spoken words to derive from: the caller processes the audio for this output.</summary>
    public DictationOutputPlan? Plan(DictationOutput native, string nativeText, string originalText)
    {
        if (this == native)
        {
            return new DictationOutputPlan(nativeText);
        }

        var spoken = (originalText ?? string.Empty).Trim();
        if (spoken.Length == 0)
        {
            return null;
        }

        return new DictationOutputPlan(spoken, TargetLanguage);
    }

    public static IReadOnlyList<DictationOutput> Options(IEnumerable<TranslationLanguagePair> pairs, DictationOutput native)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(native);
        var options = new List<DictationOutput> { Original };
        var languages = pairs.SelectMany(pair => new[] { pair.LanguageA, pair.LanguageB })
            .Concat(native.TargetLanguage is { } target ? [target] : []);
        foreach (var language in languages)
        {
            var option = Translation(language);
            if (!options.Contains(option))
            {
                options.Add(option);
            }
        }

        return options;
    }
}

// Port of: DictationOutputMenu (Diduny/Features/DictationOverlay/LivePanelState.swift)
/// <summary>The Output menu: "Original", then "Translate into: your languages", then the other Diduny languages A-Z.
/// Row ids <c>original</c> and <c>lang.&lt;code&gt;</c>.</summary>
public static class DictationOutputMenu
{
    public const string OriginalRowId = "original";

    public const string LanguageRowPrefix = "lang.";

    /// <summary>Groups in menu order: (group id, row ids). Group ids: <c>original</c>, <c>yourLanguages</c>,
    /// <c>allLanguages</c>. <paramref name="name"/> gives the language name the A-Z order uses.</summary>
    public static IReadOnlyList<(string Group, IReadOnlyList<string> Rows)> Groups(IReadOnlyList<string> yourLanguages, Func<string, string> name, StringComparer comparer)
    {
        ArgumentNullException.ThrowIfNull(yourLanguages);
        var all = SupportedLanguage.CloudLanguageCodes;
        var yours = yourLanguages.Where(all.Contains).ToList();
        return
        [
            ("original", [OriginalRowId]),
            ("yourLanguages", [.. yours.Select(RowId)]),
            ("allLanguages", [.. all.Where(code => !yours.Contains(code)).OrderBy(name, comparer).Select(RowId)]),
        ];
    }

    /// <summary>Outputs in menu order.</summary>
    public static IReadOnlyList<DictationOutput> Outputs(IReadOnlyList<string> yourLanguages, Func<string, string> name, StringComparer comparer) =>
        [.. Groups(yourLanguages, name, comparer).SelectMany(group => group.Rows).Select(Output).OfType<DictationOutput>()];

    public static string RowId(DictationOutput output) =>
        output?.TargetLanguage is { } code ? RowId(code) : OriginalRowId;

    public static string RowId(string code) => LanguageRowPrefix + code;

    public static DictationOutput? Output(string rowId)
    {
        if (rowId == OriginalRowId)
        {
            return DictationOutput.Original;
        }

        return rowId is not null && rowId.StartsWith(LanguageRowPrefix, StringComparison.Ordinal)
            ? DictationOutput.Translation(rowId[LanguageRowPrefix.Length..])
            : null;
    }
}
