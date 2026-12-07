using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Presentation.Batches;
using Diduny.Win.Main.Pages.Batches;
using Diduny.Win.Main.Pages.Recordings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P9 S3 (spec 14 sections 2, 3, 8, 10): the Add files and links button and the file drop, the "Batches" filter (Q102:
/// an entry of P7's More filters menu), group rows with their parts, Ctrl/Shift multi-select with the selection
/// inspector, and the composer, batch, group and selection inspectors in the detail column.
/// </summary>
public sealed partial class RecordingsPage
{
    /// <summary>One line with Undo, after group, add to group and ungroup (Mac RecordingsFlash).</summary>
    private sealed record Flash(string Text, Action? Undo);

    private readonly HashSet<Guid> expandedGroups = [];
    private readonly HashSet<Guid> selectedIds = [];
    private BatchUiServices? batches;
    private bool showsBatches;
    private bool syncingSelection;
    private Guid? selectionAnchor;
    private Flash? flash;
    private bool loadErrorShown;

    /// <summary>P9: the batch service, storage, URL rules and engines; null hides the batch UI.</summary>
    internal BatchUiServices? Batches
    {
        get => batches;
        set
        {
            if (batches is not null)
            {
                batches.Service.Changed -= OnBatchesChanged;
                batches.Library.Changed -= OnBatchesChanged;
            }

            batches = value;
            if (batches is not null)
            {
                batches.Service.Changed += OnBatchesChanged;
                batches.Library.Changed += OnBatchesChanged;
            }

            AddFilesButton.Visibility = batches is null ? Visibility.Collapsed : Visibility.Visible;
            ApplyFilters();
        }
    }

    private void SetUpBatches()
    {
        // Spec 14 section 2: icon button, "Add files and links (Ctrl+Shift+B)"; the shortcut is the main window's.
        AddFilesButton.Content = new FontIcon { Glyph = BatchUi.GlyphAdd, FontSize = 12, FontFamily = BatchUi.IconFont };
        AutomationProperties.SetName(AddFilesButton, Strings["Batch_AddFilesAndLinks"]);
        ToolTipService.SetToolTip(AddFilesButton, Strings["Batch_AddFilesAndLinksTooltip"]);
        AddFilesButton.Click += (_, _) => OpenBatchComposer();
        AddFilesButton.Visibility = Visibility.Collapsed;
        BatchFiles.AttachDrop(ContentColumn, files =>
        {
            if (batches is not null)
            {
                OpenBatchComposer(files);
            }
        });
    }

    private void OnBatchesChanged() => dispatcher.TryEnqueue(() =>
    {
        if (batches?.Library.LoadErrorMessage is { } message && !loadErrorShown)
        {
            loadErrorShown = true;
            _ = ShowBatchLoadErrorAsync(message);
        }

        ApplyFilters();
        RenderInspector();
    });

    private async Task ShowBatchLoadErrorAsync(string message)
    {
        if (XamlRoot is null)
        {
            return;
        }

        var dialog = Dialog(Strings["Batch_LoadFailedTitle"], new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, null);
        dialog.CloseButtonText = Strings["Dialog_OK"];
        await dialog.ShowAsync();
    }

    // MARK: - Inspectors

    /// <summary>
    /// Spec 14 section 2 (<c>AppHost.OpenBatchComposer</c>): opens the composer in the detail column and adds
    /// <paramref name="files"/>. An open composer keeps what it has and gets the new files.
    /// </summary>
    public void OpenBatchComposer(IReadOnlyList<string>? files = null)
    {
        if (batches is null)
        {
            return;
        }

        if (DetailHost.Child is not BatchComposerView composer || DetailHost.Visibility != Visibility.Visible)
        {
            composer = new BatchComposerView(this, batches);
            ShowInspector(composer);
            composer.Loaded += (_, _) => composer.FocusName();
        }

        if (files is { Count: > 0 })
        {
            composer.AddFiles(files);
        }

        Log.Ui.Info($"batch composer opened files={files?.Count ?? 0}");
    }

    /// <summary>The batch inspector of <paramref name="id"/>; a group opens the group inspector.</summary>
    internal void ShowBatch(Guid id)
    {
        if (batches is null)
        {
            return;
        }

        if (batches.Library.Batches.FirstOrDefault(b => b.Id == id) is { IsRecordingGroup: true })
        {
            ShowGroup(id);
            return;
        }

        ShowInspector(new BatchInspectorView(this, batches, id));
    }

    // Port of: showGroup: selection ends, the group inspector opens.
    internal void ShowGroup(Guid id, bool focusTitle = false)
    {
        if (batches is null)
        {
            return;
        }

        SetSelection([]);
        ShowInspector(new GroupInspectorView(this, batches, id, focusTitle));
    }

    internal void CloseInspector() => CloseDetail();

    internal bool IsBatchOpen(Guid id) => DetailHost.Visibility == Visibility.Visible
        && DetailHost.Child is BatchInspectorView view && view.BatchId == id;

    internal bool IsGroupOpen(Guid id) => DetailHost.Visibility == Visibility.Visible
        && DetailHost.Child is GroupInspectorView view && view.GroupId == id;

    private void ShowInspector(UIElement view)
    {
        DetailHost.Child = view;
        DetailHost.Visibility = Visibility.Visible;
        UpdateDetailWidth();
        RenderRows();
        dayView?.Render();
    }

    private void RenderInspector()
    {
        if (DetailHost.Visibility != Visibility.Visible)
        {
            return;
        }

        switch (DetailHost.Child)
        {
            case BatchInspectorView view when batches?.Library.Batches.Any(b => b.Id == view.BatchId) == true:
                view.Render();
                break;
            case GroupInspectorView view when batches?.Library.Batches.Any(b => b.Id == view.GroupId) == true:
                view.Render();
                break;
            case BatchInspectorView or GroupInspectorView:
                CloseDetail();
                break;
            case SelectionInspectorView view:
                view.Render();
                break;
        }
    }

    // MARK: - Flash

    private void SetFlash(string text, Action? undo)
    {
        flash = new Flash(text, undo);
        RenderInspector();
    }

    /// <summary>Port of: RecordingsFlashRow: the text and Undo on the tint fill.</summary>
    internal UIElement? FlashRow(FrameworkElement owner)
    {
        if (flash is not { } shown)
        {
            return null;
        }

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(BatchUi.Text(shown.Text, 13, BatchUi.Brush(owner, "TextBrush")));
        if (shown.Undo is { } undo)
        {
            var link = BatchUi.Link(owner, Strings["Group_Undo"], "recordings.flash.undo", () =>
            {
                flash = null;
                undo();
                ApplyFilters();
                RenderInspector();
            });
            Grid.SetColumn(link, 1);
            row.Children.Add(link);
        }

        var box = new Border
        {
            Child = row,
            Background = BatchUi.Brush(owner, "TintBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 4, 0, 4),
        };
        AutomationProperties.SetAutomationId(box, "recordings.flash");
        return box;
    }

    // MARK: - Groups (spec 14 section 10.2)

    // Port of: groupSelected
    internal void CreateGroup(IReadOnlyList<Guid> ids)
    {
        if (batches is null || ids.Count < 2 || batches.Library.GroupAction(ids).Kind != GroupChoiceKind.Create)
        {
            return;
        }

        try
        {
            var group = batches.Library.CreateGroup(ids);
            Log.Ui.Info($"group created parts={ids.Count}");
            ShowGroup(group.Id, focusTitle: true);
            SetFlash(Format(Strings["Group_FlashGrouped"], ids.Count), () =>
            {
                try
                {
                    batches.Library.Ungroup(group.Id);
                }
                catch (Exception ex)
                {
                    Log.Ui.Warning($"group undo failed {Log.Error(ex)}");
                    _ = Message(Strings["Group_RemoveFailed"]);
                    return;
                }

                if (IsGroupOpen(group.Id))
                {
                    CloseDetail();
                }
            });
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"group create failed {Log.Error(ex)}");
            _ = Message(Strings["Group_SaveFailed"]);
        }
    }

    // Port of: addToGroup: Undo takes out only what this step added.
    internal void AddToGroup(Guid groupId, IReadOnlyList<Guid> ids)
    {
        if (batches?.Library.Batches.FirstOrDefault(b => b.Id == groupId)?.RecordingIds is not { } previous)
        {
            return;
        }

        try
        {
            batches.Library.AddToGroup(groupId, ids);
            Log.Ui.Info($"group added parts={ids.Count}");
            ShowGroup(groupId);
            SetFlash(Format(Strings["Group_FlashAdded"], ids.Count), () =>
            {
                var added = ids.Except(previous).ToHashSet();
                if (batches.Library.Batches.FirstOrDefault(b => b.Id == groupId)?.RecordingIds is not { } current)
                {
                    return;
                }

                try
                {
                    batches.Library.ReplaceRecordingIds(groupId, [.. current.Where(id => !added.Contains(id))]);
                }
                catch (Exception ex)
                {
                    Log.Ui.Warning($"group undo add failed {Log.Error(ex)}");
                    _ = Message(Strings["Group_SaveFailed"]);
                }
            });
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"group add failed {Log.Error(ex)}");
            _ = Message(Strings["Group_SaveFailed"]);
        }
    }

    // Port of: ungroup: removes the group only, never the recordings.
    internal void Ungroup(TranscriptionBatch group)
    {
        if (batches is null)
        {
            return;
        }

        try
        {
            batches.Library.Ungroup(group.Id);
            Log.Ui.Info($"group removed parts={group.RecordingIds.Count}");
            if (IsGroupOpen(group.Id))
            {
                CloseDetail();
            }

            expandedGroups.Remove(group.Id);
            SetFlash(Strings["Group_FlashUngrouped"], () => batches.Library.RestoreGroup(group));
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"group remove failed {Log.Error(ex)}");
            _ = Message(Strings["Group_RemoveFailed"]);
        }
    }

    // Port of: requestDelete(groupID:) + performDeletion: the rows, then the empty group.
    internal async Task DeleteGroupAsync(TranscriptionBatch group, IReadOnlyList<RecordingRowItem> members)
    {
        await ConfirmDeleteAsync(members);
        if (batches is null || members.Any(m => Row(m.Id) is not null))
        {
            return;
        }

        try
        {
            batches.Library.Ungroup(group.Id);
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"group remove after delete failed {Log.Error(ex)}");
            await Message(Strings["Group_DeletedGroupKept"]);
        }
    }

    /// <summary>"Transcribe all again": the normal processing queue.</summary>
    internal async Task TranscribeAsync(IReadOnlyList<Guid> ids)
    {
        if (batches?.Transcribe is { } transcribe)
        {
            await Run(() => transcribe(ids), "group transcribe");
            return;
        }

        foreach (var id in ids)
        {
            await Run(() => services.Recordings.ProcessAsync(id), "group transcribe");
        }
    }

    private Task Message(string text) => Detail.DetailUi.MessageAsync(this, text, Strings["Dialog_OK"]);

    private string Format(string format, params object[] values) => string.Format(culture, format, values);

    /// <summary>The demo: the "Batches" filter of the filter menu (Q102).</summary>
    internal void ShowBatchesFilter()
    {
        menuFilter = Core.Library.Search.RecordingsMenuFilter.Batches;
        ApplyFilters();
    }

    internal void ToggleGroupExpanded(Guid id)
    {
        if (!expandedGroups.Remove(id))
        {
            expandedGroups.Add(id);
        }

        ApplyFilters();
    }

    // MARK: - Selection (spec 14 section 10.3: Ctrl and Shift click)

    /// <summary>True while two or more recordings are selected, or the selection inspector is open.</summary>
    internal bool SelectionActive => selectedIds.Count > 1 || DetailHost.Child is SelectionInspectorView;

    internal int SelectedCount(IEnumerable<Guid> ids) => ids.Count(selectedIds.Contains);

    /// <summary>The selected recordings, oldest first (Mac selectedRecordings).</summary>
    internal List<RecordingRowItem> SelectedRows() => [.. all.Where(r => selectedIds.Contains(r.Id)).OrderBy(r => r.CreatedAt)];

    // Port of: toggleSelection(of:): all of them in the selection → out, else all in.
    internal void ToggleSelection(IReadOnlyCollection<Guid> ids)
    {
        var next = selectedIds.ToHashSet();
        if (ids.All(next.Contains))
        {
            next.ExceptWith(ids);
        }
        else
        {
            next.UnionWith(ids);
        }

        SetSelection(next);
        if (next.Count > 0 && batches is not null && DetailHost.Child is not SelectionInspectorView)
        {
            ShowInspector(new SelectionInspectorView(this, batches));
        }
    }

    internal void ClearSelection()
    {
        SetSelection([]);
        if (DetailHost.Child is SelectionInspectorView)
        {
            CloseDetail();
        }
    }

    private void SetSelection(IEnumerable<Guid> ids)
    {
        selectedIds.Clear();
        selectedIds.UnionWith(ids);
        MirrorSelection();
        if (DetailHost.Child is SelectionInspectorView view)
        {
            if (selectedIds.Count == 0)
            {
                CloseDetail();
            }
            else
            {
                view.Render();
            }
        }

        RenderRows();
    }

    /// <summary>Puts <see cref="selectedIds"/> on the visible list rows.</summary>
    private void MirrorSelection()
    {
        syncingSelection = true;
        try
        {
            if (List.SelectionMode != ListViewSelectionMode.Extended)
            {
                return;
            }

            List.SelectedItems.Clear();
            foreach (var row in items)
            {
                if (RecordingIdOf(row) is Guid id && selectedIds.Contains(id))
                {
                    List.SelectedItems.Add(row);
                }
            }
        }
        finally
        {
            syncingSelection = false;
        }
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection)
        {
            return;
        }

        // Keyboard selection (arrows, Shift+arrows, Ctrl+Space) of the Extended list.
        foreach (var removed in e.RemovedItems)
        {
            if (RecordingIdOf(removed) is Guid id)
            {
                selectedIds.Remove(id);
            }
        }

        foreach (var added in e.AddedItems)
        {
            if (RecordingIdOf(added) is Guid id)
            {
                selectedIds.Add(id);
            }
        }

        if (selectedIds.Count > 1 && batches is not null && DetailHost.Child is not SelectionInspectorView)
        {
            ShowInspector(new SelectionInspectorView(this, batches));
        }
        else if (DetailHost.Child is SelectionInspectorView view)
        {
            if (selectedIds.Count == 0)
            {
                CloseDetail();
            }
            else
            {
                view.Render();
            }
        }

        RenderRows();
    }

    /// <summary>
    /// A click with Ctrl adds or removes the row, with Shift selects the range from the last clicked row; a plain click
    /// selects only this row and opens it. Returns true when the click only changed the selection.
    /// </summary>
    private bool HandleSelectionClick(object clicked)
    {
        if (RecordingIdOf(clicked) is not Guid id || batches is null)
        {
            return false;
        }

        var keys = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        var ctrl = keys.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl)
        {
            if (selectedIds.Count == 0 && OpenId is Guid open && open != id)
            {
                selectedIds.Add(open);
            }

            selectionAnchor = id;
            ToggleSelection([id]);
            return true;
        }

        if (shift && selectionAnchor is Guid anchor)
        {
            var ids = items.Select(RecordingIdOf).OfType<Guid>().ToList();
            var from = ids.IndexOf(anchor);
            var to = ids.IndexOf(id);
            if (from >= 0 && to >= 0)
            {
                SetSelection(ids.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1));
                if (batches is not null && DetailHost.Child is not SelectionInspectorView)
                {
                    ShowInspector(new SelectionInspectorView(this, batches));
                }

                return true;
            }
        }

        selectionAnchor = id;
        if (selectedIds.Count > 0)
        {
            SetSelection([]);
        }

        return false;
    }

    private static Guid? RecordingIdOf(object row) => row switch
    {
        RecordingRowItem item => item.Id,
        PartListRow part => part.Row.Id,
        _ => null,
    };

    private static RecordingRowItem? RecordingOf(object? row) => row switch
    {
        RecordingRowItem item => item,
        PartListRow part => part.Row,
        _ => null,
    };

    // MARK: - Rows

    /// <summary>The list rows: batches under the "Batches" filter, else recordings with group rows (flat while searching).</summary>
    private List<object> ListRows(List<RecordingRowItem> matching, bool flat)
    {
        var groups = batches?.Library.Batches ?? [];
        var rows = new List<object>();
        foreach (var row in RecordingsListRows.Rows(matching, r => r.Id, r => r.CreatedAt, groups, flat))
        {
            if (row.Recording is { } recording)
            {
                rows.Add(recording);
                continue;
            }

            var expanded = expandedGroups.Contains(row.Group!.Id);
            rows.Add(new GroupListRow(row.Group, row.Parts, expanded));
            if (expanded)
            {
                for (var i = 0; i < row.Parts.Count; i++)
                {
                    rows.Add(new PartListRow(row.Parts[i], i + 1, row.Group.Id));
                }
            }
        }

        return rows;
    }

    // Port of: RecordingsLibraryView.filteredBatches (spec 14 section 8.4).
    private List<object> BatchRows()
    {
        if (batches is null)
        {
            return [];
        }

        var recordings = all.Select(RecordingRowSource.Of).ToList();
        return [.. batches.Library.Batches
            .Where(b => BatchPresentation.Matches(b, searchText, recordings, r => TypeName(r.Type)))
            .Select(b => (object)new BatchListRow(b, Strings[BatchPresentation.StatusKey(BatchPresentation.Status(b, recordings))]))];
    }

    private void BindRow(object row, FrameworkElement view, bool isLast)
    {
        switch (row, view)
        {
            case (RecordingRowItem item, RecordingRowView rowView):
                rowView.Bind(this, item, isLast);
                break;
            case (PartListRow part, RecordingRowView rowView):
                rowView.Bind(this, part.Row, isLast, Format(Strings["Group_Part"], part.Number));
                break;
            case (GroupListRow group, GroupRowView groupView):
                groupView.Bind(this, group, isLast);
                break;
            case (BatchListRow batch, BatchRowView batchView):
                batchView.Bind(this, batch, isLast);
                break;
        }
    }

    /// <summary>A click on a group or batch row opens its inspector; true when handled.</summary>
    private bool OpenListRow(object clicked)
    {
        switch (clicked)
        {
            case GroupListRow group:
                SetSelection([]);
                ShowGroup(group.Group.Id);
                return true;
            case BatchListRow batch:
                ShowBatch(batch.Batch.Id);
                return true;
            default:
                return false;
        }
    }
}
