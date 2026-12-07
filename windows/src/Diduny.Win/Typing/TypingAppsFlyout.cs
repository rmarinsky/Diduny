using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Typing;

// Port of: TypingAppsPopup and ChangeLanguagesRows (Diduny/Features/Settings/Typing/TypingSettingsView.swift), the
// languages Change popup with apps (spec 13 section 9).
/// <summary>
/// "Apps where fixes are off": title, subtitle, search, then "Fixes are off in" (the chosen apps) and "Other apps"
/// (running apps with a window, then chosen apps that are not running). A tick toggles and saves at once.
/// </summary>
internal static class TypingAppsFlyout
{
    public static Flyout Create(
        Localizer s,
        Func<(IReadOnlyList<string> Chosen, IReadOnlyList<TypingApp> Running)> read,
        Action<string> toggle,
        Action closed)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var panel = new StackPanel { Width = 360, Spacing = 8 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new FontIcon { Glyph = "", FontSize = 16, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("IconFontFamily"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var titles = new StackPanel();
        titles.Children.Add(Body(s["Typing_Apps"], strong: true));
        titles.Children.Add(Meta(s["Typing_AppsSubtitle"]));
        header.Children.Add(titles);
        panel.Children.Add(header);

        var search = new TextBox { PlaceholderText = s["Typing_AppsSearch"] };
        AutomationProperties.SetName(search, s["Typing_AppsSearch"]);
        AutomationProperties.SetAutomationId(search, "typing.apps.search");
        panel.Children.Add(search);

        var list = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        flyout.Content = panel;
        AutomationProperties.SetName(panel, s["Typing_Apps"]);

        void Fill()
        {
            list.Children.Clear();
            var (chosen, running) = read();
            var names = running.ToDictionary(a => a.ImageName, a => a.Name, StringComparer.Ordinal);
            var all = running.Select(a => a.ImageName).Concat(chosen.Where(c => !names.ContainsKey(c))).Distinct(StringComparer.Ordinal).ToList();
            string Name(string image) => names.GetValueOrDefault(image) ?? image;
            var query = search.Text.Trim();
            bool Matches(string image) => query.Length == 0
                || Name(image).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || image.Contains(query, StringComparison.OrdinalIgnoreCase);
            var chosenRows = chosen.Where(Matches).ToList();
            var rest = all.Where(a => !chosen.Contains(a) && Matches(a)).ToList();
            if (chosenRows.Count == 0 && rest.Count == 0)
            {
                list.Children.Add(GroupHeader(s["Typing_AppsNothingFound"]));
            }

            if (chosenRows.Count > 0)
            {
                list.Children.Add(GroupHeader(s["Typing_AppsChosen"]));
                foreach (var image in chosenRows)
                {
                    list.Children.Add(TickRow(Name(image), image, true));
                }
            }

            if (rest.Count > 0)
            {
                list.Children.Add(GroupHeader(s["Typing_AppsOther"]));
                foreach (var image in rest)
                {
                    list.Children.Add(TickRow(Name(image), image, false));
                }
            }
        }

        CheckBox TickRow(string name, string image, bool isChosen)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.Equals(name, image, StringComparison.Ordinal))
            {
                content.Children.Add(Meta(image, wrap: false));
            }

            var box = new CheckBox { Content = content, IsChecked = isChosen, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(box, name);
            box.Click += (_, _) =>
            {
                toggle(image);
                Fill();
            };
            return box;
        }

        search.TextChanged += (_, _) => Fill();
        flyout.Opening += (_, _) =>
        {
            search.Text = string.Empty;
            Fill();
        };
        flyout.Closed += (_, _) => closed();
        return flyout;
    }

    private static TextBlock GroupHeader(string text)
    {
        var header = Meta(text, wrap: false);
        header.Margin = new Thickness(0, 8, 0, 2);
        header.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        header.Loaded += (_, _) => header.Foreground = ThemeBrushes.Get(header, "SecondaryTextBrush");
        return header;
    }
}
