using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Versions;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Diduny.Win.Core.Library.Versions.TranscribeChoice;

namespace Diduny.Win.Main.Pages.Detail;

// Port of: TranscribeChooserView (Diduny/Features/RecordingsLibrary/TranscribeChooserView.swift), spec 12 section 9.3.
/// <summary>
/// "Make a transcript" / "Try again" / "Transcribe again": On this PC with a model picker, In the cloud with a service
/// picker, Speaker labels (meetings only; locally only Me / Others from a tracks file), the download a choice needs,
/// and one button. Windows: no Apple Speech, Parakeet only when it shipped (Q20), no speed numbers (nothing measured on
/// Windows), no speaker-model box (no local diarization).
/// </summary>
internal sealed class TranscribeChooserView
{
    private readonly RecordingsPage page;
    private readonly IRecordingTools tools;
    private readonly Action rerender;
    private readonly Action<TranscribeChoice.Run> run;
    private TranscribeChoice? choice;
    private Guid? choiceFor;

    public TranscribeChooserView(RecordingsPage page, IRecordingTools tools, Action rerender, Action<TranscribeChoice.Run> run)
    {
        this.page = page;
        this.tools = tools;
        this.rerender = rerender;
        this.run = run;
        if (tools.WhisperModels is { } whisper)
        {
            // The download box redraws while a model downloads.
            whisper.Changed += () => page.DispatcherQueue.TryEnqueue(() => rerender());
        }
    }

    private Localizer S => page.Strings;

    public FrameworkElement Build(Recording recording, string heading, bool isAgain, Action? onCancel)
    {
        var facts = tools.Facts(recording.Id);
        var isMeeting = recording.Type.IsMeetingLike();
        if (choice is null || choiceFor != recording.Id)
        {
            choiceFor = recording.Id;
            choice = Defaults(offersLabels: isMeeting && facts.MeAndOthersAvailable, facts);
        }

        var current = choice;
        var offersLabels = current.OffersLabels(isMeeting, facts);
        var block = new StackPanel { Spacing = 8 };
        AutomationProperties.SetAutomationId(block, "recordings.transcribe");
        var title = DetailUi.Text(heading, 14, Brush("TextBrush"), semibold: true);
        title.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        block.Children.Add(title);

        block.Children.Add(OptionRow(Place.Pc, S["Transcribe_OnThisPc"], S["Transcribe_PcCaption"], PcPicker(facts)));
        block.Children.Add(OptionRow(Place.Cloud, S["Transcribe_InTheCloud"], CloudCaption(recording), CloudPicker(facts)));
        if (offersLabels)
        {
            block.Children.Add(LabelsRow());
        }

        if (current.Note is { } note)
        {
            block.Children.Add(Caption(note == ChoiceNote.ModelChangedForLabels ? S["Transcribe_NoteModelChanged"] : S["Transcribe_NoteLabelsOff"]));
        }

        if (current.Where == Place.Pc && NeedBox(current.BlockerFor(facts)) is { } need)
        {
            block.Children.Add(need);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var go = DetailUi.Accent(
            current.Where == Place.Pc ? S["Transcribe_RunOnPc"] : DetailUi.Format(S["Transcribe_RunWith"], Name(current.Cloud)),
            "recordings.transcribe.go",
            () => run(current.RunFor(offersLabels)));
        go.IsEnabled = current.BlockerFor(facts) is null && recording.Status != ProcessingStatus.Processing;
        buttons.Children.Add(go);
        if (onCancel is not null)
        {
            buttons.Children.Add(DetailUi.Chip(S["Dialog_Cancel"], "recordings.transcribe.cancel", onCancel));
        }

        block.Children.Add(buttons);
        if (isAgain)
        {
            block.Children.Add(Caption(S["Transcribe_AddsVersion"]));
        }

        return block;
    }

    // MARK: - Rows

    private Grid OptionRow(Place place, string title, string caption, FrameworkElement field)
    {
        var selected = choice!.Where == place;
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var radio = new RadioButton { IsChecked = selected, GroupName = "transcribe.place." + GetHashCode(), MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(DetailUi.Text(title, 13, Brush("TextBrush"), semibold: true));
        text.Children.Add(DetailUi.Text(caption, 12, Brush("SecondaryTextBrush")));
        radio.Content = text;
        AutomationProperties.SetAutomationId(radio, place == Place.Pc ? "recordings.transcribe.onThisPc" : "recordings.transcribe.cloud");
        radio.Checked += (_, _) =>
        {
            if (choice!.Where != place)
            {
                choice = choice.Choose(place);
                rerender();
            }
        };
        row.Children.Add(radio);
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        return row;
    }

    private ComboBox PcPicker(TranscribeFacts facts)
    {
        var picker = new ComboBox { MinWidth = 180, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAutomationId(picker, "recordings.transcribe.model");
        AutomationProperties.SetName(picker, S["Transcribe_OnThisPc"]);
        var models = new List<PcModel>();
        if (facts.ParakeetSupported)
        {
            models.Add(PcModel.Parakeet);
        }

        models.Add(PcModel.WhisperTurbo);
        models.Add(PcModel.WhisperLarge);
        foreach (var model in models)
        {
            var state = facts.Downloaded.Contains(model) ? S["Transcribe_Downloaded"] : DetailUi.Format(S["Transcribe_NotDownloaded"], Size(model));
            var ability = CanLabelSpeakers(model) ? S["Transcribe_LabelsAbility"] : S["Transcribe_NoLabelsAbility"];
            picker.Items.Add(PickerItem(Name(model), state + ". " + ability));
        }

        picker.SelectedIndex = Math.Max(0, models.IndexOf(choice!.Pc));
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && models[picker.SelectedIndex] is var model && (model != choice!.Pc || choice.Where != Place.Pc))
            {
                choice = choice.Pick(model);
                rerender();
            }
        };
        return picker;
    }

    private ComboBox CloudPicker(TranscribeFacts facts)
    {
        var picker = new ComboBox { MinWidth = 180, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAutomationId(picker, "recordings.transcribe.provider");
        AutomationProperties.SetName(picker, S["Transcribe_InTheCloud"]);
        var services = new List<CloudService> { CloudService.Diduny };
        picker.Items.Add(PickerItem(Name(CloudService.Diduny), S["Transcribe_DidunyPlan"]));
        if (facts.ElevenLabsKey)
        {
            services.Add(CloudService.ElevenLabs);
            picker.Items.Add(PickerItem(Name(CloudService.ElevenLabs), S["Transcribe_ElevenLabsKey"]));
        }

        picker.SelectedIndex = Math.Max(0, services.IndexOf(choice!.Cloud));
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && services[picker.SelectedIndex] is var service && (service != choice!.Cloud || choice.Where != Place.Cloud))
            {
                choice = choice.Pick(service);
                rerender();
            }
        };
        return picker;
    }

