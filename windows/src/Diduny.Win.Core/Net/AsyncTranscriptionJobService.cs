using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Net;

/// <summary>The resw keys of the jobs errors (spec 14 section 12).</summary>
public static class JobMessageKeys
{
    /// <summary>"The transcription server no longer has this job. Transcribe the recording again."</summary>
    public const string Gone = "Jobs_Gone";

    /// <summary>"The transcription server could not be reached. Try again to pick up the same job."</summary>
    public const string Unreachable = "Jobs_Unreachable";

    /// <summary>"The transcription is taking too long. Try again to pick up the same job."</summary>
    public const string TimedOut = "Jobs_TimedOut";

    /// <summary>The key of a jobs error; null for any other error.</summary>
    public static string? For(Exception error) => error switch
    {
        JobGoneException => Gone,
        JobWaitInterruptedException { Reason: JobWaitInterruption.Unreachable } => Unreachable,
        JobWaitInterruptedException { Reason: JobWaitInterruption.TimedOut } => TimedOut,
        _ => null,
    };
}

// Port of: JobGoneError (Diduny/Core/Services/AsyncTranscriptionJobService.swift)
/// <summary>The server no longer has the job (404/410): waiting longer cannot help; upload again.</summary>
public sealed class JobGoneException : Exception
{
    public JobGoneException()
        : this(404)
    {
    }

    public JobGoneException(int statusCode)
        : base($"Job gone ({statusCode})")
    {
        StatusCode = statusCode;
    }

    public JobGoneException(string message)
        : base(message)
    {
    }

    public JobGoneException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public static IReadOnlySet<int> StatusCodes { get; } = new HashSet<int> { 404, 410 };

    public int StatusCode { get; }
}

// Port of: JobWaitInterruptedError (Diduny/Core/Services/AsyncTranscriptionJobService.swift)
public enum JobWaitInterruption
{
    Unreachable,
    TimedOut,
}

/// <summary>Waiting stopped while the job may still finish on the server: a retry resumes the same job.</summary>
public sealed class JobWaitInterruptedException : Exception
{
    public JobWaitInterruptedException()
        : this(JobWaitInterruption.Unreachable)
    {
    }

    public JobWaitInterruptedException(JobWaitInterruption reason)
        : base($"Job wait interrupted ({reason})")
    {
        Reason = reason;
    }

    public JobWaitInterruptedException(string message)
        : base(message)
    {
    }

    public JobWaitInterruptedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public JobWaitInterruption Reason { get; }

    /// <summary>
    /// A network failure or an interrupted wait leaves the job alive; any other failure ends it. The Mac's
    /// <c>URLError</c> is <see cref="HttpRequestException"/>, <see cref="TimeoutException"/>, a socket error or a broken
    /// response stream here.
    /// </summary>
    public static bool JobMayStillFinish(Exception error) =>
        error is JobWaitInterruptedException or HttpRequestException or TimeoutException or SocketException or HttpIOException;
}

/// <summary>One event block of a job's event stream.</summary>
public sealed record JobStreamEvent(string Event, string Data);

// Port of: the line loop of AsyncTranscriptionJobService.streamJobResult (Diduny/Core/Services/AsyncTranscriptionJobService.swift)
/// <summary>
/// The SSE parser of <c>GET /api/v1/jobs/{id}/events</c>: <c>event:</c> and <c>data:</c> lines, a block ends at an
/// empty line, lines that start with <c>:</c> are keep-alive. As the Mac, a later <c>data:</c> line replaces the
/// earlier one. Windows reads <c>event:x</c> (no space) as well, as the SSE format allows.
/// </summary>
public sealed class JobEventStreamParser
{
    private string currentEvent = string.Empty;
    private string currentData = string.Empty;

    /// <summary>One line without its line break; a finished block, else null.</summary>
    public JobStreamEvent? Feed(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.StartsWith("event:", StringComparison.Ordinal))
        {
            currentEvent = FieldValue(line, "event:".Length);
        }
        else if (line.StartsWith("data:", StringComparison.Ordinal))
        {
            currentData = FieldValue(line, "data:".Length);
        }
        else if (line.Length == 0 && currentEvent.Length > 0)
        {
            var block = new JobStreamEvent(currentEvent, currentData);
            currentEvent = string.Empty;
            currentData = string.Empty;
            return block;
        }

        return null;
    }

    private static string FieldValue(string line, int start) =>
        line.Length > start && line[start] == ' ' ? line[(start + 1)..] : line[start..];
}

