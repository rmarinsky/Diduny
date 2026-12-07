using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Presentation.Batches;

/// <summary>One engine of the composer's ENGINE picker.</summary>
public sealed record BatchEngineOption(EngineChoice Choice, string Name);

/// <summary>What the no-model box offers to download: the name and its size in decimal units.</summary>
public sealed record BatchModelOffer(string Id, string Name, string Size);

// Port of: the ENGINE section of NewTranscriptionBatchPanel (Mac PR #128, spec 14 section 3.3).
public static class BatchEngineOptions
{
    public const string ParakeetName = "Parakeet V3";

    /// <summary>
    /// Parakeet V3 when it is ready (OPEN-QUESTION Q20), then each downloaded Whisper model in catalog order. No Apple
    /// Speech, no cloud (OPEN-QUESTION Q90: files run on this PC only).
    /// </summary>
    public static IReadOnlyList<BatchEngineOption> Options(bool parakeetReady, IReadOnlySet<string> downloadedWhisper)
    {
        var options = new List<BatchEngineOption>();
        if (parakeetReady)
        {
            options.Add(new BatchEngineOption(new EngineChoice(MeetingEngineIds.Parakeet), ParakeetName));
        }

        options.AddRange(WhisperModelCatalog.All
            .Where(m => downloadedWhisper.Contains(m.Name))
            .Select(m => new BatchEngineOption(new EngineChoice(MeetingEngineIds.Whisper, m.Name), m.DisplayName)));
        return options;
    }

    /// <summary>
    /// The user's pick for this batch while it is still an option, else the option that matches the Files engine in
    /// Modes (<c>sttJobDefault.file</c>), else the first option; null with no option. The pick never writes settings.
    /// </summary>
    public static EngineChoice? Selected(IReadOnlyList<BatchEngineOption> options, EngineChoice? pick, JobProviderSelection filesDefault)
    {
        if (pick is not null && options.Any(o => o.Choice == pick))
        {
            return pick;
        }

        var match = options.FirstOrDefault(o => o.Choice.EngineId == filesDefault.ProviderId
            && (filesDefault.ModelId is null || o.Choice.ModelId == filesDefault.ModelId));
        return (match ?? (options.Count > 0 ? options[0] : null))?.Choice;
    }

    /// <summary>No option: Parakeet when the PC supports it, else the recommended Whisper model (large-v3-turbo).</summary>
    public static BatchModelOffer Offer(bool parakeetSupported, string parakeetSize)
    {
        if (parakeetSupported)
        {
            return new BatchModelOffer(MeetingEngineIds.Parakeet, ParakeetName, parakeetSize);
        }

        var model = WhisperModelCatalog.Find(WhisperModelCatalog.RecommendedName)!;
        return new BatchModelOffer(model.Name, model.DisplayName, model.SizeDescription);
    }
}