    private StackPanel PickerItem(string title, string subline)
    {
        var item = new StackPanel { Spacing = 0 };
        item.Children.Add(new TextBlock { Text = title, FontSize = 13 });
        item.Children.Add(new TextBlock { Text = subline, FontSize = 11, Foreground = Brush("SecondaryTextBrush") });
        AutomationProperties.SetName(item, title);
        return item;
    }

    private Grid LabelsRow()
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(DetailUi.Text(S["Transcribe_SpeakerLabels"], 13, Brush("TextBrush"), semibold: true));
        text.Children.Add(DetailUi.Text(LabelsCaption(), 12, Brush("SecondaryTextBrush")));
        row.Children.Add(text);
        var toggle = new ToggleSwitch { IsOn = choice!.Labels, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(toggle, S["Transcribe_SpeakerLabels"]);
        AutomationProperties.SetAutomationId(toggle, "recordings.transcribe.labels");
        toggle.Toggled += (_, _) =>
        {
            if (toggle.IsOn != choice!.Labels)
            {
                choice = choice.SetLabels(toggle.IsOn);
                rerender();
            }
        };
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return row;
    }

    private Border? NeedBox(Blocker? blocker)
    {
        switch (blocker)
        {
            case { Kind: BlockerKind.NotOnThisPc }:
                return DetailUi.Box(page, DetailUi.Text(S["Transcribe_ParakeetNotHere"], 13, Brush("TextBrush")));
            case { Kind: BlockerKind.Download, Model: { } model }:
                var panel = new StackPanel { Spacing = 6 };
                panel.Children.Add(DetailUi.Text(DetailUi.Format(S["Transcribe_NeedsDownload"], Name(model), Size(model)), 13, Brush("TextBrush")));
                if (Whisper(model) is { } whisper && tools.WhisperModels is { } manager)
                {
                    if (manager.IsDownloading(whisper))
                    {
                        var progress = manager.Progress(whisper) ?? 0;
                        panel.Children.Add(new ProgressBar { Maximum = 1, Value = progress, Foreground = Brush("AccentBrush") });
                        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                        line.Children.Add(DetailUi.Text(((int)(progress * 100)).ToString(System.Globalization.CultureInfo.CurrentCulture) + " %", 12, Brush("SecondaryTextBrush")));
                        var cancel = new HyperlinkButton { Content = S["Dialog_Cancel"], FontSize = 12, Padding = new Thickness(0) };
                        cancel.Click += (_, _) => manager.Cancel(whisper);
                        line.Children.Add(cancel);
                        panel.Children.Add(line);
                    }
                    else
                    {
                        var download = DetailUi.Chip(DetailUi.Format(S["Transcribe_Download"], Size(model)), "recordings.transcribe.download", () => manager.Download(whisper));
                        download.HorizontalAlignment = HorizontalAlignment.Left;
                        panel.Children.Add(download);
                    }
                }

                return DetailUi.Box(page, panel);
            default:
                return null;
        }
    }

    private TextBlock Caption(string text) => DetailUi.Text(text, 12, Brush("SecondaryTextBrush"));

    // MARK: - Text

    private string CloudCaption(Recording recording) => choice!.Cloud == CloudService.Diduny
        ? DetailUi.Format(S["Transcribe_DidunyCaption"], (int)Math.Ceiling(recording.EffectiveDurationSeconds / 60))
        : S["Transcribe_ElevenLabsCaption"];

    private string LabelsCaption()
    {
        if (choice!.Where == Place.Cloud)
        {
            return choice.Cloud == CloudService.Diduny ? S["Transcribe_LabelsDiduny"] : S["Transcribe_LabelsElevenLabs"];
        }

        // Windows: local labels are Me and Others only (the tracks file; no local diarization).
        return CanLabelSpeakers(choice.Pc) ? S["Transcribe_LabelsMeOthers"] : DetailUi.Format(S["Transcribe_LabelsCannot"], Name(choice.Pc));
    }

    private static WhisperModel? Whisper(PcModel model) => WhisperModelCatalog.Find(WhisperModelName(model));

    private static string Size(PcModel model) => Whisper(model)?.SizeDescription ?? string.Empty;

    public static string Name(PcModel model) => model switch
    {
        PcModel.Parakeet => "Parakeet V3",
        PcModel.WhisperTurbo => "Whisper Large v3 Turbo",
        _ => "Whisper Large v3",
    };

    public static string Name(CloudService service) => service == CloudService.Diduny ? "Diduny Cloud" : "ElevenLabs";

    private Brush Brush(string key) => DetailUi.Brush(page, key);
}
