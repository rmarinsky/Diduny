using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;

namespace Diduny.Win.EdgePanel;

/// <summary>Reads a token from Themes/Tokens.xaml for the theme an element shows now (code paths that swap brushes).</summary>
internal static class ThemeResources
{
    private static readonly AccessibilitySettings Accessibility = new();

    public static object Get(FrameworkElement element, string key)
    {
        var theme = Accessibility.HighContrast ? "HighContrast" : element.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
        {
            if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed) && themed is ResourceDictionary d && d.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return Application.Current.Resources[key];
    }
}
