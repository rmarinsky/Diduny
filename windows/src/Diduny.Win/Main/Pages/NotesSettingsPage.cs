using System.Globalization;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Notes;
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
/// P7 E. Port of: NotesSettingsView (Diduny/Features/Notes/NotesSettingsView.swift), spec 12 section 11.3: Who writes
/// the notes, When, What the notes contain, Checking the notes (with Test run and Earlier recordings). Every change is
/// written at once.
/// <para>Embedded (the Meetings page Notes tab, Stream A): no page title. Standalone: "Notes settings" with a back button
/// to Notes.</para>
/// <para>OPEN-QUESTION Q61: Claude Code, Codex and Gemini CLI show "Not available on Windows yet." (spike:
/// docs/windows-handoff/p7-notes-cli-spike.md). OPEN-QUESTION Q60: the own API key rows (Anthropic, OpenAI, other
/// address) call the vendor directly; the key is in Credential Manager.</para>
/// </summary>
public sealed partial class NotesSettingsPage : UserControl
{
    private readonly NotesComposition notes;
    private readonly bool embedded;
    private readonly DispatcherQueue dispatcher;
    private readonly CancellationTokenSource lifetime = new();
    private NotesTemplate promptTemplate;
    private Guid? testRecordingId;
    private bool earlierMeetingsOnly = true;
    private int earlierRange = 2;
    private bool earlierOldestFirst;
    private bool showFailed;
    private bool rebuildQueued;

    // Local server status: null while checking.
    private bool? serverRunning;
    private IReadOnlyList<LocalServerWriter.Model> serverModels = [];
    private NotesWriterKind? checkedServer;

    public NotesSettingsPage(NotesComposition notes, bool embedded = false)
    {
        this.notes = notes;
        this.embedded = embedded;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        promptTemplate = notes.Settings.NotesMeetingTemplate;
        AutomationProperties.SetName(this, notes.Text("Notes_SettingsTitle"));
        Loaded += (_, _) => notes.Service.Changed += QueueRebuild;
        Unloaded += (_, _) =>
        {
            notes.Service.Changed -= QueueRebuild;
            lifetime.Cancel();
        };
        Build();
    }

    /// <summary>The back button of the standalone page.</summary>
    public event Action? BackRequested;

    private SettingsStore Settings => notes.Settings;

    private string T(string key) => notes.Text(key);

