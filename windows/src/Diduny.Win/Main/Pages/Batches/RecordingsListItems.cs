using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>A part of an open group row, "Part N", indented under the group (spec 14 section 10.3).</summary>
public sealed record PartListRow(RecordingRowItem Row, int Number, Guid GroupId);

/// <summary>A group made with "Create group": one row with its parts (Mac <c>RecordingGroupRowView</c>).</summary>
public sealed record GroupListRow(TranscriptionBatch Group, IReadOnlyList<RecordingRowItem> Parts, bool Expanded);

/// <summary>A batch or group in the "Batches" list (spec 14 section 8.4).</summary>
public sealed record BatchListRow(TranscriptionBatch Batch, string Status);

/// <summary>Picks the row template of the Recordings list by the item's type.</summary>
public sealed partial class RecordingsListTemplateSelector : DataTemplateSelector
{
    public DataTemplate? RecordingTemplate { get; set; }

    public DataTemplate? GroupTemplate { get; set; }

    public DataTemplate? BatchTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        GroupListRow => GroupTemplate,
        BatchListRow => BatchTemplate,
        _ => RecordingTemplate,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
