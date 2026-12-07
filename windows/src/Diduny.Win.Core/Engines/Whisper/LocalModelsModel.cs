using System.Globalization;

namespace Diduny.Win.Core.Engines.Whisper;

// Port of: ModelDownloadState (Diduny/Features/Settings/LocalModels/ModelStores.swift)
public enum ModelDownloadKind
{
    NotDownloaded,
    Downloading,
    Failed,
    Downloaded,
}

public readonly record struct ModelDownloadState(ModelDownloadKind Kind, double Fraction = 0, WhisperDownloadError? Error = null);

/// <summary>Port of: WhisperModelStoring: what the Local models table needs from the model manager.</summary>
public interface IWhisperModelStore
{
    string SelectedModelName { get; set; }

    ModelDownloadState StateOf(WhisperModel model);

    void Download(WhisperModel model);

    void Cancel(WhisperModel model);

    void Delete(WhisperModel model);
}

/// <summary>Port of: LocalModelSize: "75 MB", "1.5 GB", invariant culture.</summary>
public static class LocalModelSize
{
    public static string Text(long bytes) => bytes >= 1_000_000_000
        ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} GB", bytes / 1_000_000_000d)
        : string.Format(CultureInfo.InvariantCulture, "{0:0} MB", bytes / 1_000_000d);
}

/// <summary>
/// Port of: LocalModelRow (Diduny/Features/Settings/LocalModels/ModelTableModel.swift), Whisper rows only:
/// Apple Speech does not exist on Windows and Parakeet is hidden (Q20).
/// </summary>
public sealed record LocalModelRow(WhisperModel Model, int CatalogueIndex)
{
    public string Id => Model.Name;

    /// <summary>"Whisper &lt;display&gt;"; engine names are not localized.</summary>
    public string Name => "Whisper " + Model.DisplayName;

    public bool IsRecommended => Model.IsRecommended;

    /// <summary>Whisper shows preview text while recording (spec 10 section 9.6).</summary>
    public bool LiveText => true;

    /// <summary>Translates into English itself, without Diduny.</summary>
    public bool TranslatesItself => Model.TranslatesToEnglish;

    public bool EnglishOnly => Model.IsEnglishOnly;

    public double Speed => Model.Speed * 10;

    public double Accuracy => Model.Accuracy * 10;

    public string SpeedText => Speed.ToString("0.0", CultureInfo.InvariantCulture);

    public string AccuracyText => Accuracy.ToString("0.0", CultureInfo.InvariantCulture);

    public string SizeText => Model.SizeDescription;

    // OPEN-QUESTION: the Mac Languages cell lists Whisper's 100 languages; Windows has no engine language list yet,
    // so a multilingual model counts as covering every language and an English-only model only "en".
    public bool Covers(string language) => !EnglishOnly || language == "en";
}

public enum LocalModelModeFilter
{
    Anything,
    LiveText,
    TranslateItself,
}

public enum LocalModelSort
{
    Speed,
    Accuracy,
}

public enum ModelActionKind
{
    Download,
    Downloading,
    Use,
    Active,
    Failed,
    AskingDelete,
}

/// <summary>Port of: ModelActionState (design-spec 4.12). <c>builtIn</c>, <c>ready</c> and <c>notOnThisMac</c> are dropped.</summary>
public readonly record struct ModelActionState(ModelActionKind Kind, int Percent = 0, WhisperDownloadError? Error = null, string? Size = null)
{
    public bool ShowsTrash => Kind is ModelActionKind.Use or ModelActionKind.Active;
}

/// <summary>Port of: LocalModelsModel: the Local models page state (filter, sort, the delete question, actions).</summary>
public sealed class LocalModelsModel(IWhisperModelStore whisper)
{
    private readonly IReadOnlyList<LocalModelRow> catalogue = [.. WhisperModelCatalog.All.Select((m, i) => new LocalModelRow(m, i))];

    public LocalModelModeFilter ModeFilter { get; set; }

    /// <summary>null = any language.</summary>
    public string? LanguageFilter { get; set; }

    public LocalModelSort Sort { get; set; }

    /// <summary>The one row asking "Delete &lt;size&gt;" / "Keep".</summary>
    public string? AskingDeleteId { get; private set; }

    /// <summary>Filtered, then sorted: recommended first, then by the value, ties in catalogue order. Rows never move on
    /// a download state change.</summary>
    public IReadOnlyList<LocalModelRow> Rows
    {
        get
        {
            Func<LocalModelRow, double> key = Sort == LocalModelSort.Speed ? r => r.Speed : r => r.Accuracy;
            return [.. catalogue.Where(Passes)
                .OrderByDescending(r => r.IsRecommended)
                .ThenByDescending(key)
                .ThenBy(r => r.CatalogueIndex)];
        }
    }

    private bool Passes(LocalModelRow row) => ModeFilter switch
    {
        LocalModelModeFilter.LiveText when !row.LiveText => false,
        LocalModelModeFilter.TranslateItself when !row.TranslatesItself => false,
        _ => LanguageFilter is not { } language || row.Covers(language),
    };

    public ModelActionState Action(LocalModelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var settled = SettledAction(row);
        return settled.ShowsTrash && AskingDeleteId == row.Id ? new ModelActionState(ModelActionKind.AskingDelete, Size: row.SizeText) : settled;
    }

    /// <summary>The cell without the delete question.</summary>
    public ModelActionState SettledAction(LocalModelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var state = whisper.StateOf(row.Model);
        return state.Kind switch
        {
            ModelDownloadKind.Downloading => new ModelActionState(ModelActionKind.Downloading, (int)Math.Floor(state.Fraction * 100)),
            ModelDownloadKind.Failed => new ModelActionState(ModelActionKind.Failed, Error: state.Error),
            ModelDownloadKind.Downloaded => new ModelActionState(whisper.SelectedModelName == row.Id ? ModelActionKind.Active : ModelActionKind.Use),
            _ => new ModelActionState(ModelActionKind.Download),
        };
    }

    public void Download(LocalModelRow row) => whisper.Download(row.Model);

    public void Cancel(LocalModelRow row) => whisper.Cancel(row.Model);

    /// <summary>Only one Whisper model is Active.</summary>
    public void Use(LocalModelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        whisper.SelectedModelName = row.Id;
    }

    public void AskToDelete(LocalModelRow row)
    {
        if (Action(row).ShowsTrash)
        {
            AskingDeleteId = row.Id;
        }
    }

    /// <summary>"Keep", Escape and leaving the page.</summary>
    public void Keep() => AskingDeleteId = null;

    /// <summary>Deleting the Active model leaves none Active; nothing is promoted.</summary>
    public void ConfirmDelete(LocalModelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (AskingDeleteId != row.Id)
        {
            return;
        }

        AskingDeleteId = null;
        whisper.Delete(row.Model);
    }
}