// Port of: AsyncTranscriptionJobService (Diduny/Core/Services/AsyncTranscriptionJobService.swift)
// Not ported: BatchUploadDiagnostics (it logs the source file name; Windows logs byte counts only) and the
// in-memory ensureSpeechDetected(Data) overload (only the file-backed submit exists).
/// <summary>
/// Cloud jobs (spec 07 section 6.3, spec 14 section 12): <c>POST /api/v1/jobs</c> with a file-backed multipart body,
/// then the event stream, with <c>GET /api/v1/jobs/{id}</c> when it drops. A job id survives a restart: the caller
/// stores it and resumes the same job (<see cref="ResumeFileDetailedAsync"/>). Never logs file names, URLs or text.
/// </summary>
public sealed class AsyncTranscriptionJobService(AuthService auth, ProxyTransport transport)
{
    /// <summary>Rounds in a row where neither the event stream nor the status poll answered before the job is given up.</summary>
    public const int MaxConsecutiveUnreachableRounds = 10;

    public const int StatusPollRetryCount = 3;

    public const long MaxAudioBytesForSpeechPrecheck = 25L * 1024 * 1024;

    /// <summary>The longest wait for one job (Mac <c>maxJobWaitSeconds</c>, the long-running session's resource timeout).</summary>
    public static readonly TimeSpan MaxJobWait = TimeSpan.FromHours(2);

    /// <summary>One request (the upload), and the longest silence on the event stream (Mac <c>timeoutIntervalForRequest</c>).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(20);

    /// <summary>"Is there speech in this file" for files up to 25 MB; false: no upload. Null: no pre-check.</summary>
    public Func<string, CancellationToken, Task<bool>>? HasSpeech { get; init; } = JobAudioSpeech.HasSpeechAsync;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The waits between rounds and between status polls (tests run them at once).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (delay, ct) => Task.Delay(delay, ct);

    /// <summary>Where the multipart body is written. Default: the temp folder.</summary>
    public string? TemporaryDirectory { get; init; }

    /// <summary>A 402 arrived; the app refreshes GET /usage/me (the Mac calls UsageService.refresh).</summary>
    public event EventHandler? UsageLimitReached;

    // MARK: - Submit Job

    /// <summary>Submits an already prepared audio file without reading it into memory. Progress is 0...1 of the body sent.</summary>
    public async Task<JobSubmission> SubmitJobAsync(
        string audioPath,
        JsonObject config,
        Action<double>? onUploadProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioPath);
        ArgumentNullException.ThrowIfNull(config);
        await EnsureSpeechDetectedAsync(audioPath, cancellationToken).ConfigureAwait(false);

