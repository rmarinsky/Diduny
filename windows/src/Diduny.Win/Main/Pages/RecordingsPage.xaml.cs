using System.Collections.ObjectModel;
using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Recordings, v1 simple list (spec 05 section 3): newest first in one card, row play / copy / transcribe / delete,
/// recovery rows with Process recovery / Save audio only / Discard, delete through a confirm dialog to the Recycle Bin
/// (OPEN-QUESTIONS Q12), empty state. Keyboard (spec 05 section 3.4): Up/Down move, Space plays or pauses, Ctrl+C
/// copies the transcript, Delete opens the delete dialog.
/// </summary>
public sealed partial class RecordingsPage : UserControl
{
    private static readonly TimeSpan CopiedHold = TimeSpan.FromMilliseconds(1200);

    private readonly MainWindowServices services;
    private readonly ObservableCollection<RecordingRowItem> items = [];
    private readonly DispatcherQueue dispatcher;
    private readonly CultureInfo culture;
    private readonly DispatcherQueueTimer copiedTimer;
    private Guid? copiedId;
    private string dictationKey;
    private string meetingKey;

    public RecordingsPage(MainWindowServices services)
    {
        this.services = services;
        InitializeComponent();
        dispatcher = DispatcherQueue.GetForCurrentThread();
        culture = CultureInfo.GetCultureInfo(Strings.Language);
        Player = new RecordingPlayer(dispatcher);
        Player.StateChanged += RenderRows;
        copiedTimer = dispatcher.CreateTimer();
        copiedTimer.Interval = CopiedHold;
        copiedTimer.IsRepeating = false;
        copiedTimer.Tick += (_, _) =>
        {
            copiedId = null;
            RenderRows();
        };

        PageTitle.Text = Strings["Recordings_Title"];
        AutomationProperties.SetName(this, Strings["Recordings_Title"]);
        AutomationProperties.SetName(List, Strings["Recordings_Title"]);
        EmptyTitle.Text = Strings["Recordings_EmptyTitle"];
        dictationKey = Strings["Recordings_EmptyDictationKey"];
        meetingKey = Strings["Recordings_EmptyMeetingKey"];
        UpdateEmptyMessage();

        List.ItemsSource = items;
        services.Recordings.Changed += OnSourceChanged;
        SizeChanged += (_, _) => UpdateDetailWidth();
        Reload();
    }

    /// <summary>The detail pane (spec 05 section 3.8), created on first open.</summary>
    private RecordingDetailView? detail;

    /// <summary>Opens the detail pane for <paramref name="id"/> and selects its row (edge panel "Open recording").</summary>
    public void OpenDetail(Guid id)
    {
        if (items.FirstOrDefault(i => i.Id == id) is not { } item)
        {
            return;
        }

        List.SelectedItem = item;
        List.ScrollIntoView(item);
        detail ??= new RecordingDetailView(this);
        DetailHost.Child = detail;
        DetailHost.Visibility = Visibility.Visible;
        UpdateDetailWidth();
        detail.Show(item);
    }

