using System.Globalization;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.ElevenLabs;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages.Engines;

/// <summary>P5 S1: what the Engines page needs from the composition.</summary>
public sealed record EnginePageServices(
    WhisperModelManager WhisperModels,
    ProviderKeyStore Keys,
    ModeDefaults Modes,
    IElevenLabsAccount Account,
    RemoteDeletionQueue? RemoteDeletes);

/// <summary>
/// Port of: OfflineModelsSettingsView (Diduny/Features/Settings/OfflineModelsSettingsView.swift, LocalModels/ModelTable.swift,
/// WhisperOptionsSection.swift) and ProvidersSettingsView (Diduny/Features/Settings/ProvidersSettingsView.swift), spec 10
/// sections 8.6 and 9.5: the Engines section with two sub-pages, Local models and Providers.
/// <para>Not here: the Providers comparison table (<c>ProviderTableModel</c>) and the language list popups.
/// OPEN-QUESTION: they come with the parity pass; the sub-page has the key flow only.</para>
/// </summary>
public sealed partial class EnginesPage : UserControl
{
    private static readonly Uri DashboardUrl = new("https://elevenlabs.io/app");

    private readonly MainWindowServices services;
    private readonly EnginePageServices engines;
    private readonly Localizer s;
    private readonly DispatcherQueue dispatcher;
    private readonly LocalModelsModel models;
    private readonly AddKeyState addKey;
    private KeyPopupState? keyState;
    private bool showingProviders;
    private bool loading;
    private bool reloadQueued;

    public EnginesPage(MainWindowServices services, EnginePageServices engines)
    {
        this.services = services;
        this.engines = engines;
        s = services.Strings;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        models = new LocalModelsModel(engines.WhisperModels);
        addKey = new AddKeyState(engines.Keys, engines.Account, engines.RemoteDeletes);
        AutomationProperties.SetName(this, s["Section_Models"]);
        engines.WhisperModels.Changed += () => dispatcher.TryEnqueue(QueueReload);
        Unloaded += (_, _) => models.Keep();
        Build();
    }

    private SettingsStore Settings => services.Settings;

