using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Presentation.Batches;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// The composer's ENGINE section on the P5 Whisper models (spec 14 section 3.3). Windows has no Parakeet yet
/// (OPEN-QUESTION Q20), so the options are the downloaded Whisper models and the offer is Large v3 Turbo.
/// </summary>
public sealed class WhisperBatchEngines : IBatchEngines
{
    private readonly WhisperModelManager models;
    private readonly ModeDefaults modes;

    public WhisperBatchEngines(WhisperModelManager models, ModeDefaults modes)
    {
        this.models = models;
        this.modes = modes;
        models.Changed += () => Changed?.Invoke();
    }

    public event Action? Changed;

    public IReadOnlyList<BatchEngineOption> Options => BatchEngineOptions.Options(parakeetReady: false, models.Downloaded);

    public JobProviderSelection FilesDefault => modes.Selection(SttJob.File);

    public BatchModelOffer Offer => BatchEngineOptions.Offer(parakeetSupported: false, string.Empty);

    public double? OfferProgress => WhisperModelCatalog.Find(Offer.Id) is { } model && models.IsDownloading(model) ? models.Progress(model) ?? 0 : null;

    public void DownloadOffer()
    {
        if (WhisperModelCatalog.Find(Offer.Id) is { } model && !models.IsDownloading(model))
        {
            models.Download(model);
        }
    }
}