    /// <summary>Closes the pane (Close button, Esc, the recording was deleted); focus goes back to the list.</summary>
    public void CloseDetail()
    {
        if (DetailHost.Visibility == Visibility.Collapsed)
        {
            return;
        }

        DetailHost.Visibility = Visibility.Collapsed;
        DetailHost.Child = null;
        DetailColumn.Width = new GridLength(0);
        if (List.SelectedItem is not null && List.ContainerFromItem(List.SelectedItem) is ListViewItem container)
        {
            container.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateDetailWidth()
    {
        if (DetailHost.Visibility == Visibility.Visible && XamlRoot is not null)
        {
            DetailColumn.Width = new GridLength(RecordingDetailRules.InspectorWidth(XamlRoot.Size.Width));
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecordingRowItem item)
        {
            OpenDetail(item.Id);
        }
    }

    public Localizer Strings => services.Strings;

    /// <summary>P7 D: the detail's trim, versions and chooser read <see cref="MainWindowServices.RecordingTools"/>.</summary>
    internal MainWindowServices Services => services;

    /// <summary>The one player of the list (one recording plays at a time).</summary>
    public RecordingPlayer Player { get; }

    /// <summary>
    /// The empty-state message names the current bindings (spec 05 section 3.7), for example "Right Alt" and
    /// "Ctrl+Alt+M" (UK: "правий Alt").
    /// </summary>
    public void SetShortcutHints(string dictation, string meeting)
    {
        dictationKey = dictation;
        meetingKey = meeting;
        UpdateEmptyMessage();
    }

    /// <summary>Stops playback, for example when the window hides.</summary>
    public void StopPlayback() => Player.Stop();

    private void UpdateEmptyMessage() =>
        EmptyMessage.Text = string.Format(culture, Strings["Recordings_EmptyMessage"], dictationKey, meetingKey);

    private void OnSourceChanged(object? sender, EventArgs e) => dispatcher.TryEnqueue(Reload);

    private void Reload()
    {
        var next = services.Recordings.Items;
        if (items.Count == next.Count && items.Select(i => i.Id).SequenceEqual(next.Select(i => i.Id)))
        {
            for (var i = 0; i < next.Count; i++)
            {
                if (!Equals(items[i], next[i]))
                {
                    items[i] = next[i];
                }
            }
        }
        else
        {
            var selected = (List.SelectedItem as RecordingRowItem)?.Id;
            items.Clear();
            foreach (var item in next)
            {
                items.Add(item);
            }

            if (selected is Guid id && items.FirstOrDefault(i => i.Id == id) is { } again)
            {
                List.SelectedItem = again;
            }
        }

        // A deleted recording that plays stops (spec 05 section 3.6).
        if (Player.CurrentId is Guid playing && items.All(i => i.Id != playing))
        {
            Player.Stop();
        }

        // A deleted recording that is open in the detail pane closes it (spec 05 section 3.6).
        if (detail?.ItemId is Guid open && DetailHost.Visibility == Visibility.Visible)
        {
            if (items.FirstOrDefault(i => i.Id == open) is { } current)
            {
                detail.Show(current);
            }
            else
            {
                CloseDetail();
            }
        }

        var empty = items.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ListCard.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RenderRows();
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is RecordingRowView row && args.Item is RecordingRowItem item)
        {
            row.Bind(this, item, args.ItemIndex == items.Count - 1);
        }
    }

    /// <summary>Draws the realized rows again (playback, copied state, last-row divider).</summary>
    private void RenderRows()
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (List.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: RecordingRowView row })
            {
                row.Bind(this, items[i], i == items.Count - 1);
            }
        }

        if (DetailHost.Visibility == Visibility.Visible)
        {
            detail?.Render();
        }
    }

    // MARK: - Text

    internal string TitleFor(RecordingRowItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            return item.Title;
        }

        var key = item.Kind switch
        {
            RecordingRowKind.Translation => "RowTitle_Translation",
            RecordingRowKind.Meeting => "RowTitle_Meeting",
            RecordingRowKind.MeetingTranslation => "RowTitle_MeetingTranslation",
            RecordingRowKind.FileTranscription => "RowTitle_File",
            _ => "RowTitle_Voice",
        };
        return string.Format(culture, Strings[key], RecordingRowRules.TimeRange(item, TimeZoneInfo.Local));
    }

    internal string TypeName(RecordingRowKind kind) => Strings[kind switch
    {
        RecordingRowKind.Translation => "Type_Translation",
        RecordingRowKind.Meeting => "Type_Meeting",
        RecordingRowKind.MeetingTranslation => "Type_MeetingTranslation",
        RecordingRowKind.FileTranscription => "Type_File",
        _ => "Type_Voice",
    }];

    /// <summary>"Today, HH:mm", "Yesterday", a short weekday, else a short date, in the app language's culture.</summary>
    internal string DayText(DateTimeOffset created)
    {
        var local = created.ToLocalTime().DateTime;
        return RecordingRowRules.DayKind(local, DateTime.Now) switch
        {
            RecordingDayKind.Today => string.Format(culture, Strings["Day_Today"], local.ToString("HH:mm", culture)),
            RecordingDayKind.Yesterday => Strings["Day_Yesterday"],
            RecordingDayKind.Weekday => culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek),
            _ => local.ToString("d", culture),
        };
    }

    /// <summary>Detail meta line date: medium date and short time in the app language ("7 Dec 2026, 14:05").</summary>
    internal string DateText(DateTimeOffset at) => at.ToLocalTime().ToString("d MMM yyyy, HH:mm", culture);

    internal string TimeText(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", culture);

    // MARK: - Actions

    internal bool IsCopied(Guid id) => copiedId == id;

    /// <summary>A chapter or the detail slider: play the recording from <paramref name="seconds"/>.</summary>
    internal async void PlayFrom(RecordingRowItem item, double seconds)
    {
        if (services.Recordings.AudioPath(item.Id) is string path)
        {
            await Player.PlayFromAsync(item.Id, path, seconds);
        }
    }

    /// <summary>"Save transcript as TXT…": the transcript as shown, UTF-8, the title as the file name.</summary>
    internal async Task SaveTranscriptAsync(RecordingRowItem item)
    {
        if (string.IsNullOrEmpty(item.TranscriptText) || XamlRoot is null)
        {
            return;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. TitleFor(item).Select(c => invalid.Contains(c) ? '-' : c)]);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedFileName = name,
        };
        picker.FileTypeChoices.Add("TXT", [".txt"]);
        try
        {
            if (await picker.PickSaveFileAsync() is { } result)
            {
                await File.WriteAllTextAsync(result.Path, item.TranscriptText);
                Log.Ui.Info($"transcript saved chars={item.TranscriptText.Length}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Ui.Warning($"transcript save failed {Log.Error(ex)}");
        }
    }

    internal async void TogglePlayback(RecordingRowItem item)
    {
        if (services.Recordings.AudioPath(item.Id) is not string path)
        {
            return;
        }

        await Player.ToggleAsync(item.Id, path);
    }

    internal void Copy(RecordingRowItem item)
    {
        if (string.IsNullOrEmpty(item.TranscriptText) || !services.Clipboard.SetText(item.TranscriptText))
        {
            return;
        }

        copiedId = item.Id;
        copiedTimer.Stop();
        copiedTimer.Start();
        RenderRows();
    }

    internal async Task ProcessAsync(RecordingRowItem item) => await Run(() => services.Recordings.ProcessAsync(item.Id), "process");

    internal async Task SaveAudioOnlyAsync(RecordingRowItem item) => await Run(() => services.Recordings.SaveAudioOnlyAsync(item.Id), "save audio");

    internal async Task ConfirmDiscardAsync(RecordingRowItem item)
    {
        var dialog = Dialog(Strings["Discard_Title"], new TextBlock { Text = Strings["Discard_Body"], TextWrapping = TextWrapping.Wrap }, Strings["Discard_Confirm"]);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (Player.CurrentId == item.Id)
            {
                Player.Stop();
            }

            await Run(() => services.Recordings.DiscardAsync(item.Id), "discard");
        }
    }

    /// <summary>Spec 05 section 3.6: confirm, Delete on the left, Cancel on the right and default (Enter does not delete).</summary>
    internal async Task ConfirmDeleteAsync(IReadOnlyList<RecordingRowItem> selection)
    {
        var deletable = selection.Where(RecordingRowRules.CanDelete).ToList();
        if (deletable.Count == 0)
        {
            return;
        }

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = Strings["Delete_Body"], TextWrapping = TextWrapping.Wrap });
        var list = new StackPanel { Spacing = 4 };
        foreach (var item in deletable)
        {
            list.Children.Add(new TextBlock
            {
                Text = $"{TitleFor(item)} · {DayText(item.CreatedAt)}",
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var scroller = new ScrollViewer { Content = list, MaxHeight = 220 };
        AutomationProperties.SetAutomationId(scroller, "recordings.delete.list");
        body.Children.Add(scroller);

        var dialog = Dialog(Strings["Delete_Title"], body, Strings["Delete_Confirm"]);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var ids = deletable.Select(i => i.Id).ToList();
        if (Player.CurrentId is Guid playing && ids.Contains(playing))
        {
            Player.Stop();
        }

        try
        {
            await services.Recordings.DeleteAsync(ids);
            Log.Ui.Info($"recordings deleted count={ids.Count}");
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"recordings delete failed count={ids.Count} {Log.Error(ex)}");
            var failed = Dialog(Strings["Delete_Failed"], null, null);
            failed.CloseButtonText = Strings["Dialog_OK"];
            await failed.ShowAsync();
        }
    }

    private ContentDialog Dialog(string title, object? content, string? primary)
    {
        // Spec 05 section 6.3: primary on the left, Cancel on the right; destructive actions default to Cancel.
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = content,
            CloseButtonText = Strings["Dialog_Cancel"],
            DefaultButton = ContentDialogButton.Close,
            Width = 420,
        };
        if (primary is not null)
        {
            dialog.PrimaryButtonText = primary;
        }

        return dialog;
    }

    private static async Task Run(Func<Task> action, string what)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"recording action failed action={Log.Public(what)} {Log.Error(ex)}");
        }
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (List.SelectedItem is not RecordingRowItem item)
        {
            return;
        }

        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                OpenDetail(item.Id);
                break;
            case VirtualKey.Escape when DetailHost.Visibility == Visibility.Visible:
                e.Handled = true;
                CloseDetail();
                break;
            case VirtualKey.Space:
                if (item.HasPlayableAudio)
                {
                    TogglePlayback(item);
                }

                e.Handled = true;
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                _ = ConfirmDeleteAsync([item]);
                break;
            case VirtualKey.C when ctrl:
                e.Handled = true;
                if (RecordingRowRules.PrimaryAction(item) == RecordingPrimaryAction.Copy)
                {
                    Copy(item);
                }

                break;
        }
    }
}
