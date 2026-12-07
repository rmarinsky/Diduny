using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Panel;

// Port of: CommandHome.validTarget / fallbackTarget (Diduny/Features/EdgeCommandPanel/EdgeCommandHome.swift) and the
// group split of PickerMenuModel.languages (Diduny/Features/DesignSystem/PickerMenu.swift).
/// <summary>The "Translate into" field of the command home (spec 04 section 5.2 item 2).</summary>
public static class PanelTranslateTarget
{
    /// <summary>The target when the settings value is not one of the 60 Cloud languages.</summary>
    public const string Fallback = "en";

    /// <summary>A list shorter than this has one group with no headers (<c>yourLanguagesMinimum</c>).</summary>
    public const int YourLanguagesMinimum = 6;

    public const string YourLanguagesGroup = "yourLanguages";

    public const string AllLanguagesGroup = "allLanguages";

    /// <summary>The code when it is one of the 60 Cloud languages, else <see cref="Fallback"/>.</summary>
    public static string Valid(string? code) =>
        code is not null && SupportedLanguage.CloudLanguageCodes.Contains(code) ? code : Fallback;

    /// <summary>
    /// The menu groups: "Your languages" (in their order, only the ones in <paramref name="languages"/>), then the rest
    /// of <paramref name="languages"/> in its order. With fewer than 6 languages, one group with no header.
    /// </summary>
    /// <param name="languages">Every row, already sorted by name.</param>
    public static IReadOnlyList<(string? Header, IReadOnlyList<string> Codes)> MenuGroups(IReadOnlyList<string> languages, IReadOnlyList<string> yours)
    {
        ArgumentNullException.ThrowIfNull(languages);
        ArgumentNullException.ThrowIfNull(yours);
        if (languages.Count < YourLanguagesMinimum)
        {
            return [(null, languages)];
        }

        return
        [
            (YourLanguagesGroup, yours.Where(languages.Contains).ToList()),
            (AllLanguagesGroup, languages.Where(code => !yours.Contains(code)).ToList()),
        ];
    }
}
