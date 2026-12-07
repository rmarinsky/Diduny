using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: LanguagesSettingsView and LanguagesSettingsModel (Diduny/Features/Settings/LanguagesSettingsView.swift,
/// Languages/LanguagesSettingsModel.swift), the v1 groups (spec 05 section 5): Your languages (ordered; add, remove,
/// reorder), "Translate into, by default", "Pair for both directions" and "Voice commands" (P5, spec 10 section 5.2).
/// Every change is written at once.
/// Windows reorders with Move up / Move down buttons (keyboard and Narrator) instead of the Mac drag.
/// </summary>
public sealed partial class LanguagesPage : UserControl
{
    private readonly MainWindowServices services;
    private readonly Localizer s;
    private readonly DispatcherQueue dispatcher;
    private readonly StackPanel column;
    private bool loading;
    private bool reloadQueued;

    public LanguagesPage(MainWindowServices services)
    {
        this.services = services;
        s = services.Strings;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        var (root, page) = Page(s["Languages_Title"], s["Languages_Subtitle"], "section.languages");
        column = new StackPanel();
        page.Children.Add(column);
        Content = root;
        AutomationProperties.SetName(this, s["Languages_Title"]);
        services.Settings.Changed += _ => dispatcher.TryEnqueue(QueueReload);
        Build();
    }

    private SettingsStore Settings => services.Settings;

    private string LanguageName(string code) => ShortcutText.Language(s, code);

    private void QueueReload()
    {
        if (reloadQueued)
        {
            return;
        }

        reloadQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            reloadQueued = false;
            Build();
        });
    }

    private void Build()
    {
        loading = true;
        try
        {
            column.Children.Clear();
            column.Children.Add(GroupHeading(s["Languages_YourLanguages"], first: true));
            foreach (var caption in new[] { s["Languages_YourCaption1"], s["Languages_YourCaption2"] })
            {
                var text = Meta(caption);
                text.Margin = new Thickness(0, 0, 0, 4);
                column.Children.Add(text);
            }

            var yours = Settings.YourLanguages;
            for (var i = 0; i < yours.Count; i++)
            {
                column.Children.Add(LanguageRow(yours, i));
                column.Children.Add(Line());
            }

            var add = new Button { Content = s["Languages_AddLanguage"], Style = Style("ChipButtonStyle"), Flyout = AddFlyout(), Margin = new Thickness(0, 9, 0, 9) };
            AutomationProperties.SetAutomationId(add, "languages.yours.change");
            column.Children.Add(add);

            column.Children.Add(TargetRow());
            column.Children.Add(PairRow());
            AddVoiceRows();
        }
        finally
        {
            loading = false;
        }
    }

    /// <summary>Handle, number, name; Move up, Move down and Remove on the right.</summary>
    private Grid LanguageRow(IReadOnlyList<string> yours, int index)
    {
        var code = yours[index];
        var name = LanguageName(code);
        var row = new Grid { Padding = new Thickness(0, 5, 0, 5), ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // OPEN-QUESTION: reorder uses Move up/down buttons, not drag (the handle is visual only).
        var handle = new FontIcon { Glyph = "", FontSize = 12, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center };
        handle.Loaded += (_, _) => handle.Foreground = ThemeBrushes.Get(handle, "SecondaryTextBrush");
        row.Children.Add(handle);
        var number = Meta((index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), wrap: false);
        number.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(number, 1);
        row.Children.Add(number);
        var label = Body(name);
        Grid.SetColumn(label, 2);
        row.Children.Add(label);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        buttons.Children.Add(IconButton("", s.Format("Languages_MoveUp", name), index > 0, () => Move(code, index - 1)));
        buttons.Children.Add(IconButton("", s.Format("Languages_MoveDown", name), index < yours.Count - 1, () => Move(code, index + 1)));
        buttons.Children.Add(IconButton("", s.Format("Languages_Remove", name), true, () => Settings.YourLanguages = [.. Settings.YourLanguages.Where(c => c != code)]));
        Grid.SetColumn(buttons, 3);
        row.Children.Add(buttons);
        AutomationProperties.SetAutomationId(row, "languages.yours.row." + code);
        return row;
    }

    private static Button IconButton(string glyph, string name, bool enabled, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 10, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") },
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            IsEnabled = enabled,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    // Port of: LanguagesSettingsModel.move(_:to:)
    private void Move(string code, int index)
    {
        var list = Settings.YourLanguages.ToList();
        var from = list.IndexOf(code);
        if (from < 0)
        {
            return;
        }

        list.RemoveAt(from);
        list.Insert(Math.Clamp(index, 0, list.Count), code);
        Settings.YourLanguages = list;
    }

    /// <summary>The Change popup as a flyout: search, then the Cloud languages not chosen yet, by name.</summary>
    private Flyout AddFlyout()
    {
        var search = new TextBox { PlaceholderText = s["Languages_Search"], Width = 260 };
        AutomationProperties.SetName(search, s["Languages_Search"]);
        var list = new ListView { Height = 320, Width = 260, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        AutomationProperties.SetName(list, s["Languages_AddLanguage"]);
        var flyout = new Flyout();
        var codes = new Dictionary<string, string>();
        void Fill()
        {
            // Port of: ChangeLanguagesRows (search filters by name, case-insensitive).
            var query = search.Text.Trim();
            var chosen = Settings.YourLanguages;
            list.Items.Clear();
            codes.Clear();
            foreach (var code in SupportedLanguage.CloudLanguageCodes.Except(chosen)
                .Where(c => query.Length == 0 || LanguageName(c).Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(LanguageName, StringComparer.CurrentCulture))
            {
                codes[LanguageName(code)] = code;
                list.Items.Add(LanguageName(code));
            }
        }

        search.TextChanged += (_, _) => Fill();
        list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is string name && codes.TryGetValue(name, out var code))
            {
                flyout.Hide();
                Settings.YourLanguages = [.. Settings.YourLanguages, code];
            }
        };
        flyout.Opening += (_, _) =>
        {
            search.Text = string.Empty;
            Fill();
        };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(search);
        panel.Children.Add(list);
        flyout.Content = panel;
        return flyout;
    }

    /// <summary>"Translate into, by default": the translatable Your languages.</summary>
    private SettingsRow TargetRow()
    {
        var row = new SettingsRow { Title = s["Languages_TranslateInto"], Caption = s["Languages_TranslateIntoCaption"] };
        var options = YourLanguages.Create(Settings.YourLanguages)?.TranslatableCodes ?? [];
        var box = new ComboBox { MinWidth = 140 };
        AutomationProperties.SetName(box, row.Title);
        AutomationProperties.SetAutomationId(box, "languages.defaultTarget");
        foreach (var code in options)
        {
            box.Items.Add(LanguageName(code));
        }

        box.SelectedIndex = options.ToList().IndexOf(Settings.DefaultTranslationTargetLanguage);
        box.IsEnabled = options.Count > 0;
        box.SelectionChanged += (_, _) =>
        {
            if (!loading && box.SelectedIndex >= 0)
            {
                Settings.DefaultTranslationTargetLanguage = options[box.SelectedIndex];
            }
        };
        row.Controls.Add(box);
        return row;
    }

    /// <summary>"Pair for both directions", or with fewer than two translatable languages, how to get a pair.</summary>
    private SettingsRow PairRow()
    {
        var pair = Settings.TranslationPair;
        if (pair is null)
        {
            return new SettingsRow { Title = s["Languages_Pair"], Caption = s["Languages_PairNeedsSecond"] };
        }

        var row = new SettingsRow { Title = s["Languages_Pair"], Caption = s["Languages_PairCaption"] };
        var pairs = Settings.OfferedTranslationPairs;
        var box = new ComboBox { MinWidth = 180 };
        AutomationProperties.SetName(box, row.Title);
        AutomationProperties.SetAutomationId(box, "languages.pair");
        foreach (var p in pairs)
        {
            box.Items.Add(FullName(p));
        }

        box.SelectedIndex = pairs.ToList().FindIndex(p => p.Id == pair.Id);
        box.SelectionChanged += (_, _) =>
        {
            if (!loading && box.SelectedIndex >= 0)
            {
                Settings.SelectTranslationPair(pairs[box.SelectedIndex]);
            }
        };
        row.Controls.Add(box);
        return row;
    }

    // Port of: LanguagesSettingsView.voiceRows (Diduny/Features/Settings/LanguagesSettingsView.swift), spec 10 section 5.2:
    // "Voice commands": the switch, where to listen (segmented) and which languages a command may name (pop-up).
    private void AddVoiceRows()
    {
        column.Children.Add(GroupHeading(s["Languages_VoiceCommands"]));
        var enabled = Settings.VoiceTranslationCommandsEnabled;
        var row = new SettingsRow { Title = s["Languages_VoiceTranslate"], Caption = s["Languages_VoiceTranslateCaption"] };
        var toggle = Switch(row.Title, on => Settings.VoiceTranslationCommandsEnabled = on, () => loading);
        toggle.IsOn = enabled;
        AutomationProperties.SetAutomationId(toggle, "languages.voice.enabled");
        row.Controls.Add(toggle);
        column.Children.Add(row);

        VoiceTranslationCommandPosition[] positions = [VoiceTranslationCommandPosition.StartAndEnd, VoiceTranslationCommandPosition.EndOnly, VoiceTranslationCommandPosition.Anywhere];
        var listen = new SettingsRow { Title = s["Languages_VoiceListen"] };
        // SegmentedControl is a Grid (no IsEnabled): off means no input and the dimmed look.
        var picker = new SegmentedControl { IsHitTestVisible = enabled, Opacity = enabled ? 1 : 0.5 };
        picker.SetItems(listen.Title, [s["Languages_VoiceStartAndEnd"], s["Languages_VoiceEndOnly"], s["Languages_VoiceAnywhere"]]);
        picker.SelectedIndex = Array.IndexOf(positions, Settings.VoiceTranslationCommandPosition);
        AutomationProperties.SetAutomationId(picker, "languages.voice.position");
        picker.SelectionChanged += index =>
        {
            if (!loading && index >= 0)
            {
                Settings.VoiceTranslationCommandPosition = positions[index];
            }
        };
        listen.Controls.Add(picker);
        column.Children.Add(listen);

        var targets = new SettingsRow { Title = s["Languages_VoiceTargets"], ShowsHairline = false };
        var box = new ComboBox { MinWidth = 180, IsEnabled = enabled };
        box.Items.Add(s["Languages_VoiceAnyLanguage"]);
        box.Items.Add(s["Languages_VoicePairsOnly"]);
        box.SelectedIndex = Settings.VoiceTranslationCommandTargets == VoiceTranslationCommandTargets.TranslationPairsOnly ? 1 : 0;
        AutomationProperties.SetName(box, targets.Title);
        AutomationProperties.SetAutomationId(box, "languages.voice.targets");
        box.SelectionChanged += (_, _) =>
        {
            if (!loading && box.SelectedIndex >= 0)
            {
                Settings.VoiceTranslationCommandTargets = box.SelectedIndex == 1 ? VoiceTranslationCommandTargets.TranslationPairsOnly : VoiceTranslationCommandTargets.AnySupported;
            }
        };
        targets.Controls.Add(box);
        column.Children.Add(targets);
    }

    // Port of: TranslationLanguagePair.fullName(locale:) ("Ukrainian ↔ English").
    private string FullName(TranslationLanguagePair pair) => s.Format("Languages_PairName", LanguageName(pair.LanguageA), LanguageName(pair.LanguageB));
}
