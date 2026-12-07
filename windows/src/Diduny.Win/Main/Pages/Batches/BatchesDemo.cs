using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Presentation.Batches;
using Diduny.Win.Services;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Dev-only (<c>--main-demo</c>): the batch and group UI on the S3 stand-ins with demo data. Sections:
/// <c>--section=batches</c> (the Batches list and the inspector of a batch with an item in every status),
/// <c>--section=batch-composer</c> (the composer; add <c>--no-model</c> for the no-model box),
/// <c>--section=group</c> (a group row, expanded, and its inspector), <c>--section=youtube</c> (a YouTube file row with
/// its source and caption boxes). No sound, no network: the URL rules and the service are fakes.
/// </summary>
internal static class BatchesDemo
{
    public static void Use(MainWindow window, FakeRecordingsSource recordings, Localizer strings, IReadOnlyCollection<string> args, string? section)
    {
        if (window.RecordingsPage is not { } page)
        {
            return;
        }

        var culture = System.Globalization.CultureInfo.GetCultureInfo(strings.Language);
        var library = new InMemoryBatchLibrary(ids => BatchComposition.GroupName(page, culture, recordings.Items, ids));
        var service = new ScriptedFileTranscriptionBatches(library, page.DispatcherQueue);
        page.Batches = new BatchUiServices
        {
            Service = service,
            Library = library,
            RemoteMedia = new FakeBatchRemoteMedia(strings["Batch_SessionNoBrowser"], "38 MB"),
            Engines = new DemoEngines(withModel: !args.Contains("--no-model")),
            Transcribe = _ => Task.CompletedTask,
            OpenLocalModels = () => window.ShowSection(MainSection.Models),
        };

        var youtube = YouTubeRow(DateTimeOffset.Now.AddMinutes(-20));
        recordings.Add(youtube);
        var done = recordings.Items.Where(r => r.Status is RecordingRowStatus.Transcribed or RecordingRowStatus.Translated).Select(r => r.Id).ToList();
        if (done.Count >= 3)
        {
            var group = library.CreateGroup([done[1], done[2]]);
            page.ToggleGroupExpanded(group.Id);
            if (section == "group")
            {
                Later(page, () => page.ShowGroup(group.Id));
            }
        }

        var batch = service.ShowEveryStatus(
            [youtube.Id, .. done.Take(1)],
            "This video needs a signed-in browser session. Pick a browser and check access.",
            "The file could not be read.",
            "Captions were saved, but the audio could not be transcribed.");
        switch (section)
        {
            case "batches":
                Later(page, () =>
                {
                    page.ShowBatchesFilter();
                    page.ShowBatch(batch.Id);
                });
                break;
            case "batch-composer":
                Later(page, () => page.OpenBatchComposer());
                break;
            case "youtube":
                // After the page's first load and the reload of the added row.
                Later(page, () => Later(page, () => page.OpenDetail(youtube.Id)));
                break;
            default:
                break;
        }
    }

    private static void Later(RecordingsPage page, Action action) =>
        page.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => action());

    private static RecordingRowItem YouTubeRow(DateTimeOffset at)
    {
        var id = Guid.NewGuid();
        var source = new Recording
        {
            Id = id,
            CreatedAt = at,
            Type = RecordingType.FileTranscription,
            AudioFileName = "demo.flac",
            DurationSeconds = 754,
            FileSizeBytes = 0,
            Status = ProcessingStatus.Transcribed,
            RemoteSource = new RemoteMediaSourceMetadata
            {
                Provider = RemoteMediaSourceMetadata.YouTubeProvider,
                MediaId = "demoVideo01",
                CanonicalUrl = "https://www.youtube.com/watch?v=demoVideo01",
                Title = "How we plan a release week (demo video)",
                ChannelName = "Demo channel",
            },
            SourceCaptionArtifacts =
            [
                new TranscriptArtifact
                {
                    Text = "Welcome back. Today we plan the release week.\nFirst, the review on Monday.",
                    LanguageCode = "en",
                    Provenance = TranscriptArtifact.ArtifactProvenance.YoutubeAutomatic,
                },
            ],
        };
        return new RecordingRowItem(id, at, at.AddSeconds(754), RecordingRowKind.FileTranscription, RecordingRowStatus.Transcribed, 754,
            Title: "How we plan a release week (demo video)",
            TranscriptText: "Welcome back. Today we plan the release week. First, the review on Monday.",
            Source: source);
    }

    /// <summary>One Whisper model, or none (<c>--no-model</c>), with no download.</summary>
    private sealed class DemoEngines(bool withModel) : IBatchEngines
    {
        public event Action? Changed
        {
            add { }
            remove { }
        }

        public IReadOnlyList<BatchEngineOption> Options =>
            withModel ? [new BatchEngineOption(new EngineChoice(Core.Meetings.MeetingEngineIds.Whisper, "large-v3-turbo"), "Whisper Large v3 Turbo")] : [];

        public JobProviderSelection FilesDefault => new(Core.Meetings.MeetingEngineIds.Whisper, "large-v3-turbo");

        public BatchModelOffer Offer => new("large-v3-turbo", "Whisper Large v3 Turbo", "1.6 GB");

        public double? OfferProgress => null;

        public void DownloadOffer()
        {
        }
    }
}
