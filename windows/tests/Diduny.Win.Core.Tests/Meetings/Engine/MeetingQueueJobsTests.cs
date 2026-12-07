using System.Collections.Concurrent;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Meetings.Engine;

// P9 jobs (spec 14 section 12): the meeting queue's Diduny Cloud runs on the jobs client, and a journalled job id
// resumes after a restart. Mac counterpart: RecordingQueueService.transcribeViaJobs and resumeInterrupted (no Swift test).
public sealed class MeetingQueueJobsTests : LibraryTestBase
{
    private static readonly GeneratedTranscript Done = new(
        "[00:00] Speaker 1: Добрий день.",
        [new TimedTranscriptSegment { StartMilliseconds = 0, EndMilliseconds = 1400, Speaker = "1", Text = "Добрий день." }]);

    private readonly RecordingsLibrary library;
    private readonly FakeJobs jobs = new();
    private int runnerCloudCalls;

    public MeetingQueueJobsTests()
    {
        library = new RecordingsLibrary(Paths, Options());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QueueJournal Journal => new(Paths.ProcessingQueueFile);

    [Fact]
    public async Task A_cloud_meeting_is_uploaded_once_and_its_job_id_is_journalled_during_the_wait()
    {
        var id = await MeetingAsync();
        var hold = new TaskCompletionSource<GeneratedTranscript>(TaskCreationOptions.RunContinuationsAsynchronously);
        jobs.Upload = (_, submitted) =>
        {
            submitted("job-1");
            return hold.Task;
        };
        var queue = Queue();

        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)));
        await UntilAsync(() => queue.JournalEntries() is [{ CloudJobId: "job-1" }]);
        Assert.Equal("job-1", Assert.Single(Journal.Load()).CloudJobId);
        Assert.Equal(QueueJournalEntry.QueueAction.TranscribeDiarize, Assert.Single(Journal.Load()).Action);

        hold.SetResult(Done);
        await UntilIdleAsync(queue);

        var saved = Saved(id);
        Assert.Equal(ProcessingStatus.Transcribed, saved.Status);
        Assert.Equal(Done.Text, saved.TranscriptionText);
        Assert.Equal("1", Assert.Single(saved.TranscriptSegments!).Speaker);
        Assert.Equal([true], jobs.Uploads.Select(u => u.Diarize));
        Assert.Empty(jobs.Resumes);
        Assert.Equal(0, runnerCloudCalls);
        Assert.Empty(Journal.Load());
    }

    [Fact]
    public async Task A_journalled_job_id_resumes_after_a_restart_with_no_second_upload()
    {
        var id = await MeetingAsync();
        Journal.Save([new QueueJournalEntry { RecordingId = id, Action = QueueJournalEntry.QueueAction.TranscribeDiarize, CloudJobId = "job-1" }]);
        jobs.Resume = _ => Task.FromResult(Done);

        var queue = Queue();
        Assert.Equal(1, queue.ResumeInterrupted());
        await UntilIdleAsync(queue);

        Assert.Equal(["job-1"], jobs.Resumes);
        Assert.Empty(jobs.Uploads);
        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
        Assert.Equal(Done.Text, Saved(id).TranscriptionText);
        Assert.Empty(Journal.Load());
    }

    [Fact]
    public async Task A_gone_job_uploads_again_and_journals_the_new_id()
    {
        var id = await MeetingAsync();
        Journal.Save([new QueueJournalEntry { RecordingId = id, Action = QueueJournalEntry.QueueAction.TranscribeDiarize, CloudJobId = "job-1" }]);
        jobs.Resume = _ => throw new JobGoneException(404);
        var hold = new TaskCompletionSource<GeneratedTranscript>(TaskCreationOptions.RunContinuationsAsynchronously);
        jobs.Upload = (_, submitted) =>
        {
            submitted("job-2");
            return hold.Task;
        };

        var queue = Queue();
        queue.ResumeInterrupted();
        await UntilAsync(() => queue.JournalEntries() is [{ CloudJobId: "job-2" }]);
        Assert.Equal("job-2", Assert.Single(Journal.Load()).CloudJobId);
        hold.SetResult(Done);
        await UntilIdleAsync(queue);

        Assert.Equal(["job-1"], jobs.Resumes);
        Assert.Single(jobs.Uploads);
        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
        Assert.Empty(Journal.Load());
    }

    [Fact]
    public async Task An_interrupted_wait_keeps_the_job_for_the_next_launch()
    {
        var id = await MeetingAsync();
        jobs.Upload = (_, submitted) =>
        {
            submitted("job-1");
            return Task.FromException<GeneratedTranscript>(new JobWaitInterruptedException(JobWaitInterruption.Unreachable));
        };
        var first = Queue();
        first.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize));
        await UntilIdleAsync(first);

        Assert.Equal(ProcessingStatus.Failed, Saved(id).Status);
        Assert.Equal(JobMessageKeys.Unreachable, Saved(id).ErrorMessage);
        Assert.Equal("job-1", Assert.Single(Journal.Load()).CloudJobId);

        // Next launch: the same job is picked up, nothing is uploaded again.
        jobs.Resume = _ => Task.FromResult(Done);
        var second = Queue();
        Assert.Equal(1, second.ResumeInterrupted());
        await UntilIdleAsync(second);

        Assert.Single(jobs.Uploads);
        Assert.Equal(["job-1"], jobs.Resumes);
        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
        Assert.Empty(Journal.Load());
    }

    [Fact]
    public async Task Transcribe_again_after_an_interrupted_wait_picks_up_the_same_job()
    {
        var id = await MeetingAsync();
        jobs.Upload = (_, submitted) =>
        {
            submitted("job-1");
            return Task.FromException<GeneratedTranscript>(new TimeoutException());
        };
        var queue = Queue();
        queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize));
        await UntilIdleAsync(queue);
        Assert.Equal(ProcessingStatus.Failed, Saved(id).Status);

        jobs.Resume = _ => Task.FromResult(Done);
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)));
        await UntilIdleAsync(queue);

        Assert.Single(jobs.Uploads);
        Assert.Equal(["job-1"], jobs.Resumes);
        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
    }

    [Fact]
    public async Task A_failed_job_is_not_resumed()
    {
        var id = await MeetingAsync();
        jobs.Upload = (_, submitted) =>
        {
            submitted("job-1");
            return Task.FromException<GeneratedTranscript>(new TranscriptionException(TranscriptionError.ApiError));
        };
        var queue = Queue();
        queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize));
        await UntilIdleAsync(queue);

        Assert.Equal(ProcessingStatus.Failed, Saved(id).Status);
        Assert.Empty(Journal.Load());
    }

    [Fact]
    public async Task Engines_on_this_PC_never_go_to_the_jobs_client()
    {
        var id = await MeetingAsync();
        var queue = Queue();
        queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.Transcribe) { EngineOverride = MeetingEngineIds.Whisper, SpeakerLabels = false });
        await UntilIdleAsync(queue);

        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
        Assert.Empty(jobs.Uploads);
        Assert.Empty(jobs.Resumes);
    }

    private MeetingTranscriptionQueue Queue() => new(new MeetingQueueDependencies
    {
        Library = library,
        Runner = new MeetingQueueEngineRunner(
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref runnerCloudCalls);
                return Task.FromResult(MeetingRunTranscript.Of("runner cloud"));
            },
            (_, _, _, _) => Task.FromResult(MeetingRunTranscript.Of("whisper text"))),
        HasSession = () => true,
        LocalModelIsAvailable = _ => true,
        Journal = Journal,
        WorkDirectory = Path.Combine(Root, "work"),
        CloudJobs = jobs,
    });

    private async Task<Guid> MeetingAsync()
    {
        await library.LoadAsync(Ct);
        var wav = WavSlice.WavFile(new short[16_000 * 2]);
        return (await library.AddAsync(wav, new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 2 }, forceSave: true))!.Value;
    }

    private Recording Saved(Guid id) => library.Items.Single(r => r.Id == id);

    private static async Task UntilAsync(Func<bool> condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(10, Ct);
        }

        Assert.True(condition(), $"line {line}");
    }

    private static async Task UntilIdleAsync(MeetingTranscriptionQueue queue)
    {
        await UntilAsync(() => queue.IsIdle);

        // The row update after the run is written on the thread pool too.
        await Task.Delay(50, Ct);
    }

    private sealed class FakeJobs : IMeetingCloudJobs
    {
        public ConcurrentQueue<(string Path, bool Diarize)> Uploads { get; } = new();

        public ConcurrentQueue<string> Resumes { get; } = new();

        public Func<string, Action<string>, Task<GeneratedTranscript>> Upload { get; set; } = (_, _) => Task.FromResult(Done);

        public Func<string, Task<GeneratedTranscript>> Resume { get; set; } = _ => throw new JobGoneException(404);

        public Task<GeneratedTranscript> TranscribeAsync(
            string audioPath,
            bool diarize,
            IReadOnlyList<string> hints,
            Diduny.Win.Core.Calendar.CalendarMeeting? calendarMeeting,
            Action<string> onSubmitted,
            CancellationToken cancellationToken)
        {
            Uploads.Enqueue((audioPath, diarize));
            return Upload(audioPath, onSubmitted);
        }

        public Task<GeneratedTranscript> ResumeAsync(string jobId, bool diarize, CancellationToken cancellationToken)
        {
            Resumes.Enqueue(jobId);
            return Resume(jobId);
        }
    }
}
