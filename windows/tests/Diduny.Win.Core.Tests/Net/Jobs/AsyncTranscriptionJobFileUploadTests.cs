using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Tests.Net.Jobs;

// Port of: AsyncTranscriptionJobFileUploadTests (DidunyTests/AsyncTranscriptionJobFileUploadTests.swift), 2 of 2.
public sealed class AsyncTranscriptionJobFileUploadTests
{
    [Fact]
    public void File_upload_metadata_preserves_supported_stored_audio_formats()
    {
        Assert.Equal("audio/flac", AsyncTranscriptionJobService.FileUploadMetadata(@"C:\tmp\meeting.flac").ContentType);
        Assert.Equal("audio/mp4", AsyncTranscriptionJobService.FileUploadMetadata(@"C:\tmp\import.m4a").ContentType);
        Assert.Equal("audio/mpeg", AsyncTranscriptionJobService.FileUploadMetadata(@"C:\tmp\note.mp3").ContentType);
    }

    [Fact]
    public void Status_payload_decodes_exact_server_progress()
    {
        var update = AsyncTranscriptionJobService.ProgressUpdate("""{"status":"processing","progress":42}""");

        Assert.NotNull(update);
        Assert.Equal(JobStatus.Processing, update.Status);
        Assert.Equal(0.42, update.FractionCompleted!.Value, 3);
    }
}