        var (filename, contentType) = FileUploadMetadata(audioPath);
        var sourceSize = new FileInfo(audioPath).Length;
        var multipart = MultipartFormDataFile.Create(audioPath, filename, contentType, config, TemporaryDirectory);
        try
        {
            Log.Transcription.Info($"submitJob: file-backed audio upload, source={sourceSize} bytes, multipart={multipart.ContentLength} bytes, contentType={Log.Public(contentType)}");
            var response = await auth.PerformWithAuthAsync(
                () =>
                {
                    var content = new ProgressFileContent(multipart.FilePath, multipart.ContentLength, onUploadProgress);
                    content.Headers.ContentType = MediaTypeHeaderValue.Parse(MultipartFormDataFile.ContentType(multipart.Boundary));
                    return new HttpRequestMessage(HttpMethod.Post, transport.Url("/api/v1/jobs")) { Content = content };
                },
                RequestTimeout,
                cancellationToken).ConfigureAwait(false);
            return DecodeSubmissionResponse(response);
        }
        finally
        {
            multipart.Remove();
        }
    }

    /// <summary>The multipart file name and type by extension; anything else is sent as <c>recording.m4a</c>.</summary>
    public static (string Filename, string ContentType) FileUploadMetadata(string audioPath) =>
        Path.GetExtension(audioPath).TrimStart('.').ToLowerInvariant() switch
        {
            "flac" => ("recording.flac", "audio/flac"),
            "mp3" => ("recording.mp3", "audio/mpeg"),
            "wav" => ("recording.wav", "audio/wav"),
            "ogg" or "oga" => ("recording.ogg", "audio/ogg"),
            "aac" => ("recording.aac", "audio/aac"),
            _ => ("recording.m4a", "audio/mp4"),
        };

    // MARK: - Poll Job Status (fallback)

    /// <summary>404/410: <see cref="JobGoneException"/>; another non-2xx: an API error.</summary>
    public async Task<JobStatusResponse> GetJobStatusAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var response = await auth.PerformWithAuthAsync(
            () => new HttpRequestMessage(HttpMethod.Get, transport.Url(JobPath(jobId))),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (JobGoneException.StatusCodes.Contains(response.StatusCode))
        {
            throw new JobGoneException(response.StatusCode);
        }

        if (!response.IsSuccess)
        {
            throw new TranscriptionException(TranscriptionError.ApiError, response.StatusCode);
        }

        return JobStatusResponse.Parse(response.Body) ?? throw new TranscriptionException(TranscriptionError.InvalidResponse);
    }

    // MARK: - Retry-aware transcription

    /// <summary>Uploads, reports the job id through <paramref name="onSubmitted"/> (store it), then waits for the result.</summary>
    public async Task<GeneratedTranscript> TranscribeFileDetailedWithRetryAsync(
        string audioPath,
        JsonObject config,
        Action<string>? onSubmitted = null,
        Action<double>? onUploadProgress = null,
        Action<JobProgressUpdate>? onProgressUpdate = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preferSpeakerDiarization = ShouldPreferSpeakerDiarization(config);
        var submission = await SubmitJobAsync(audioPath, config, onUploadProgress, cancellationToken).ConfigureAwait(false);
        onSubmitted?.Invoke(submission.JobId);
        return await WaitForResultAsync(submission.JobId, preferSpeakerDiarization, onProgressUpdate ?? (_ => { }), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits for a job submitted earlier (before a restart); nothing is uploaded.</summary>
    public Task<GeneratedTranscript> ResumeFileDetailedAsync(
        string jobId,
        JsonObject config,
        Action<JobProgressUpdate>? onProgressUpdate = null,
        CancellationToken cancellationToken = default) =>
        WaitForResultAsync(jobId, ShouldPreferSpeakerDiarization(config), onProgressUpdate ?? (_ => { }), cancellationToken);

    /// <summary>
    /// Waits for a submitted job: the event stream first, the status endpoint when the stream drops. A job the server no
    /// longer knows (404/410) is final. After the deadline, which a PC asleep for hours passes without a single round,
    /// the status is read once more before giving up.
    /// </summary>
    public static async Task<GeneratedTranscript> WaitLoopAsync(
        DateTimeOffset deadline,
        Func<DateTimeOffset> now,
        Func<CancellationToken, Task<GeneratedTranscript>> stream,
        Func<int, CancellationToken, Task<JobStatusResponse?>> status,
        Func<JobTranscriptionResult, GeneratedTranscript> transcript,
        Func<TimeSpan, CancellationToken, Task> sleep,
        Action<JobProgressUpdate> onProgressUpdate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentNullException.ThrowIfNull(sleep);
        ArgumentNullException.ThrowIfNull(onProgressUpdate);
        var sseFailures = 0;
        var unreachableRounds = 0;

        GeneratedTranscript? Finished(JobStatusResponse current)
        {
            if (current.Status == "completed" && current.Result is { } result)
            {
                return transcript(result);
            }

            if (current.Status == "error")
            {
                // Deviation: the server's error text is not put into the message (it could reach a log).
                throw new TranscriptionException(TranscriptionError.ApiError);
            }

            if (JobProgressUpdate.ParseStatus(current.Status) is { } parsed)
            {
                onProgressUpdate(new JobProgressUpdate(parsed, current.Progress));
            }

            return null;
        }

        while (now() < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await stream(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                sseFailures++;
                Log.Transcription.Warning($"SSE stream failed (attempt {sseFailures}): {Log.Error(ex)}");

                // Check if the job finished while disconnected.
                if (await status(sseFailures, cancellationToken).ConfigureAwait(false) is { } current)
                {
                    unreachableRounds = 0;
                    if (Finished(current) is { } done)
                    {
                        return done;
                    }
                }
                else
                {
                    unreachableRounds++;
                    if (unreachableRounds >= MaxConsecutiveUnreachableRounds)
                    {
                        throw new JobWaitInterruptedException(JobWaitInterruption.Unreachable);
                    }
                }

                // Still in progress. SSE is best-effort; keep polling until the job ends or the long job timeout.
                cancellationToken.ThrowIfCancellationRequested();
                await sleep(TimeSpan.FromSeconds(Math.Min(Math.Max(sseFailures, 1) * 2, 30)), cancellationToken).ConfigureAwait(false);
            }
        }

        if (await status(sseFailures + 1, cancellationToken).ConfigureAwait(false) is { } last && Finished(last) is { } lastDone)
        {
            return lastDone;
        }

        throw new JobWaitInterruptedException(JobWaitInterruption.TimedOut);
    }

    // MARK: - SSE Parsing Helpers

    /// <summary>A status event whose data is <c>{"status","progress"}</c>; null for anything else.</summary>
    public static JobProgressUpdate? ProgressUpdate(string statusPayload) =>
        JobJson.TryParse(statusPayload) is JsonObject json
        && JobJson.String(json, "status") is { } raw
        && JobProgressUpdate.ParseStatus(raw) is { } status
            ? new JobProgressUpdate(status, JobJson.Number(json["progress"]) is { } progress ? (int)progress : null)
            : null;

    /// <summary>The result of a <c>completed</c> event: a status object with <c>result</c>, else the result itself.</summary>
    public static JobTranscriptionResult ParseCompletedResult(string data)
    {
        if (JobStatusResponse.Parse(data)?.Result is { } wrapped)
        {
            return wrapped;
        }

        return JobJson.TryParse(data) is JsonObject direct
            ? JobTranscriptionResult.Parse(direct)
            : throw new TranscriptionException(TranscriptionError.InvalidResponse);
    }

    /// <summary><c>enable_speaker_diarization</c> as a bool, a number or a truthy string.</summary>
    public static bool ShouldPreferSpeakerDiarization(JsonObject config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config["enable_speaker_diarization"] is not JsonValue value)
        {
            return false;
        }

        if (value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        if (JobJson.Number(value) is { } number)
        {
            return number != 0;
        }

        return value.TryGetValue<string>(out var text)
            && text.Trim().ToLowerInvariant() is "1" or "true" or "t" or "yes" or "y";
    }

    // MARK: - Stream Job Result (SSE)

    /// <summary>Reads the job's events until <c>completed</c>; a dropped or failed stream throws (the wait loop polls).</summary>
    public async Task<JobTranscriptionResult> StreamJobResultAsync(
        string jobId,
        Action<JobProgressUpdate> onProgressUpdate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onProgressUpdate);
        using var total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(MaxJobWait);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        idle.CancelAfter(RequestTimeout);
        try
        {
            using var response = await auth.OpenStreamWithAuthAsync(
                () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, transport.Url(JobPath(jobId) + "/events"));
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    return request;
                },
                idle.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new TranscriptionException(TranscriptionError.ApiError, (int)response.StatusCode);
            }

            var body = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                using var reader = new StreamReader(body, Encoding.UTF8);
                var parser = new JobEventStreamParser();
                while (await reader.ReadLineAsync(idle.Token).ConfigureAwait(false) is { } line)
                {
                    idle.CancelAfter(RequestTimeout);
                    if (parser.Feed(line) is not { } block)
                    {
                        continue;
                    }

                    switch (block.Event)
                    {
                        case "status":
                            if (JobProgressUpdate.ParseStatus(block.Data.Trim()) is { } bare)
                            {
                                Log.Transcription.Info($"SSE status: {Log.Public(bare)}");
                                onProgressUpdate(new JobProgressUpdate(bare));
                            }
                            else if (ProgressUpdate(block.Data) is { } update)
                            {
                                Log.Transcription.Info($"SSE status: {Log.Public(update.Status)}");
                                onProgressUpdate(update);
                            }

                            break;
                        case "completed":
                            return ParseCompletedResult(block.Data);
                        case "error":
                            // Deviation: the server's error text is not put into the message (it could reach a log).
                            throw new TranscriptionException(TranscriptionError.ApiError);
                        default:
                            break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException();
        }

        throw new TranscriptionException(TranscriptionError.InvalidResponse);
    }

    private static string JobPath(string jobId) => "/api/v1/jobs/" + Uri.EscapeDataString(jobId);

    private Task<GeneratedTranscript> WaitForResultAsync(
        string jobId,
        bool preferSpeakerDiarization,
        Action<JobProgressUpdate> onProgressUpdate,
        CancellationToken cancellationToken) =>
        WaitLoopAsync(
            Time.GetUtcNow() + MaxJobWait,
            Time.GetUtcNow,
            async ct => (await StreamJobResultAsync(jobId, onProgressUpdate, ct).ConfigureAwait(false)).ToGeneratedTranscript(preferSpeakerDiarization),
            (attempt, ct) => GetJobStatusAfterDisconnectAsync(jobId, attempt, ct),
            result => result.ToGeneratedTranscript(preferSpeakerDiarization),
            Delay,
            onProgressUpdate,
            cancellationToken);

    private async Task<JobStatusResponse?> GetJobStatusAfterDisconnectAsync(string jobId, int sseAttempt, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= StatusPollRetryCount; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await GetJobStatusAsync(jobId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (JobGoneException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lastError = ex;
                Log.Transcription.Warning($"Job status poll failed after SSE disconnect (sseAttempt={sseAttempt}, pollAttempt={attempt}): {Log.Error(ex)}");
                if (attempt < StatusPollRetryCount)
                {
                    await Delay(TimeSpan.FromSeconds(Math.Min(attempt, 3)), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (lastError is not null)
        {
            Log.Transcription.Warning($"Job status temporarily unavailable after {StatusPollRetryCount} attempts; keeping async job alive: {Log.Error(lastError)}");
        }

        return null;
    }

    // MARK: - Speech Pre-check

    private async Task EnsureSpeechDetectedAsync(string audioPath, CancellationToken cancellationToken)
    {
        if (HasSpeech is null)
        {
            return;
        }

        var size = new FileInfo(audioPath).Length;
        if (size > MaxAudioBytesForSpeechPrecheck)
        {
            Log.Transcription.Info($"submitJob: skipping speech pre-check for large audio file ({size} bytes)");
            return;
        }

        if (!await HasSpeech(audioPath, cancellationToken).ConfigureAwait(false))
        {
            Log.Transcription.Info($"submitJob: no speech detected, skipping jobs request");
            throw new TranscriptionException(TranscriptionError.EmptyTranscription);
        }
    }

    private JobSubmission DecodeSubmissionResponse(ProxyResponse response)
    {
        if (response.StatusCode == 402)
        {
            Log.Transcription.Warning($"submitJob: 402 usage limit exceeded");
            UsageLimitReached?.Invoke(this, EventArgs.Empty);
            var limit = ProxyJson.Decode<UsageLimitErrorResponse>(response.Body);
            throw new UsageLimitExceededException(limit?.UsedHours ?? 0, limit?.LimitHours ?? 0);
        }

        if (!response.IsSuccess)
        {
            // Deviation: the Mac logs the error body; here only the status.
            Log.Transcription.Error($"submitJob failed status={Log.Public(response.StatusCode)}");
            throw new TranscriptionException(TranscriptionError.ApiError, response.StatusCode);
        }

        var submission = JobSubmission.Parse(response.Body) ?? throw new TranscriptionException(TranscriptionError.InvalidResponse);
        Log.Transcription.Info($"submitJob: jobId={Log.Public(submission.JobId)}, status={Log.Public(submission.Status)}");
        return submission;
    }

    // Port of: UploadProgressDelegate (Diduny/Core/Services/AsyncTranscriptionJobService.swift)
    /// <summary>The multipart file as a request body that reports the share sent.</summary>
    private sealed class ProgressFileContent(string path, long length, Action<double>? onProgress) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81_920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (file.ConfigureAwait(false))
            {
                var buffer = new byte[81_920];
                long sent = 0;
                int read;
                while ((read = await file.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    sent += read;
                    if (length > 0)
                    {
                        onProgress?.Invoke(Math.Min(1, (double)sent / length));
                    }
                }
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = new FileInfo(path).Length;
            return true;
        }
    }
}

// Port of: AudioSpeechDetector.hasSpeech(in:) as AsyncTranscriptionJobService.ensureSpeechDetected calls it.
/// <summary>
/// The energy speech test over a stored file: FLAC (a meeting) and 16-bit WAV are decoded; any other format, or a
/// file that does not decode, counts as speech so the upload is never blocked by mistake.
/// </summary>
public static class JobAudioSpeech
{
    public static Task<bool> HasSpeechAsync(string audioPath, CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            var bytes = File.ReadAllBytes(audioPath);
            try
            {
                if (bytes.AsSpan().StartsWith("fLaC"u8))
                {
                    return AudioSpeechDetector.HasSpeech(MeetingFlacReader.DecodeMono(bytes));
                }

                if (bytes.AsSpan().StartsWith("RIFF"u8) && WavSlice.Slice(bytes, 0, null) is { Length: > 44 } wav)
                {
                    return AudioSpeechDetector.HasSpeechInPcm16(wav.AsSpan(44));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IndexOutOfRangeException or ArgumentException)
            {
                Log.Transcription.Warning($"Speech pre-check could not decode the audio: {Log.Error(ex)}");
            }

            return true;
        },
        cancellationToken);
}
