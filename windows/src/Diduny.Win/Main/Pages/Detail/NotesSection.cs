using Diduny.Win.Core.Notes;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages.Detail;

/// <summary>
/// P7 E. Port of: RecordingNotesSection (Diduny/Features/Notes/NotesViews.swift), spec 12 section 11.5: the notes
/// block of the recording detail. None, waiting, writing (part X of Y), checking, done, error with "Try again"; with no
/// note "Write notes" and the Template menu. Hidden when nobody writes notes and the recording has none. It draws itself
/// again when the queue or the store changes, while it is on screen.
/// </summary>
public sealed partial class NotesSection : UserControl
{
    private readonly NotesComposition notes;
    private readonly Guid recordingId;
    private readonly DispatcherQueue dispatcher;
    private bool queued;

    private NotesSection(NotesComposition notes, Guid recordingId)
    {
        this.notes = notes;
        this.recordingId = recordingId;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        AutomationProperties.SetAutomationId(this, "recordings.detail.notes");
        Margin = new Thickness(0, 16, 0, 0);
        Loaded += (_, _) =>
        {
            notes.Service.Changed += OnChanged;
            notes.Store.Changed += OnChanged;
            notes.Settings.Changed += OnSettingChanged;
            Build();
        };
        Unloaded += (_, _) =>
        {
            notes.Service.Changed -= OnChanged;
            notes.Store.Changed -= OnChanged;
            notes.Settings.Changed -= OnSettingChanged;
        };
        Build();
    }

    /// <summary>The block for <paramref name="recordingId"/>, or null when notes are not composed (demo, tests).</summary>
    public static NotesSection? For(Guid recordingId) =>
        NotesComposition.Current is { } notes ? new NotesSection(notes, recordingId) : null;

    private void OnSettingChanged(string key)
    {
        if (key.StartsWith("notes.", StringComparison.Ordinal))
        {
            OnChanged();
        }
    }

    private void OnChanged() => dispatcher.TryEnqueue(() =>
    {
        if (queued)
        {
            return;
        }

        queued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            queued = false;
            Build();
        });
    });

    private void Build()
    {
        var recording = notes.Find(recordingId);
        var note = notes.Store.NoteFor(recordingId);
        if (recording is null || (notes.Settings.NotesGroup == NotesWriterGroup.Off && note is null))
        {
            Content = null;
            Visibility = Visibility.Collapsed;
            return;
        }

        Visibility = Visibility.Visible;
        var title = notes.Title(recording);
        var panel = new StackPanel { Spacing = 8 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = NotesViews.Heading(notes.Text("Section_Notes"));
        heading.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(heading);
        var state = notes.Service.StateFor(recordingId);
        if (note is not null && state is null)
        {
            var actions = NotesViews.Actions(notes, note, title, XamlRoot);
            Grid.SetColumn(actions, 1);
            header.Children.Add(actions);
        }

        panel.Children.Add(header);
        switch (state)
        {
            case NotesJobState.Waiting waiting:
                panel.Children.Add(Meta(waiting.Reason is null && notes.Service.WaitingPosition(recordingId).Current is null
                    ? notes.Text("Notes_WaitingToWrite")
                    : notes.WaitText(recordingId, waiting.Reason)));
                break;
            case NotesJobState.Writing writing:
                panel.Children.Add(NotesViews.Progress(writing.Of > 1 ? notes.Format("Notes_WritingPart", writing.Part, writing.Of) : notes.Text("Notes_WritingOne")));
                break;
            case NotesJobState.Checking:
                panel.Children.Add(NotesViews.Progress(notes.Text("Notes_CheckingTranscript")));
                break;
            case NotesJobState.Failed failed:
                panel.Children.Add(NotesViews.ErrorText(notes.ErrorText(failed.Failure)));
                var again = new Button { Content = notes.Text("Notes_TryAgain"), Style = Style("ChipButtonStyle") };
                AutomationProperties.SetAutomationId(again, "notes.tryAgain");
                again.Click += (_, _) => notes.Service.Write(recordingId);
                panel.Children.Add(again);
                break;
            default:
                if (note is not null)
                {
                    panel.Children.Add(NotesViews.Body(notes, note, recording));
                }
                else if (NotesTranscript.HasTranscript(recording))
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    if (notes.Settings.NotesWriter == NotesWriterKind.Off)
                    {
                        var hint = Meta(notes.Text("Notes_Error_noWriter"));
                        hint.VerticalAlignment = VerticalAlignment.Center;
                        row.Children.Add(hint);
                        var open = new Button { Content = notes.Text("Notes_OpenSettings"), Style = Style("ChipButtonStyle") };
                        open.Click += (_, _) => notes.OpenSettings();
                        row.Children.Add(open);
                    }
                    else
                    {
                        var write = new Button { Content = notes.Text("Notes_Write"), Style = Style("BrandAccentButtonStyle") };
                        AutomationProperties.SetAutomationId(write, "notes.write");
                        write.Click += (_, _) => notes.Service.Write(recordingId);
                        row.Children.Add(write);
                        row.Children.Add(NotesViews.TemplateMenu(notes, recordingId));
                        var by = Meta(notes.Format("Notes_TemplateBy", notes.TemplateLabel(notes.Service.TemplateFor(recording)), notes.WriterLabel(notes.Settings.NotesWriter)));
                        by.VerticalAlignment = VerticalAlignment.Center;
                        row.Children.Add(by);
                    }

                    panel.Children.Add(row);
                }
                else
                {
                    panel.Children.Add(Meta(notes.Text("Notes_NeedsTranscript")));
                }

                break;
        }

        Content = panel;
    }
}
