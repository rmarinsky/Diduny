using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net.Jobs;

// Contract tests of spec 07 section 6.3 on shared/api/jobs.*.json (spec 14 section 12). No Mac counterpart.
public sealed class JobsContractTests
{
    private const string Diarized = "[00:00] Speaker 1: Добрий день.\n\n[00:01] Speaker 2: Привіт.";

    private static readonly JsonObject MeetingConfig = new() { ["mode"] = "transcribe", ["enable_speaker_diarization"] = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Submit_sends_a_file_backed_multipart_and_decodes_the_submit_fixture()
    {
        var harness = new JobsHarness(_ => JobsProxyHandler.Fixture("jobs.submit.response.json"));
        var audio = JobsHarness.TempAudio(".flac");
        var progress = new List<double>();
        try
        {
            var submission = await harness.Service.SubmitJobAsync(audio, MeetingConfig, progress.Add, Ct);

            Assert.Equal(new JobSubmission("job_test_0001", "queued", "2026-12-03T10:00:00Z"), submission);
        }
        finally
        {
            File.Delete(audio);
        }

        var request = Assert.Single(harness.Handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/jobs", request.Path);
        Assert.Equal("windows", request.Platform);
        Assert.Equal("Bearer access", request.Authorization);
        Assert.StartsWith("multipart/form-data; boundary=", request.ContentType, StringComparison.Ordinal);
        Assert.Contains("name=\"audio\"; filename=\"recording.flac\"", request.BodyText, StringComparison.Ordinal);
        Assert.Contains("Content-Type: audio/flac", request.BodyText, StringComparison.Ordinal);
        Assert.Contains("""{"mode":"transcribe","enable_speaker_diarization":true}""", request.BodyText, StringComparison.Ordinal);
        Assert.Equal(1.0, progress[^1]);
    }

    [Fact]
    public async Task A_401_on_submit_refreshes_and_uploads_the_same_body_once_more()
    {
        var harness = new JobsHarness(r => r.Path switch
        {
            "/api/v1/auth/refresh" => JobsProxyHandler.Json("""{"accessToken":"new-access","accessTokenExpiresAt":2000000,"refreshToken":"new-refresh"}"""),
            _ when r.Authorization == "Bearer access" => JobsProxyHandler.Json("{}", 401),
            _ => JobsProxyHandler.Fixture("jobs.submit.response.json"),
        });
        var audio = JobsHarness.TempAudio(".wav");
        try
        {
            await harness.Service.SubmitJobAsync(audio, MeetingConfig, cancellationToken: Ct);
        }
        finally
        {
            File.Delete(audio);
        }

        var requests = harness.Handler.Requests.ToList();
        Assert.Equal(["POST /api/v1/jobs", "POST /api/v1/auth/refresh", "POST /api/v1/jobs"], harness.Handler.Paths);
        Assert.Equal(requests[0].Body, requests[2].Body);
        Assert.Equal("Bearer new-access", requests[2].Authorization);
        Assert.All(requests, r => Assert.Equal("windows", r.Platform));
    }

    [Fact]
    public async Task A_402_on_submit_is_the_usage_limit()
    {
        var harness = new JobsHarness(_ => JobsProxyHandler.Json("""{"error":"quota","usedHours":2,"limitHours":2}""", 402));
        var reached = 0;
        harness.Service.UsageLimitReached += (_, _) => reached++;
        var audio = JobsHarness.TempAudio(".flac");
        try
        {
            var error = await Assert.ThrowsAsync<UsageLimitExceededException>(() => harness.Service.SubmitJobAsync(audio, MeetingConfig, cancellationToken: Ct));
            Assert.Equal(2.0, error.LimitHours);
        }
        finally
        {
            File.Delete(audio);
        }

        Assert.Equal(1, reached);
    }

    [Fact]
    public async Task No_speech_is_an_empty_transcription_and_nothing_is_uploaded()
    {
        var harness = new JobsHarness(_ => JobsProxyHandler.Fixture("jobs.submit.response.json"), (_, _) => Task.FromResult(false));
        var audio = JobsHarness.TempAudio(".flac");
        try
        {
            var error = await Assert.ThrowsAsync<TranscriptionException>(() => harness.Service.SubmitJobAsync(audio, MeetingConfig, cancellationToken: Ct));
            Assert.Equal(TranscriptionError.EmptyTranscription, error.Error);
        }
        finally
        {
            File.Delete(audio);
        }

        Assert.Empty(harness.Handler.Requests);
    }

    [Fact]
    public async Task Silent_wav_has_no_speech_for_the_pre_check()
    {
        var silent = Diduny.Win.Core.Engines.Switch.WavSlice.WavFile(new short[16_000]);
        var audio = JobsHarness.TempAudio(".wav", silent);
        try
        {
            Assert.False(await JobAudioSpeech.HasSpeechAsync(audio, Ct));
        }
        finally
        {
            File.Delete(audio);
        }
    }

    [Fact]
    public async Task Status_fixture_decodes_with_diarized_text_and_segments()
    {
        var harness = new JobsHarness(_ => JobsProxyHandler.Fixture("jobs.status.response.json"));

        var status = await harness.Service.GetJobStatusAsync("job_test_0001", Ct);

        Assert.Equal("completed", status.Status);
        Assert.Equal(100, status.Progress);
        Assert.Null(status.Error);
        var result = Assert.IsType<JobTranscriptionResult>(status.Result);
        Assert.Equal("Speaker 1: Добрий день. Speaker 2: Привіт.", result.Text);
        Assert.Equal(2, result.Tokens.Count);
        Assert.Equal(new JobTranscriptionToken(" Привіт.", 1900, 2500, "2", "uk", 0.98), result.Tokens[1]);
        Assert.False(result.InsertsSpacesBetweenTokens);

        var transcript = result.ToGeneratedTranscript(preferSpeakerDiarization: true);
        Assert.Equal(Diarized, transcript.Text);
        Assert.Equal([0, 1900], transcript.Segments.Select(s => s.StartMilliseconds));
        Assert.Equal(["1", "2"], transcript.Segments.Select(s => s.Speaker));
        Assert.Equal(result.Text, result.ToGeneratedTranscript(preferSpeakerDiarization: false).Text);

        var request = Assert.Single(harness.Handler.Requests);
        Assert.Equal("/api/v1/jobs/job_test_0001", request.Path);
        Assert.Equal("windows", request.Platform);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    public async Task A_gone_job_is_final(int status)
    {
        var harness = new JobsHarness(_ => JobsProxyHandler.Json("""{"error":"not found"}""", status));

        var error = await Assert.ThrowsAsync<JobGoneException>(() => harness.Service.GetJobStatusAsync("job_test_0001", Ct));

        Assert.Equal(status, error.StatusCode);
        Assert.Equal(JobMessageKeys.Gone, JobMessageKeys.For(error));
    }

    [Fact]
    public async Task Event_stream_fixture_reports_progress_and_the_result()
    {
        var harness = new JobsHarness(_ => JobsProxyHandler.EventStream(JobsProxyHandler.FixtureEventStream()));
        var updates = new List<JobProgressUpdate>();

        var transcript = await harness.Service.ResumeFileDetailedAsync("job_test_0001", MeetingConfig, updates.Add, Ct);

        Assert.Equal(Diarized, transcript.Text);
        Assert.Equal([JobStatus.Processing, JobStatus.Processing, JobStatus.Finalizing], updates.Select(u => u.Status));
        Assert.Equal([null, 0.4, 0.95], updates.Select(u => u.FractionCompleted));
        var request = Assert.Single(harness.Handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/v1/jobs/job_test_0001/events", request.Path);
        Assert.Equal("text/event-stream", request.Accept);
        Assert.Equal("windows", request.Platform);
        Assert.Equal("Bearer access", request.Authorization);
    }

    [Fact]
    public async Task A_401_on_the_event_stream_refreshes_and_opens_again()
    {
        var harness = new JobsHarness(r => r.Path switch
        {
            "/api/v1/auth/refresh" => JobsProxyHandler.Json("""{"accessToken":"new-access","accessTokenExpiresAt":2000000,"refreshToken":"new-refresh"}"""),
            _ when r.Authorization == "Bearer access" => JobsProxyHandler.Json("{}", 401),
            _ => JobsProxyHandler.EventStream(JobsProxyHandler.FixtureEventStream()),
        });

        var transcript = await harness.Service.ResumeFileDetailedAsync("job_test_0001", MeetingConfig, cancellationToken: Ct);

        Assert.Equal(Diarized, transcript.Text);
        Assert.Equal(["GET /api/v1/jobs/job_test_0001/events", "POST /api/v1/auth/refresh", "GET /api/v1/jobs/job_test_0001/events"], harness.Handler.Paths);
    }

    [Fact]
    public async Task A_dropped_stream_falls_back_to_the_status_poll()
    {
        var harness = new JobsHarness(r => r.Path.EndsWith("/events", StringComparison.Ordinal)
            ? JobsProxyHandler.EventStream("event: status\ndata: processing\n\n")
            : JobsProxyHandler.Fixture("jobs.status.response.json"));

        var transcript = await harness.Service.ResumeFileDetailedAsync("job_test_0001", new JsonObject { ["mode"] = "transcribe" }, cancellationToken: Ct);

        Assert.Equal("Speaker 1: Добрий день. Speaker 2: Привіт.", transcript.Text);
        Assert.Equal(["GET /api/v1/jobs/job_test_0001/events", "GET /api/v1/jobs/job_test_0001"], harness.Handler.Paths);
    }

    [Fact]
    public async Task An_error_job_ends_the_wait_without_resume()
    {
        var harness = new JobsHarness(r => r.Path.EndsWith("/events", StringComparison.Ordinal)
            ? JobsProxyHandler.EventStream("event: error\ndata: {\"error\":\"provider failed\"}\n\n")
            : JobsProxyHandler.Json("""{"jobId":"job_test_0001","status":"error","createdAt":"","updatedAt":"","error":"provider failed"}"""));

        var error = await Assert.ThrowsAsync<TranscriptionException>(() => harness.Service.ResumeFileDetailedAsync("job_test_0001", MeetingConfig, cancellationToken: Ct));

        Assert.Equal(TranscriptionError.ApiError, error.Error);
        Assert.False(JobWaitInterruptedException.JobMayStillFinish(error));
    }

    [Fact]
    public void Parser_reads_blocks_keep_alives_and_fields_without_a_space()
    {
        var parser = new JobEventStreamParser();
        string[] lines = [": keep-alive", string.Empty, "event:status", "data:queued", string.Empty, "event: completed", "data: {\"text\":\"a\"}", "data: {\"text\":\"b\"}", string.Empty];

        var blocks = lines.Select(parser.Feed).OfType<JobStreamEvent>().ToList();

        Assert.Equal([new JobStreamEvent("status", "queued"), new JobStreamEvent("completed", "{\"text\":\"b\"}")], blocks);
    }

    [Fact]
    public void Completed_data_may_be_a_status_object_with_result_or_words()
    {
        Assert.Equal("w", AsyncTranscriptionJobService.ParseCompletedResult("""{"jobId":"j","status":"completed","result":{"text":"w"}}""").Text);

        var words = AsyncTranscriptionJobService.ParseCompletedResult("""{"words":[{"word":"Hi","start":0.5},{"word":"there","start":"0.9"}]}""");
        Assert.True(words.InsertsSpacesBetweenTokens);
        Assert.Equal("Hithere", words.Text);
        Assert.Equal([500, 900], words.Tokens.Select(t => t.StartMs));
    }

    [Fact]
    public void Speaker_diarization_flag_reads_bools_numbers_and_strings()
    {
        Assert.True(AsyncTranscriptionJobService.ShouldPreferSpeakerDiarization(new JsonObject { ["enable_speaker_diarization"] = true }));
        Assert.True(AsyncTranscriptionJobService.ShouldPreferSpeakerDiarization(new JsonObject { ["enable_speaker_diarization"] = 1 }));
        Assert.True(AsyncTranscriptionJobService.ShouldPreferSpeakerDiarization(new JsonObject { ["enable_speaker_diarization"] = " Yes " }));
        Assert.False(AsyncTranscriptionJobService.ShouldPreferSpeakerDiarization(new JsonObject { ["enable_speaker_diarization"] = "no" }));
        Assert.False(AsyncTranscriptionJobService.ShouldPreferSpeakerDiarization([]));
    }

    [Fact]
    public void Submit_fixture_parses()
    {
        Assert.Equal("job_test_0001", JobSubmission.Parse(SharedFiles.ApiFixtureBytes("jobs.submit.response.json"))?.JobId);
    }
}
