using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;

namespace Diduny.Win.Core.Tests.Library.Trim;

// Spec 12 section 9.1: a trimmed recording transcribes only its selection; the temp file goes after the job (also on
// failure); the new version keeps sourceTrimRange.
public sealed class TrimmedQueueTests : LibraryTestBase
{
    private readonly RecordingsLibrary library;
    private readonly List<string> paths = [];
    private readonly List<string> exported = [];

    public TrimmedQueueTests() => library = new RecordingsLibrary(Paths, Options());

    private bool CloudFails { get; set; }

    private MeetingTranscriptionQueue Queue() => new(new MeetingQueueDependencies
    {
        Library = library,
        Runner = new MeetingQueueEngineRunner(
            (path, _, _, _) =>
            {
                lock (paths)
                {
                    paths.Add(path);
                }

                return CloudFails ? throw new IOException("boom") : Task.FromResult(MeetingRunTranscript.Of("selected"));
            },
            (_, _, path, _) => Task.FromResult(MeetingRunTranscript.Of("local"))),
        HasSession = () => true,
        WorkDirectory = Path.Combine(Root, "work"),
        TrimmedAudio = (source, range, _) =>
        {
            var path = Path.Combine(Root, $"diduny-trim-{Guid.NewGuid()}.wav");
            File.WriteAllBytes(path, [1]);
            lock (exported)
            {
                exported.Add(path);
            }

            return Task.FromResult(path);
        },
    });

    private async Task<Guid> MeetingAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var wav = WavSlice.WavFile(new short[30 * 16000]);
        return (await library.AddAsync(wav, new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 30, TranscriptionText = "full" }, forceSave: true))!.Value;
    }

    private static async Task UntilIdleAsync(MeetingTranscriptionQueue queue)
    {
        await Task.Delay(20, TestContext.Current.CancellationToken);
        for (var i = 0; i < 400 && !queue.IsIdle; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(queue.IsIdle);
    }

    [Fact]
    public async Task Trimmed_recording_sends_the_selection_and_deletes_the_temp_file()
    {
        var id = await MeetingAsync();
        var range = new AudioTrimRange { StartSeconds = 10, EndSeconds = 20 };
        Assert.True(await library.UpdateTrimRangeAsync(id, range));
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.Transcribe)));
        await UntilIdleAsync(queue);

        Assert.Equal(exported, paths);
        Assert.Single(exported);
        Assert.False(File.Exists(exported[0]));
        var recording = library.Items.Single();
        Assert.Equal("selected", recording.TranscriptionText);
        Assert.Equal(range, recording.TranscriptHistory![^1].SourceTrimRange);
        Assert.Null(recording.TranscriptHistory[0].SourceTrimRange);
    }

    [Fact]
    public async Task Temp_file_is_deleted_when_the_job_fails()
    {
        var id = await MeetingAsync();
        Assert.True(await library.UpdateTrimRangeAsync(id, new AudioTrimRange { StartSeconds = 10, EndSeconds = 20 }));
        CloudFails = true;
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.Transcribe)));
        await UntilIdleAsync(queue);

        Assert.Single(exported);
        Assert.False(File.Exists(exported[0]));
        Assert.Equal(ProcessingStatus.Failed, library.Items.Single().Status);
    }

    [Fact]
    public async Task Untrimmed_recording_sends_the_stored_file()
    {
        var id = await MeetingAsync();
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.Transcribe)));
        await UntilIdleAsync(queue);

        Assert.Empty(exported);
        Assert.Equal([library.AudioPath(library.Items.Single())], paths);
    }
}
