using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Tests.Net;

// Port of: MultipartFormDataFileTests (DidunyTests/MultipartFormDataFileTests.swift). Nothing skipped.
public sealed class MultipartFormDataFileTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(Path.GetTempPath(), $"MultipartFormDataFileTests-{Guid.NewGuid():D}");

    public MultipartFormDataFileTests() => Directory.CreateDirectory(temporaryDirectory);

    public void Dispose() => Directory.Delete(temporaryDirectory, recursive: true);

    [Fact]
    public void Create_streams_audio_and_config_into_a_disk_backed_multipart_body()
    {
        var audioPath = Path.Combine(temporaryDirectory, "audio.m4a");
        var audioMarker = "unique-audio-payload"u8.ToArray();
        File.WriteAllBytes(audioPath, audioMarker);

        var multipart = MultipartFormDataFile.Create(
            audioPath,
            "recording.m4a",
            "audio/mp4",
            new JsonObject { ["mode"] = "transcribe", ["language_hints"] = new JsonArray("uk") },
            temporaryDirectory);

        var body = File.ReadAllBytes(multipart.FilePath);
        var bodyText = Encoding.UTF8.GetString(body);
        Assert.Equal(body.Length, multipart.ContentLength);
        Assert.Contains("name=\"audio\"; filename=\"recording.m4a\"", bodyText, StringComparison.Ordinal);
        Assert.Contains("Content-Type: audio/mp4", bodyText, StringComparison.Ordinal);
        Assert.True(body.AsSpan().IndexOf(audioMarker) >= 0);
        Assert.Contains("\"mode\":\"transcribe\"", bodyText, StringComparison.Ordinal);
        Assert.Contains($"--{multipart.Boundary}--", bodyText, StringComparison.Ordinal);

        multipart.Remove();
        Assert.False(File.Exists(multipart.FilePath));
    }

    [Fact]
    public void The_disk_body_and_the_memory_body_have_the_same_bytes()
    {
        var audioPath = Path.Combine(temporaryDirectory, "audio.flac");
        File.WriteAllBytes(audioPath, "fLaC-audio"u8.ToArray());
        var config = new JsonObject { ["mode"] = "transcribe" };

        var file = MultipartFormDataFile.Create(audioPath, "recording.flac", "audio/flac", config, temporaryDirectory);
        var memory = MultipartFormDataFile.Build("fLaC-audio"u8.ToArray(), "recording.flac", "audio/flac", ProxyJson.Serialize(config), file.Boundary);

        Assert.Equal(memory, File.ReadAllBytes(file.FilePath));
        file.Remove();
    }
}
