using System.Net.Sockets;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Tests.Net.Jobs;

// Port of: AsyncJobWaitTests (DidunyTests/AsyncJobWaitTests.swift), 6 of 6.
/// <summary><see cref="AsyncTranscriptionJobService.WaitLoopAsync"/>: when waiting for a cloud job ends.</summary>
public sealed class AsyncJobWaitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Gone_job_is_final_on_first_poll()
    {
        var polls = 0;
        await Assert.ThrowsAsync<JobGoneException>(() => AsyncTranscriptionJobService.WaitLoopAsync(
            DateTimeOffset.MaxValue,
            () => DateTimeOffset.UtcNow,
            _ => throw new StreamDroppedException(),
            (_, _) =>
            {
                polls++;
                throw new JobGoneException(404);
            },
            Transcript,
            NoSleep,
            _ => { },
            Ct));

        Assert.Equal(1, polls);
    }

    [Fact]
    public async Task Stops_after_ten_rounds_without_an_answer()
    {
        var rounds = 0;
        var error = await Assert.ThrowsAsync<JobWaitInterruptedException>(() => AsyncTranscriptionJobService.WaitLoopAsync(
            DateTimeOffset.MaxValue,
            () => DateTimeOffset.UtcNow,
            _ => throw new StreamDroppedException(),
            (_, _) =>
            {
                rounds++;
                return Task.FromResult<JobStatusResponse?>(null);
            },
            Transcript,
            NoSleep,
            _ => { },
            Ct));

        Assert.Equal(JobWaitInterruption.Unreachable, error.Reason);
        Assert.Equal(AsyncTranscriptionJobService.MaxConsecutiveUnreachableRounds, rounds);
    }

    [Fact]
    public async Task Answer_resets_the_unreachable_count()
    {
        var round = 0;
        var result = await AsyncTranscriptionJobService.WaitLoopAsync(
            DateTimeOffset.MaxValue,
            () => DateTimeOffset.UtcNow,
            _ => throw new StreamDroppedException(),
            (_, _) =>
            {
                round++;
                return Task.FromResult(round switch
                {
                    9 => Status("processing"),
                    18 => Status("completed", "done"),
                    _ => null,
                });
            },
            Transcript,
            NoSleep,
            _ => { },
            Ct);

        Assert.Equal("done", result.Text);
    }

    /// <summary>The PC slept past the deadline: the job finished meanwhile and is still picked up.</summary>
    [Fact]
    public async Task Polls_once_more_after_the_deadline()
    {
        var result = await AsyncTranscriptionJobService.WaitLoopAsync(
            DateTimeOffset.UtcNow.AddSeconds(-1),
            () => DateTimeOffset.UtcNow,
            _ =>
            {
                Assert.Fail("no stream after the deadline");
                throw new StreamDroppedException();
            },
            (_, _) => Task.FromResult(Status("completed", "late")),
            Transcript,
            NoSleep,
            _ => { },
            Ct);

        Assert.Equal("late", result.Text);
    }

    [Fact]
    public async Task Times_out_when_the_job_is_still_running_after_the_deadline()
    {
        var error = await Assert.ThrowsAsync<JobWaitInterruptedException>(() => AsyncTranscriptionJobService.WaitLoopAsync(
            DateTimeOffset.UtcNow.AddSeconds(-1),
            () => DateTimeOffset.UtcNow,
            _ => throw new StreamDroppedException(),
            (_, _) => Task.FromResult(Status("processing")),
            Transcript,
            NoSleep,
            _ => { },
            Ct));

        Assert.Equal(JobWaitInterruption.TimedOut, error.Reason);
    }

    [Fact]
    public void Only_network_and_interrupted_waits_keep_the_job()
    {
        Assert.True(JobWaitInterruptedException.JobMayStillFinish(new TimeoutException()));
        Assert.True(JobWaitInterruptedException.JobMayStillFinish(new HttpRequestException("offline")));
        Assert.True(JobWaitInterruptedException.JobMayStillFinish(new SocketException()));
        Assert.True(JobWaitInterruptedException.JobMayStillFinish(new JobWaitInterruptedException(JobWaitInterruption.Unreachable)));
        Assert.False(JobWaitInterruptedException.JobMayStillFinish(new JobGoneException(410)));
        Assert.False(JobWaitInterruptedException.JobMayStillFinish(new TranscriptionException(TranscriptionError.ApiError)));
    }

    private static GeneratedTranscript Transcript(JobTranscriptionResult result) => new(result.Text);

    private static Task NoSleep(TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;

    private static JobStatusResponse? Status(string value, string? text = null)
    {
        var result = text is null ? string.Empty : $$""","result":{"text":"{{text}}"}""";
        return JobStatusResponse.Parse($$"""{"jobId":"j","status":"{{value}}","createdAt":"","updatedAt":""{{result}}}""");
    }

    private sealed class StreamDroppedException : Exception
    {
    }
}
