using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Controls;

/// <summary>
/// Reads a theme brush of Tokens.xaml for the element's own theme (the window can run a theme other than the app's,
/// for example in the demo). Code that sets a token brush calls it again on <c>ActualThemeChanged</c>.
/// </summary>
public static class ThemeBrushes
{
    public static Brush Get(FrameworkElement element, string key)
    {
        var theme = element.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return Find(Application.Current.Resources, theme, key) as Brush
            ?? throw new KeyNotFoundException(key);
    }

    private static object? Find(ResourceDictionary dictionary, string theme, string key)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed)
            && themed is ResourceDictionary themeDictionary
            && themeDictionary.TryGetValue(key, out var value))
        {
            return value;
        }

        // Later merged dictionaries win, as in XAML lookup.
        for (var i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (Find(dictionary.MergedDictionaries[i], theme, key) is { } found)
            {
                return found;
            }
        }

        return dictionary.TryGetValue(key, out var plain) ? plain : null;
    }
}