    /// <summary>Shows Providers (true) or Local models (false).</summary>
    public void ShowProviders(bool providers)
    {
        showingProviders = providers;
        Build();
    }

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
            Content = showingProviders ? ProvidersPage() : LocalModelsPage();
        }
        finally
        {
            loading = false;
        }
    }

    private StackPanel Tabs()
    {
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (key, providers) in new[] { ("Engines_LocalModelsTab", false), ("Engines_ProvidersTab", true) })
        {
            var button = new Button
            {
                Content = s[key],
                Style = Style(providers == showingProviders ? "BrandAccentButtonStyle" : "ChipButtonStyle"),
            };
            AutomationProperties.SetAutomationId(button, providers ? "engines.tab.providers" : "engines.tab.models");
            button.Click += (_, _) => ShowProviders(providers);
            tabs.Children.Add(button);
        }

        return tabs;
    }

    // MARK: Local models

    private ScrollViewer LocalModelsPage()
    {
        var (root, column) = Page(s["Models_Title"], s["Models_Subtitle"], "section.models");
        column.Children.Insert(0, Tabs());
        column.Children.Add(FilterRow());
        column.Children.Add(ModelTable());

        column.Children.Add(Spaced(GroupHeading(s["Models_WhisperOptions"])));
        column.Children.Add(WhisperLanguageRow());
        column.Children.Add(PromptRow());
        column.Children.Add(UnloadRow());

        column.Children.Add(Spaced(GroupHeading(s["Models_CompareGroup"])));
        var compare = new SettingsRow { Title = s["Models_CompareEngines"], ShowsHairline = false };
        var open = new Button { Content = s["Models_CompareEngines"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(open, "models.compareEngines");
        open.Click += (_, _) => ShowProviders(true);
        compare.Controls.Add(open);
        column.Children.Add(compare);
        return root;
    }

    private static FrameworkElement Spaced(FrameworkElement heading)
    {
        heading.Margin = new Thickness(0, 22, 0, 8);
        return heading;
    }

    private StackPanel FilterRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };
        row.Children.Add(Body(s["Models_ShowModelsThatCan"]));
        var modeMenu = new MenuFlyout();
        foreach (var (filter, key) in new[]
        {
            (LocalModelModeFilter.Anything, "Models_FilterAnything"),
            (LocalModelModeFilter.LiveText, "Models_FilterLiveText"),
            (LocalModelModeFilter.TranslateItself, "Models_FilterTranslateItself"),
        })
        {
            modeMenu.Items.Add(MenuItem(s[key], models.ModeFilter == filter, () =>
            {
                models.ModeFilter = filter;
                Build();
            }));
        }

        var modeText = s[models.ModeFilter switch
        {
            LocalModelModeFilter.LiveText => "Models_FilterLiveText",
            LocalModelModeFilter.TranslateItself => "Models_FilterTranslateItself",
            _ => "Models_FilterAnything",
        }];
        row.Children.Add(PickerField(null, modeText, modeMenu, s["Models_ShowModelsThatCan"]));
        row.Children.Add(Body(s["Models_In"]));
        var languageMenu = new MenuFlyout();
        languageMenu.Items.Add(MenuItem(s["Models_AnyLanguage"], models.LanguageFilter is null, () =>
        {
            models.LanguageFilter = null;
            Build();
        }));
        foreach (var code in Settings.YourLanguages)
        {
            languageMenu.Items.Add(MenuItem(ShortcutText.Language(s, code), models.LanguageFilter == code, () =>
            {
                models.LanguageFilter = code;
                Build();
            }));
        }

        var languageText = models.LanguageFilter is { } language ? ShortcutText.Language(s, language) : s["Models_AnyLanguage"];
        row.Children.Add(PickerField(null, languageText, languageMenu, s["Models_In"]));
        return row;
    }

    private static readonly GridLength[] ColumnWidths =
    [
        new(2.2, GridUnitType.Star), new(1, GridUnitType.Star), new(1.4, GridUnitType.Star), new(0.9, GridUnitType.Star),
        new(0.8, GridUnitType.Star), new(0.8, GridUnitType.Star), new(0.8, GridUnitType.Star), new(1.8, GridUnitType.Star),
    ];

    private static Grid TableGrid()
    {
        var grid = new Grid { ColumnSpacing = 8, MinHeight = 40 };
        foreach (var width in ColumnWidths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        return grid;
    }

    private static void Put(Grid grid, FrameworkElement cell, int column)
    {
        cell.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private StackPanel ModelTable()
    {
        var table = new StackPanel();
        AutomationProperties.SetAutomationId(table, "models.table");
        var header = TableGrid();
        string[] titles = ["Models_ColumnModel", "Models_ColumnLive", "Models_ColumnTranslation", "Models_ColumnLanguages", "Models_ColumnSpeed", "Models_ColumnAccuracy", "Models_ColumnSize"];
        for (var i = 0; i < titles.Length; i++)
        {
            Put(header, Meta(s[titles[i]], wrap: false), i);
        }

        table.Children.Add(header);
        table.Children.Add(Line());
        var rows = models.Rows;
        if (rows.Count == 0)
        {
            table.Children.Add(new TextBlock { Text = s["Models_NoMatch"], Style = Style("MetaTextStyle"), Margin = new Thickness(0, 12, 0, 12) });
        }

        foreach (var row in rows)
        {
            table.Children.Add(ModelRow(row));
            table.Children.Add(Line());
        }

        return table;
    }

    private Grid ModelRow(LocalModelRow row)
    {
        var grid = TableGrid();
        AutomationProperties.SetAutomationId(grid, "models.row." + row.Id);
        AutomationProperties.SetName(grid, row.Name);
        var name = new StackPanel();
        name.Children.Add(Body(row.Name, strong: true));
        if (row.IsRecommended)
        {
            name.Children.Add(Meta(s["Models_Recommended"], wrap: false));
        }

        ToolTipService.SetToolTip(name, row.Model.RamUsage);
        Put(grid, name, 0);
        Put(grid, Meta(s["Models_Yes"], wrap: false), 1);
        Put(grid, Meta(s[row.TranslatesItself ? "Models_ItselfEnglishOnly" : "Models_ByDidunyAnyLanguage"]), 2);
        Put(grid, Meta(row.EnglishOnly ? s["Models_English"] : "100", wrap: false), 3);
        Put(grid, Meta(row.SpeedText, wrap: false), 4);
        Put(grid, Meta(row.AccuracyText, wrap: false), 5);
        Put(grid, Meta(row.SizeText, wrap: false), 6);
        Put(grid, ActionsCell(row), 7);
        return grid;
    }

    private StackPanel ActionsCell(LocalModelRow row)
    {
        var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        var state = models.Action(row);
        Button Chip(string text, string id, Action click, bool accent = false)
        {
            var button = new Button { Content = text, Style = Style(accent ? "BrandAccentButtonStyle" : "ChipButtonStyle") };
            AutomationProperties.SetAutomationId(button, $"models.{id}.{row.Id}");
            button.Click += (_, _) => click();
            return button;
        }

        switch (state.Kind)
        {
            case ModelActionKind.Download:
                cell.Children.Add(Chip(s["Models_Download"], "download", () => models.Download(row)));
                break;
            case ModelActionKind.Downloading:
                cell.Children.Add(Meta(state.Percent.ToString(CultureInfo.InvariantCulture) + "%", wrap: false));
                cell.Children.Add(Chip(s["Models_Cancel"], "cancel", () => models.Cancel(row)));
                break;
            case ModelActionKind.Failed:
                var failed = Meta(s["Models_Failed"], wrap: false);
                ToolTipService.SetToolTip(failed, s[state.Error switch
                {
                    WhisperDownloadError.Damaged => "Models_ErrorDamaged",
                    WhisperDownloadError.DiskSpace => "Models_ErrorDiskSpace",
                    _ => "Models_ErrorFailed",
                }]);
                cell.Children.Add(failed);
                cell.Children.Add(Chip(s["Models_Retry"], "retry", () => models.Download(row)));
                break;
            case ModelActionKind.AskingDelete:
                cell.Children.Add(Chip(s.Format("Models_Delete", state.Size ?? row.SizeText), "confirmDelete", () =>
                {
                    models.ConfirmDelete(row);
                    Build();
                }, accent: true));
                cell.Children.Add(Chip(s["Models_Keep"], "keep", () =>
                {
                    models.Keep();
                    Build();
                }));
                break;
            default:
                if (state.Kind == ModelActionKind.Active)
                {
                    cell.Children.Add(Body(s["Models_Active"], strong: true));
                }
                else
                {
                    cell.Children.Add(Chip(s["Models_Use"], "use", () =>
                    {
                        models.Use(row);
                        Build();
                    }));
                }

                var trash = new Button
                {
                    Style = Style("ChipButtonStyle"),
                    Content = new FontIcon { Glyph = "", FontSize = 12, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") },
                };
                AutomationProperties.SetName(trash, s["Models_DeleteName"]);
                AutomationProperties.SetAutomationId(trash, "models.trash." + row.Id);
                trash.Click += (_, _) =>
                {
                    models.AskToDelete(row);
                    Build();
                };
                cell.Children.Add(trash);
                break;
        }

        return cell;
    }

    private SettingsRow WhisperLanguageRow()
    {
        var row = new SettingsRow { Title = s["Models_Language"], Caption = s["Models_LanguageCaption"] };
        var menu = new MenuFlyout();
        var current = Settings.WhisperLanguage;
        menu.Items.Add(MenuItem(s["Models_LanguageAuto"], current == "auto", () => Settings.WhisperLanguage = "auto"));
        foreach (var code in Settings.YourLanguages)
        {
            menu.Items.Add(MenuItem(ShortcutText.Language(s, code), current == code, () => Settings.WhisperLanguage = code));
        }

        var value = current == "auto" ? s["Models_LanguageAuto"] : ShortcutText.Language(s, current);
        var field = PickerField(null, value, menu, s["Models_Language"]);
        field.MinWidth = 200;
        menu.Closed += (_, _) => Build();
        row.Controls.Add(field);
        return row;
    }

    private SettingsRow PromptRow()
    {
        var row = new SettingsRow { Title = s["Models_Prompt"], Caption = s["Models_PromptCaption"] };
        var edit = new Button { Content = s["Models_Edit"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(edit, "models.prompt.edit");
        edit.Click += async (_, _) =>
        {
            var box = new TextBox { Text = Settings.WhisperPrompt, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MinWidth = 380 };
            AutomationProperties.SetName(box, s["Models_Prompt"]);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = s["Models_Prompt"],
                Content = box,
                PrimaryButtonText = s["Models_Save"],
                CloseButtonText = s["Models_Cancel"],
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                Settings.WhisperPrompt = box.Text;
            }
        };
        row.Controls.Add(edit);
        return row;
    }

    private SettingsRow UnloadRow()
    {
        var row = new SettingsRow { Title = s["Models_UnloadAfter"], Caption = s["Models_UnloadCaption"], ShowsHairline = false };
        static string Key(string policy) => policy == "never" ? "Models_UnloadNever" : "Models_Unload" + policy;
        var menu = new MenuFlyout();
        foreach (var policy in SettingsStore.WhisperUnloadPolicies)
        {
            menu.Items.Add(MenuItem(s[Key(policy)], Settings.WhisperModelUnloadPolicy == policy, () =>
            {
                if (!loading)
                {
                    Settings.WhisperModelUnloadPolicy = policy;
                }
            }));
        }

        menu.Closed += (_, _) => Build();
        var field = PickerField(null, s[Key(Settings.WhisperModelUnloadPolicy)], menu, s["Models_UnloadAfter"]);
        field.MinWidth = 200;
        row.Controls.Add(field);
        return row;
    }

    // MARK: Providers

    private ScrollViewer ProvidersPage()
    {
        var (root, column) = Page(s["Engines_ProvidersTitle"], s["Engines_ProvidersSubtitle"], "section.providers");
        column.Children.Insert(0, Tabs());
        if (engines.Keys.HasKey(MeetingEngineIds.ElevenLabs))
        {
            column.Children.Add(KeySection());
        }
        else
        {
            column.Children.Add(AddKeySection());
        }

        return root;
    }

    private StackPanel AddKeySection()
    {
        var section = new StackPanel { Spacing = 6 };
        AutomationProperties.SetAutomationId(section, "providers.addKey");
        section.Children.Add(GroupHeading(s["Engines_AddElevenLabs"], first: true));
        var line = new Grid { ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var field = new PasswordBox { PlaceholderText = s["Engines_KeyPlaceholder"], Password = addKey.Input, IsEnabled = addKey.Phase != AddKeyPhase.Checking };
        AutomationProperties.SetName(field, s["Engines_KeyFieldName"]);
        AutomationProperties.SetAutomationId(field, "providers.addKey.field");
        line.Children.Add(field);
        FrameworkElement action;
        if (addKey.Phase == AddKeyPhase.Checking)
        {
            action = Meta(s["Engines_Checking"], wrap: false);
        }
        else
        {
            var save = new Button { Content = s["Engines_Save"], Style = Style("BrandAccentButtonStyle"), IsEnabled = addKey.CanSave };
            AutomationProperties.SetAutomationId(save, "providers.addKey.save");
            save.Click += (_, _) => _ = SaveKeyAsync();
            field.PasswordChanged += (_, _) =>
            {
                addKey.Input = field.Password;
                save.IsEnabled = addKey.CanSave;
            };
            field.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    _ = SaveKeyAsync();
                }
            };
            action = save;
        }

        Grid.SetColumn(action, 1);
        action.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(action);
        section.Children.Add(line);
        if (addKey.Phase is AddKeyPhase.Invalid or AddKeyPhase.StoreFailed)
        {
            var message = Meta(s[addKey.Phase == AddKeyPhase.Invalid ? "Engines_KeyRejected" : "Engines_KeyStoreFailed"]);
            message.Loaded += (_, _) => message.Foreground = ThemeBrushes.Get(message, "NoBrush");
            AutomationProperties.SetAutomationId(message, "providers.addKey.status");
            section.Children.Add(message);
        }

        section.Children.Add(Meta(s["Engines_KeyBilling"]));
        section.Children.Add(new TextBlock { Text = s["Engines_Retention"], Style = Style("MetaTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        var steps = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var key in new[] { "Engines_Step1", "Engines_Step2", "Engines_Step3" })
        {
            steps.Children.Add(new TextBlock { Text = s[key], Style = Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        }

        var dashboard = new Button { Content = s["Engines_OpenDashboard"], Style = Style("ChipButtonStyle"), Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetAutomationId(dashboard, "providers.openDashboard");
        dashboard.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(DashboardUrl);
        steps.Children.Add(dashboard);
        section.Children.Add(new Expander
        {
            Header = s["Engines_BeforeYouStart"],
            Content = steps,
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
        });
        return section;
    }

    private async Task SaveKeyAsync()
    {
        if (!addKey.CanSave)
        {
            return;
        }

        var task = addKey.SaveAsync();
        Build();
        var kept = await task.ConfigureAwait(true);
        Build();
        if (kept)
        {
            keyState = null;
            await AskDefaultsAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Port of: ByokDefaultsSheet: "Use ElevenLabs by default?" with a checkbox per job it can do.</summary>
    private async Task AskDefaultsAsync()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = s["Engines_UseByDefaultBody"], TextWrapping = TextWrapping.Wrap });
        var boxes = new List<(SttJob Job, CheckBox Box)>();
        foreach (var (job, key) in new[] { (SttJob.Dictation, "Engines_JobDictation"), (SttJob.DictationTranslation, "Engines_JobDictationTranslation") })
        {
            var box = new CheckBox { Content = s[key] };
            boxes.Add((job, box));
            panel.Children.Add(box);
        }

        // DECISIONS 11: Windows dialog order, primary (Apply) on the left.
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = s.Format("Engines_UseByDefault", "ElevenLabs"),
            Content = panel,
            PrimaryButtonText = s["Engines_Apply"],
            CloseButtonText = s["Engines_NotNow"],
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        foreach (var (job, box) in boxes.Where(b => b.Box.IsChecked == true))
        {
            var model = job == SttJob.Dictation ? ElevenLabsProvider.RealtimeModelId : ElevenLabsProvider.BatchModelId;
            engines.Modes.SetSelection(new JobProviderSelection(MeetingEngineIds.ElevenLabs, model), job);
        }
    }

    private StackPanel KeySection()
    {
        if (keyState is null)
        {
            keyState = new KeyPopupState(engines.Keys, engines.Account, engines.Modes);
            _ = RunKeyAsync(keyState.RefreshAsync());
        }

        var state = keyState;
        var section = new StackPanel();
        AutomationProperties.SetAutomationId(section, "providers.key");
        section.Children.Add(GroupHeading("ElevenLabs", first: true));
        section.Children.Add(new SettingsRow { Title = s["Engines_KeySaved"], Caption = s["Engines_KeyBilling"] });

        var usage = new SettingsRow { Title = s["Engines_UsedThisMonth"] };
        usage.Controls.Add(Meta(UsageText(state.Usage), wrap: false));
        section.Children.Add(usage);

        var key = new SettingsRow { Title = s["Engines_Key"] };
        if (state.IsReplacing)
        {
            var field = new PasswordBox { PlaceholderText = s["Engines_KeyPlaceholder"], MinWidth = 260 };
            AutomationProperties.SetName(field, s["Engines_KeyFieldName"]);
            var save = new Button { Content = s["Engines_Save"], Style = Style("BrandAccentButtonStyle"), IsEnabled = false };
            field.PasswordChanged += (_, _) =>
            {
                state.Replacement = field.Password;
                save.IsEnabled = state.CanSaveReplacement;
            };
            save.Click += (_, _) => _ = RunKeyAsync(state.SaveReplacementAsync());
            var cancel = new Button { Content = s["Engines_Cancel"], Style = Style("ChipButtonStyle") };
            cancel.Click += (_, _) =>
            {
                state.CancelReplace();
                Build();
            };
            key.Controls.Add(field);
            key.Controls.Add(save);
            key.Controls.Add(cancel);
        }
        else
        {
            key.Controls.Add(new TextBlock { Text = state.MaskedKey ?? string.Empty, Style = Style("BodyTextStyle"), FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center });
            var replace = new Button { Content = s["Engines_Replace"], Style = Style("ChipButtonStyle") };
            AutomationProperties.SetAutomationId(replace, "providers.key.replace");
            replace.Click += (_, _) =>
            {
                state.BeginReplace();
                Build();
            };
            key.Controls.Add(replace);
        }

        section.Children.Add(key);

        var connection = new SettingsRow { Title = s["Engines_Connection"], Caption = ConnectionDetail(state.Connection) };
        connection.Controls.Add(Meta(ConnectionText(state.Connection), wrap: false));
        var test = new Button { Content = s["Engines_Test"], Style = Style("ChipButtonStyle"), IsEnabled = state.Connection.Kind != KeyConnectionKind.Testing };
        AutomationProperties.SetAutomationId(test, "providers.key.test");
        test.Click += (_, _) => _ = RunKeyAsync(state.TestAsync());
        connection.Controls.Add(test);
        section.Children.Add(connection);

        var remove = new SettingsRow { Title = s["Engines_Remove"], ShowsHairline = false };
        var removeButton = new Button { Content = s[state.RemoveArmed ? "Engines_RemoveTheKey" : "Engines_Remove"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(removeButton, "providers.key.remove");
        removeButton.Click += (_, _) =>
        {
            if (state.RemoveArmed)
            {
                state.ConfirmRemove();
                keyState = null;
            }
            else
            {
                state.ArmRemove();
            }

            Build();
        };
        remove.Controls.Add(removeButton);
        if (state.RemoveArmed)
        {
            var keep = new Button { Content = s["Engines_Keep"], Style = Style("ChipButtonStyle") };
            keep.Click += (_, _) =>
            {
                state.Keep();
                Build();
            };
            remove.Controls.Add(keep);
        }

        section.Children.Add(remove);
        return section;
    }

    private async Task RunKeyAsync(Task work)
    {
        Build();
        await work.ConfigureAwait(true);
        Build();
    }

    private string UsageText(KeyUsage usage) => usage.Kind switch
    {
        KeyUsageKind.Loading => "…",
        KeyUsageKind.Unavailable => s["Engines_UsageUnavailable"],
        _ when usage.Usage is { CreditsLimit: > 0 } u => s.Format("Engines_CreditsOf", u.CreditsUsed.ToString("N0", CultureInfo.CurrentCulture), u.CreditsLimit.ToString("N0", CultureInfo.CurrentCulture)),
        _ => s.Format("Engines_Credits", (usage.Usage?.CreditsUsed ?? 0).ToString("N0", CultureInfo.CurrentCulture)),
    };

    private string ConnectionText(KeyConnection connection) => s[connection.Kind switch
    {
        KeyConnectionKind.NotTested => "Engines_NotTested",
        KeyConnectionKind.Testing => "Engines_Testing",
        KeyConnectionKind.Works => "Engines_Works",
        _ => connection.Error switch
        {
            ElevenLabsErrorKind.InvalidKey => "Engines_InvalidKey",
            ElevenLabsErrorKind.MissingPermission => "Engines_MissingPermission",
            ElevenLabsErrorKind.TermsNotAccepted => "Engines_TermsNotAccepted",
            ElevenLabsErrorKind.Network => "Engines_NetworkError",
            _ => "Engines_TestFailed",
        },
    }];

    private string? ConnectionDetail(KeyConnection connection) => connection.Kind != KeyConnectionKind.Failed ? null : connection.Error switch
    {
        ElevenLabsErrorKind.InvalidKey => s["Engines_KeyRejected"],
        ElevenLabsErrorKind.MissingPermission => s["Engines_DetailMissingPermission"],
        ElevenLabsErrorKind.TermsNotAccepted => s["Engines_DetailTerms"],
        ElevenLabsErrorKind.Network => s["Engines_DetailNetwork"],
        _ => null,
    };
}
