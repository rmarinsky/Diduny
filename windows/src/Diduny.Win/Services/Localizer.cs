using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Diduny.Win.Services;

/// <summary>
/// UI strings from Strings/&lt;lang&gt;/Resources.resw (MRT Core). <c>appLanguage</c> (spec 08 section 9): system, uk or en.
/// "system" follows the Windows display language: Ukrainian when it is Ukrainian, else English.
/// </summary>
public sealed class Localizer
{
    private readonly ResourceMap map;
    private readonly ResourceContext context;

    public Localizer(string appLanguage)
    {
        var manager = new ResourceManager();
        map = manager.MainResourceMap.GetSubtree("Resources");
        context = manager.CreateResourceContext();
        Language = Resolve(appLanguage, CultureInfo.CurrentUICulture);
        context.QualifierValues["Language"] = Language;
    }

    /// <summary>en-US or uk-UA.</summary>
    public string Language { get; }

    public string this[string key] => map.GetValue(key, context).ValueAsString;

    public string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, this[key], args);

    public static string Resolve(string appLanguage, CultureInfo system) => appLanguage switch
    {
        "uk" => "uk-UA",
        "en" => "en-US",
        _ => system.TwoLetterISOLanguageName == "uk" ? "uk-UA" : "en-US",
    };
}