    private void QueueRebuild() => dispatcher.TryEnqueue(() =>
    {
        if (rebuildQueued)
        {
            return;
        }

        rebuildQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            rebuildQueued = false;
            RebuildTestAndEarlier();
        });
    });

    private StackPanel? testAndEarlier;

    private void Build()
    {
        StackPanel column;
        if (embedded)
        {
            column = new StackPanel();
            Content = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        else
        {
            var (root, page) = Page(T("Notes_SettingsTitle"), T("Notes_SettingsSubtitle"), "section.notesSettings");
            var back = new Button { Style = Style("ChipButtonStyle"), Margin = new Thickness(0, 0, 0, 10) };
            var backContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            backContent.Children.Add(new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center });
            backContent.Children.Add(new TextBlock { Text = T("Section_Notes"), VerticalAlignment = VerticalAlignment.Center });
            back.Content = backContent;
            AutomationProperties.SetName(back, T("Section_Notes"));
            AutomationProperties.SetAutomationId(back, "notesSettings.back");
            back.Click += (_, _) => BackRequested?.Invoke();
            page.Children.Insert(0, back);
            column = page;
            Content = root;
        }

        AddWho(column);
        AddWhen(column);
        AddContents(column);
        AddChecking(column);
        var footnote = Meta(T("Notes_Footnote"));
        footnote.Margin = new Thickness(0, 12, 0, 0);
        column.Children.Add(footnote);
    }

    private static TextBlock Spaced(TextBlock heading)
    {
        heading.Margin = new Thickness(0, 24, 0, 8);
        return heading;
    }

    private static SettingsRow Row(string title, string? caption = null, bool hairline = true) =>
        new() { Title = title, Caption = caption, ShowsHairline = hairline };

    private static Button Picker<TValue>(string name, IEnumerable<TValue> values, TValue current, Func<TValue, string> label, Action<TValue> pick, string automationId)
        where TValue : notnull
    {
        var menu = new MenuFlyout();
        foreach (var value in values)
        {
            menu.Items.Add(MenuItem(label(value), EqualityComparer<TValue>.Default.Equals(value, current), () => pick(value)));
        }

        var field = PickerField(null, label(current), menu, name);
        field.HorizontalAlignment = HorizontalAlignment.Right;
        field.MinWidth = 180;
        AutomationProperties.SetAutomationId(field, automationId);
        return field;
    }

    /// <summary>A radio with a title and an explanation under it (Mac RadioRow).</summary>
    private static RadioButton Radio(string group, string title, string subtitle, bool isOn, bool enabled, Action pick, string automationId)
    {
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(Body(title));
        var caption = Meta(subtitle);
        content.Children.Add(caption);
        var radio = new RadioButton { GroupName = group, Content = content, IsChecked = isOn, IsEnabled = enabled, Margin = new Thickness(0, 4, 0, 4) };
        AutomationProperties.SetName(radio, title);
        AutomationProperties.SetAutomationId(radio, automationId);
        radio.Checked += (_, _) => pick();
        return radio;
    }

    // MARK: - Who writes the notes

    private void AddWho(StackPanel column)
    {
        column.Children.Add(GroupHeading(T("Notes_WhoGroup"), first: true));
        var group = Settings.NotesGroup;
        void Pick(NotesWriterGroup value)
        {
            if (Settings.NotesGroup == value)
            {
                return;
            }

            Settings.NotesGroup = value;
            Log.App.Info($"notes group={value}");
            Build();
        }

        column.Children.Add(Radio("notesGroup", T("Notes_GroupLocal"), T("Notes_GroupLocalCaption"), group == NotesWriterGroup.Local, true, () => Pick(NotesWriterGroup.Local), "notes.group.local"));
        if (group == NotesWriterGroup.Local)
        {
            column.Children.Add(Nested(LocalRows()));
        }

        column.Children.Add(Radio("notesGroup", T("Notes_GroupSubscription"), T("Notes_GroupSubscriptionCaption"), group == NotesWriterGroup.Subscription, true, () => Pick(NotesWriterGroup.Subscription), "notes.group.subscription"));
        if (group == NotesWriterGroup.Subscription)
        {
            column.Children.Add(Nested(SubscriptionRows()));
        }

        column.Children.Add(Radio("notesGroup", T("Notes_GroupCloud"), T("Notes_NotAvailableYet"), false, false, () => { }, "notes.group.cloud"));
        column.Children.Add(Radio("notesGroup", T("Notes_Writer_off"), T("Notes_GroupOffCaption"), group is NotesWriterGroup.Off or NotesWriterGroup.Cloud, true, () => Pick(NotesWriterGroup.Off), "notes.group.off"));
    }

    private static StackPanel Nested(StackPanel rows)
    {
        rows.Margin = new Thickness(28, 0, 0, 8);
        return rows;
    }

    private StackPanel LocalRows()
    {
        var rows = new StackPanel();
        var server = Settings.NotesLocalServer;
        var serverRow = Row(T("Notes_Server"));
        serverRow.Controls.Add(Picker(T("Notes_Server"), NotesKinds.LocalServers, server, notes.WriterLabel, value =>
        {
            Settings.NotesLocalServer = value;
            checkedServer = null;
            Build();
        }, "notes.local.server"));
        rows.Children.Add(serverRow);
        if (server == NotesWriterKind.OpenAICompatible)
        {
            var addressRow = Row(T("Notes_Address"));
            var address = new TextBox { Text = Settings.NotesAddress(server), Width = 240 };
            AutomationProperties.SetName(address, T("Notes_Address"));
            address.LostFocus += (_, _) =>
            {
                if (address.Text != Settings.NotesAddress(server))
                {
                    Settings.SetNotesAddress(address.Text.Trim(), server);
                    checkedServer = null;
                    Build();
                }
            };
            addressRow.Controls.Add(address);
            rows.Children.Add(addressRow);
        }

        // Status: Checking..., Running (N models), or not running with the download page.
        var status = Row(serverRunning switch
        {
            _ when checkedServer != server => T("Notes_Checking"),
            true => T("Notes_Running"),
            _ => notes.Format("Notes_NotRunning", notes.WriterLabel(server)),
        });
        if (checkedServer == server)
        {
            status.Caption = serverRunning == true
                ? serverModels.Count == 0 ? notes.Format("Notes_NoModels", notes.WriterLabel(server)) : notes.Format("Notes_ModelCount", serverModels.Count)
                : notes.Format("Notes_OpenOrInstall", notes.WriterLabel(server));
            if (serverRunning == false && server.DownloadPage() is { } page)
            {
                var open = new Button { Content = notes.Format("Notes_OpenPage", page.Host), Style = Style("ChipButtonStyle") };
                open.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(page);
                status.Controls.Add(open);
            }
        }

        var again = new Button { Content = T("Notes_CheckAgain"), Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(again, "notes.local.checkAgain");
        again.Click += (_, _) =>
        {
            checkedServer = null;
            Build();
        };
        status.Controls.Add(again);
        rows.Children.Add(status);

        if (checkedServer == server && serverRunning == true && serverModels.Count > 0)
        {
            var current = Settings.NotesModel(server);
            var size = serverModels.FirstOrDefault(m => m.Name == current)?.Size;
            var modelRow = Row(T("Notes_Model"), size is { } bytes ? notes.Format("Notes_MemoryNote", Math.Max(1, (int)Math.Round(bytes / 1e9)), (int)Math.Round(PhysicalMemoryGb())) : null);
            modelRow.Controls.Add(Picker(T("Notes_Model"), serverModels.Select(m => m.Name), current, name => ModelLabel(serverModels.First(m => m.Name == name)), name =>
            {
                Settings.SetNotesModel(name, server);
                Build();
            }, "notes.local.model"));
            rows.Children.Add(modelRow);
        }

        var note = Row(string.Empty, T("Notes_LocalNote"));
        rows.Children.Add(note);

        if (checkedServer != server)
        {
            _ = RefreshServerAsync(server);
        }

        return rows;
    }

    private static string ModelLabel(LocalServerWriter.Model model) =>
        model.Size is { } size ? string.Format(CultureInfo.InvariantCulture, "{0}, {1:0.0} GB", model.Name, size / 1e9) : model.Name;

    private static double PhysicalMemoryGb() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1_073_741_824.0;

    private async Task RefreshServerAsync(NotesWriterKind server)
    {
        try
        {
            var models = await LocalServerWriter.ModelsAsync(notes.Http, server, Settings.NotesAddress(server), lifetime.Token);
            serverModels = models;
            serverRunning = true;
            if (models.Count > 0 && models.All(m => m.Name != Settings.NotesModel(server)))
            {
                Settings.SetNotesModel(models[0].Name, server);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is NotesException or HttpRequestException or OperationCanceledException)
        {
            serverModels = [];
            serverRunning = false;
        }

        Log.App.Info($"notes server check kind={server} running={serverRunning} models={serverModels.Count}");
        checkedServer = server;
        Build();
    }

    private StackPanel SubscriptionRows()
    {
        var rows = new StackPanel();
        // OPEN-QUESTION Q61: the CLI writers are not run on Windows until their lockdown is proven.
        foreach (var kind in new[] { NotesWriterKind.ClaudeCode, NotesWriterKind.Codex, NotesWriterKind.Gemini })
        {
            rows.Children.Add(Radio("notesTool", notes.WriterLabel(kind), T("Notes_NotOnWindows"), false, false, () => { }, "notes.tool." + NotesKinds.Raw(kind)));
        }

        var selected = Settings.NotesSubscriptionTool == NotesWriterKind.ApiKey;
        rows.Children.Add(Radio("notesTool", T("Notes_Writer_apiKey"), T("Notes_ApiKeyCaption"), selected, true, () =>
        {
            Settings.NotesSubscriptionTool = NotesWriterKind.ApiKey;
            Build();
        }, "notes.tool.apiKey"));
        if (selected)
        {
            rows.Children.Add(Nested(ApiKeyRows()));
        }

        return rows;
    }

    private StackPanel ApiKeyRows()
    {
        var rows = new StackPanel();
        var provider = Settings.NotesApiProvider;
        var service = Row(T("Notes_Service"));
        service.Controls.Add(Picker(T("Notes_Service"), Enum.GetValues<NotesApiProvider>(), provider, p => p.ApiProviderLabel(T), value =>
        {
            Settings.NotesApiProvider = value;
            Build();
        }, "notes.api.service"));
        rows.Children.Add(service);
        if (provider == NotesApiProvider.Other)
        {
            var addressRow = Row(T("Notes_Address"));
            var address = new TextBox { Text = Settings.NotesApiAddress, PlaceholderText = "https://...", Width = 240 };
            AutomationProperties.SetName(address, T("Notes_Address"));
            address.LostFocus += (_, _) => Settings.NotesApiAddress = address.Text.Trim();
            addressRow.Controls.Add(address);
            rows.Children.Add(addressRow);
        }

        var hasKey = notes.ApiKey.Value is not null;
        var keyRow = Row(T("Notes_Key"), hasKey ? T("Notes_KeySaved") : T("Notes_KeyKept"));
        var key = new PasswordBox { PlaceholderText = hasKey ? T("Notes_KeySavedPlaceholder") : T("Notes_KeyPlaceholder"), Width = 220 };
        AutomationProperties.SetName(key, T("Notes_Key"));
        AutomationProperties.SetAutomationId(key, "notes.api.key");
        keyRow.Controls.Add(key);
        var action = new Button { Content = hasKey ? T("Notes_Remove") : T("Notes_Save"), Style = Style("ChipButtonStyle") };
        action.Click += (_, _) =>
        {
            if (hasKey)
            {
                notes.ApiKey.Value = null;
            }
            else if (key.Password.Length > 0)
            {
                notes.ApiKey.Value = key.Password.Trim();
            }

            Log.App.Info($"notes api key saved={notes.ApiKey.Value is not null}");
            Build();
        };
        keyRow.Controls.Add(action);
        rows.Children.Add(keyRow);

        var modelRow = Row(T("Notes_Model"));
        if (provider == NotesApiProvider.Anthropic)
        {
            modelRow.Controls.Add(Picker(T("Notes_Model"), Enum.GetValues<NotesModelTier>(), Settings.NotesTier(NotesWriterKind.ApiKey), TierLabel, tier => Settings.SetNotesTier(tier, NotesWriterKind.ApiKey), "notes.api.tier"));
        }
        else
        {
            var model = new TextBox { Text = Settings.NotesModel(NotesWriterKind.ApiKey), PlaceholderText = T("Notes_ModelName"), Width = 200 };
            AutomationProperties.SetName(model, T("Notes_ModelName"));
            model.LostFocus += (_, _) => Settings.SetNotesModel(model.Text.Trim(), NotesWriterKind.ApiKey);
            modelRow.Controls.Add(model);
        }

        rows.Children.Add(modelRow);
        return rows;
    }

    /// <summary>Port of: ModelTierPicker.label (Anthropic: Sonnet, Haiku, Opus).</summary>
    private string TierLabel(NotesModelTier tier) => T("Notes_Tier_" + NotesKinds.Raw(tier));

    // MARK: - When

    private void AddWhen(StackPanel column)
    {
        column.Children.Add(Spaced(GroupHeading(T("Notes_WhenGroup"))));
        var meeting = Row(T("Notes_MeetingTiming"));
        meeting.Controls.Add(Picker(T("Notes_MeetingTiming"), Enum.GetValues<NotesMeetingTiming>(), Settings.NotesMeetingTiming, v => T(NotesKinds.Key(v)), v => Settings.NotesMeetingTiming = v, "notes.when.meeting"));
        column.Children.Add(meeting);
        var voice = Row(T("Notes_VoiceTiming"));
        voice.Controls.Add(Picker(T("Notes_VoiceTiming"), Enum.GetValues<NotesVoiceTiming>(), Settings.NotesVoiceTiming, v => T(NotesKinds.Key(v)), v => Settings.NotesVoiceTiming = v, "notes.when.voice"));
        column.Children.Add(voice);
        column.Children.Add(SwitchRow(T("Notes_WaitForPower"), T("Notes_WaitForPowerCaption"), Settings.NotesWaitForPower, v => Settings.NotesWaitForPower = v, "notes.when.power"));
        column.Children.Add(SwitchRow(T("Notes_Notify"), null, Settings.NotesNotifyWhenReady, v => Settings.NotesNotifyWhenReady = v, "notes.when.notify"));
        column.Children.Add(Row(string.Empty, T("Notes_WhenNote"), hairline: false));
    }

    private static SettingsRow SwitchRow(string title, string? caption, bool isOn, Action<bool> changed, string automationId)
    {
        var row = Row(title, caption);
        var toggle = Switch(title, changed, () => false);
        toggle.IsOn = isOn;
        AutomationProperties.SetAutomationId(toggle, automationId);
        row.Controls.Add(toggle);
        return row;
    }

    // MARK: - What the notes contain

    private void AddContents(StackPanel column)
    {
        column.Children.Add(Spaced(GroupHeading(T("Notes_ContentsGroup"))));
        var template = Row(T("Notes_Template"), T("Notes_TemplateCaption"));
        template.Controls.Add(Picker(T("Notes_Template"), [NotesTemplate.Meeting, NotesTemplate.OneOnOne, NotesTemplate.Interview], Settings.NotesMeetingTemplate, notes.TemplateLabel, v =>
        {
            Settings.NotesMeetingTemplate = v;
            promptTemplate = v;
            Build();
        }, "notes.contents.template"));
        column.Children.Add(template);

        var sectionsRow = Row(T("Notes_Sections"));
        var boxes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var section in Enum.GetValues<NotesSection>())
        {
            var box = new CheckBox { Content = T(NotesKinds.Key(section)), IsChecked = Settings.NotesSections.Contains(section), MinWidth = 0 };
            box.Click += (_, _) =>
            {
                var set = Settings.NotesSections.ToHashSet();
                if (box.IsChecked == true)
                {
                    set.Add(section);
                }
                else
                {
                    set.Remove(section);
                }

                Settings.NotesSections = set;
            };
            boxes.Children.Add(box);
        }

        sectionsRow.Controls.Add(boxes);
        column.Children.Add(sectionsRow);

        var language = Row(T("Notes_LanguageRow"));
        language.Controls.Add(Picker(T("Notes_LanguageRow"), Enum.GetValues<NotesLanguage>(), Settings.NotesLanguage, v => T(NotesKinds.Key(v)), v => Settings.NotesLanguage = v, "notes.contents.language"));
        column.Children.Add(language);

        var length = Row(T("Notes_LengthRow"));
        var lengths = new SegmentedControl();
        lengths.SetItems(T("Notes_LengthRow"), Enum.GetValues<NotesLength>().Select(v => T(NotesKinds.Key(v))));
        lengths.SelectedIndex = (int)Settings.NotesLength;
        lengths.SelectionChanged += i => Settings.NotesLength = (NotesLength)i;
        length.Controls.Add(lengths);
        column.Children.Add(length);

        column.Children.Add(SwitchRow(T("Notes_CalendarNames"), T("Notes_CalendarNamesCaption"), Settings.NotesUseCalendarNames, v => Settings.NotesUseCalendarNames = v, "notes.contents.calendarNames"));

        var terms = Row(T("Notes_Terms"), T("Notes_TermsCaption"));
        var termsBox = new TextBox { Text = Settings.NotesTerms, Width = 260 };
        AutomationProperties.SetName(termsBox, T("Notes_Terms"));
        termsBox.LostFocus += (_, _) => Settings.NotesTerms = termsBox.Text;
        terms.Controls.Add(termsBox);
        column.Children.Add(terms);

        column.Children.Add(PromptEditor());
    }

    private StackPanel PromptEditor()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 9, 0, 9) };
        var custom = Settings.NotesCustomPrompt(promptTemplate) is not null;
        var header = Row(T("Notes_Instructions"), custom ? T("Notes_InstructionsChanged") : notes.Format("Notes_InstructionsDefault", notes.TemplateLabel(promptTemplate)), hairline: false);
        header.Controls.Add(Picker(T("Notes_Template"), Enum.GetValues<NotesTemplate>(), promptTemplate, notes.TemplateLabel, v =>
        {
            promptTemplate = v;
            Build();
        }, "notes.prompt.template"));
        panel.Children.Add(header);
        var editor = new TextBox
        {
            Text = Settings.NotesPrompt(promptTemplate),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 220,
        };
        AutomationProperties.SetName(editor, T("Notes_Instructions"));
        AutomationProperties.SetAutomationId(editor, "notes.prompt");
        var template = promptTemplate;
        editor.LostFocus += (_, _) =>
        {
            Settings.SetNotesCustomPrompt(editor.Text == NotesPrompts.DefaultPrompt(template) ? null : editor.Text, template);
        };
        panel.Children.Add(editor);
        var restore = new Button { Content = T("Notes_RestoreDefault"), Style = Style("ChipButtonStyle"), IsEnabled = custom };
        restore.Click += (_, _) =>
        {
            Settings.SetNotesCustomPrompt(null, template);
            Build();
        };
        panel.Children.Add(restore);
        return panel;
    }

    // MARK: - Checking the notes

    private void AddChecking(StackPanel column)
    {
        column.Children.Add(Spaced(GroupHeading(T("Notes_CheckingGroup"))));
        column.Children.Add(SwitchRow(T("Notes_Check"), T("Notes_CheckCaption"), Settings.NotesCheckAgainstTranscript, v => Settings.NotesCheckAgainstTranscript = v, "notes.check.transcript"));
        column.Children.Add(SwitchRow(T("Notes_ShowTimes"), T("Notes_ShowTimesCaption"), Settings.NotesShowTimes, v => Settings.NotesShowTimes = v, "notes.check.times"));
        var noOwner = Row(T("Notes_NoOwnerRow"));
        noOwner.Controls.Add(Picker(T("Notes_NoOwnerRow"), Enum.GetValues<NotesNoOwner>(), Settings.NotesNoOwner, v => T(NotesKinds.Key(v)), v => Settings.NotesNoOwner = v, "notes.check.noOwner"));
        column.Children.Add(noOwner);
        column.Children.Add(SwitchRow(T("Notes_MarkNames"), T("Notes_MarkNamesCaption"), Settings.NotesMarkUnknownNames, v => Settings.NotesMarkUnknownNames = v, "notes.check.names"));
        testAndEarlier = new StackPanel();
        column.Children.Add(testAndEarlier);
        RebuildTestAndEarlier();
    }

    private void RebuildTestAndEarlier()
    {
        if (testAndEarlier is null)
        {
            return;
        }

        testAndEarlier.Children.Clear();
        if (Settings.NotesGroup is not (NotesWriterGroup.Local or NotesWriterGroup.Subscription))
        {
            return;
        }

        AddTest(testAndEarlier);
        AddEarlier(testAndEarlier);
    }

    // MARK: Test run (port of TestRows)

    private void AddTest(StackPanel column)
    {
        var kind = Settings.NotesWriter;
        var candidates = notes.Recordings.Where(NotesTranscript.HasTranscript).OrderByDescending(r => r.CreatedAt).Take(30).ToList();
        testRecordingId ??= candidates.FirstOrDefault()?.Id;
        var row = Row(T("Notes_TestTitle"), TestStatus(kind));
        if (testRecordingId is { } id && notes.Service.IsBusy(id))
        {
            var cancel = new Button { Content = T("Notes_Cancel"), Style = Style("ChipButtonStyle") };
            cancel.Click += (_, _) => notes.Service.Cancel(id);
            row.Controls.Add(cancel);
        }
        else
        {
            var write = new Button { Content = T("Notes_TestWrite"), Style = Style("ChipButtonStyle"), IsEnabled = testRecordingId is not null && kind != NotesWriterKind.Off };
            AutomationProperties.SetAutomationId(write, "notes.test.write");
            write.Click += (_, _) =>
            {
                if (testRecordingId is { } chosen)
                {
                    notes.Service.Write(chosen, kind: kind);
                }
            };
            row.Controls.Add(write);
        }

        if (testRecordingId is { } recordingId && notes.Service.StateFor(recordingId) is null && Settings.GetNotesLastRun(kind) is { RecordingId: { } runId } && notes.Find(runId) is not null)
        {
            var open = new HyperlinkButton { Content = T("Notes_OpenTheNotes") };
            open.Click += (_, _) => notes.OpenRecording(runId);
            row.Controls.Insert(0, open);
        }

        column.Children.Add(row);
        var pick = Row(T("Notes_Recording"));
        if (candidates.Count > 0 && testRecordingId is { } current)
        {
            pick.Controls.Add(Picker(T("Notes_Recording"), candidates.Select(r => r.Id), current, rid => TestLabel(candidates.First(r => r.Id == rid)), rid =>
            {
                testRecordingId = rid;
                RebuildTestAndEarlier();
            }, "notes.test.recording"));
        }

        column.Children.Add(pick);
        column.Children.Add(Row(string.Empty, T("Notes_TestNote")));
    }

    private string TestLabel(Recording recording) =>
        notes.Format("Notes_TestLabel", notes.Title(recording), recording.CreatedAt.ToLocalTime().ToString("ddd d MMM", notes.Culture), Math.Max(1, (int)(recording.EffectiveDurationSeconds / 60)));

    private string TestStatus(NotesWriterKind kind)
    {
        var state = testRecordingId is { } id ? notes.Service.StateFor(id) : null;
        return state switch
        {
            NotesJobState.Waiting w => notes.WaitText(testRecordingId!.Value, w.Reason),
            NotesJobState.Writing { Of: > 1 } w => notes.Format("Notes_TestWritingPart", w.Part, w.Of),
            NotesJobState.Writing => T("Notes_TestWriting"),
            NotesJobState.Checking => T("Notes_TestChecking"),
            NotesJobState.Failed f => notes.ErrorText(f.Failure),
            _ => Settings.GetNotesLastRun(kind) is { } run
                ? notes.Format("Notes_LastRun", notes.Duration(run.Seconds), run.Writer, run.RecordingMinutes)
                : notes.Format("Notes_NotRunYet", notes.WriterLabel(kind)),
        };
    }

    // MARK: Earlier recordings (port of EarlierRecordingsRows)

    private DateTimeOffset? EarlierSince => earlierRange switch
    {
        0 => DateTimeOffset.Now.AddDays(-30),
        1 => DateTimeOffset.Now.AddDays(-90),
        _ => null,
    };

    private List<Recording> EarlierSelection()
    {
        var rows = notes.Service.RecordingsWithoutNotes(earlierMeetingsOnly, EarlierSince);
        return earlierOldestFirst ? rows.Reverse().ToList() : rows.ToList();
    }

    private string Estimate(NotesWriterKind kind, IReadOnlyList<Recording> selection)
    {
        if (Settings.NotesSecondsPerMinute(kind) is not { } rate)
        {
            return T("Notes_EstimateNone");
        }

        var minutes = selection.Sum(r => r.EffectiveDurationSeconds) / 60;
        return notes.Format("Notes_Estimate", notes.Duration((int)(rate * minutes)));
    }

    private void AddEarlier(StackPanel column)
    {
        column.Children.Add(Spaced(GroupHeading(T("Notes_EarlierGroup"))));
        var kind = Settings.NotesWriter;
        if (notes.Service.Backfill is { } batch)
        {
            AddProgress(column, batch);
        }
        else
        {
            var meetings = notes.Service.RecordingsWithoutNotes(meetingsOnly: true, since: null).Count;
            var all = notes.Service.RecordingsWithoutNotes(meetingsOnly: false, since: null).Count;
            column.Children.Add(Row(notes.Format("Notes_EarlierCount", meetings, all - meetings)));
            var which = Row(T("Notes_Which"));
            which.Controls.Add(Picker(T("Notes_Which"), [true, false], earlierMeetingsOnly, v => v ? notes.Format("Notes_WhichMeetings", meetings) : notes.Format("Notes_WhichAll", all), v =>
            {
                earlierMeetingsOnly = v;
                RebuildTestAndEarlier();
            }, "notes.earlier.which"));
            column.Children.Add(which);
            var from = Row(T("Notes_From"));
            from.Controls.Add(Picker(T("Notes_From"), [0, 1, 2], earlierRange, v => T(v switch { 0 => "Notes_Last30", 1 => "Notes_Last90", _ => "Notes_AllTime" }), v =>
            {
                earlierRange = v;
                RebuildTestAndEarlier();
            }, "notes.earlier.from"));
            column.Children.Add(from);
            var order = Row(T("Notes_Order"));
            order.Controls.Add(Picker(T("Notes_Order"), [false, true], earlierOldestFirst, v => T(v ? "Notes_OldestFirst" : "Notes_NewestFirst"), v =>
            {
                earlierOldestFirst = v;
                RebuildTestAndEarlier();
            }, "notes.earlier.order"));
            column.Children.Add(order);
            var selection = EarlierSelection();
            var estimate = Estimate(kind, selection);
            var start = Row(T("Notes_HowLong"), estimate);
            var write = new Button { Content = notes.Format("Notes_WriteForRecordings", selection.Count), Style = Style("BrandAccentButtonStyle"), IsEnabled = selection.Count > 0 && kind != NotesWriterKind.Off };
            AutomationProperties.SetAutomationId(write, "notes.earlier.start");
            write.Click += async (_, _) =>
            {
                if (await ConfirmAsync(notes.Format("Notes_ConfirmEarlier", selection.Count), notes.WhereText(kind) + "\n\n" + estimate + "\n\n" + T("Notes_PauseAnyTime")))
                {
                    notes.Service.StartBackfill(selection.Select(r => r.Id).ToList());
                }
            };
            start.Controls.Add(write);
            column.Children.Add(start);
        }

        column.Children.Add(Row(string.Empty, T("Notes_EarlierNote"), hairline: false));
    }

    private void AddProgress(StackPanel column, NotesBackfill batch)
    {
        var title = batch.IsFinished ? notes.Format("Notes_WrittenOf", batch.Written, batch.Total)
            : batch.Paused ? notes.Format("Notes_PausedWritten", batch.Written, batch.Total)
            : notes.Format("Notes_WrittenOf", batch.Written, batch.Total);
        var left = batch.Total - batch.Done;
        var timeLeft = batch.FinishedAt is { } end ? notes.Format("Notes_Finished", end.ToLocalTime().ToString(notes.Culture.DateTimeFormat.ShortTimePattern, notes.Culture))
            : batch.Paused || batch.Done == 0 ? notes.Format("Notes_Left", left)
            : notes.Format("Notes_AboutLeft", notes.Duration((int)((DateTimeOffset.Now - batch.StartedAt).TotalSeconds / batch.Done * left)));
        var detail = batch.PauseReason is not null ? NotesPage.BackfillPauseText(notes, batch)
            : batch.IsFinished ? T("Notes_OpenNotesToRead")
            : batch.Paused ? T("Notes_PausedByYou")
            : batch.CurrentRecordingId is { } current && notes.Find(current) is { } recording ? notes.Format("Notes_Now", notes.Title(recording))
            : T("Notes_WaitingToStart");
        var row = Row(title, detail);
        row.Controls.Add(Meta(timeLeft, wrap: false));
        column.Children.Add(row);
        column.Children.Add(new ProgressBar { Maximum = Math.Max(batch.Total, 1), Value = batch.Done, Margin = new Thickness(0, 4, 0, 8) });

        var buttons = Row(batch.Failed.Count > 0 ? notes.Format("Notes_FailedCount", batch.Failed.Count) : string.Empty);
        if (batch.Failed.Count > 0)
        {
            var toggle = new HyperlinkButton { Content = T(showFailed ? "Notes_Hide" : "Notes_ShowFailed") };
            toggle.Click += (_, _) =>
            {
                showFailed = !showFailed;
                RebuildTestAndEarlier();
            };
            buttons.Controls.Add(toggle);
        }

        foreach (var button in NotesPage.BackfillButtons(notes, batch, withRetry: true))
        {
            buttons.Controls.Add(button);
        }

        column.Children.Add(buttons);
        if (showFailed)
        {
            foreach (var (id, failure) in batch.Failed)
            {
                var name = notes.Find(id) is { } r ? notes.Title(r) : T("Notes_DeletedRecording");
                column.Children.Add(Meta(name + ": " + notes.ErrorText(failure)));
            }
        }
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        if (XamlRoot is null)
        {
            return false;
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = T("Notes_Start"),
            CloseButtonText = T("Notes_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
