using System.Text;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Net;

// Port of: MultipartFormDataFile (Diduny/Core/Services/MultipartFormDataFile.swift), and the in-memory body that
// CloudTranscriptionService.proxyTranscribe builds (same bytes).
/// <summary>
/// The <c>multipart/form-data</c> body of an upload: part <c>audio</c> (the file) and part <c>config</c>
/// (<c>text/plain</c>, a JSON string). <see cref="Create"/> writes it to disk so a multi-hour upload needs no
/// second full-size copy in memory.
/// </summary>
public sealed class MultipartFormDataFile
{
    private MultipartFormDataFile(string filePath, string boundary, long contentLength)
    {
        FilePath = filePath;
        Boundary = boundary;
        ContentLength = contentLength;
    }

    public string FilePath { get; }

    public string Boundary { get; }

    public long ContentLength { get; }

    public static string ContentType(string boundary) => $"multipart/form-data; boundary={boundary}";

    public static MultipartFormDataFile Create(
        string audioPath,
        string filename,
        string contentType,
        JsonObject config,
        string? temporaryDirectory = null)
    {
        var boundary = NewBoundary();
        var bodyPath = Path.Combine(temporaryDirectory ?? Path.GetTempPath(), $"diduny-upload-{Guid.NewGuid():D}.multipart");
        try
        {
            using var output = new FileStream(bodyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using (var input = new FileStream(audioPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Write(output, boundary, filename, contentType, input, Encoding.UTF8.GetBytes(ProxyJson.Serialize(config)));
            }

            return new MultipartFormDataFile(bodyPath, boundary, output.Position);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(bodyPath);
            throw;
        }
    }

    /// <summary>The body in memory, for one short recording.</summary>
    public static byte[] Build(byte[] audio, string filename, string contentType, string configJson, string boundary)
    {
        using var output = new MemoryStream();
        using var input = new MemoryStream(audio, writable: false);
        Write(output, boundary, filename, contentType, input, Encoding.UTF8.GetBytes(configJson));
        return output.ToArray();
    }

    public static string NewBoundary() => Guid.NewGuid().ToString("D").ToUpperInvariant();

    public void Remove() => TryDelete(FilePath);

    private static void Write(Stream output, string boundary, string filename, string contentType, Stream audio, byte[] config)
    {
        void Text(string text) => output.Write(Encoding.UTF8.GetBytes(text));

        Text($"--{boundary}\r\n");
        Text($"Content-Disposition: form-data; name=\"audio\"; filename=\"{filename}\"\r\n");
        Text($"Content-Type: {contentType}\r\n\r\n");
        audio.CopyTo(output, 1_048_576);
        Text($"\r\n--{boundary}\r\n");
        Text("Content-Disposition: form-data; name=\"config\"\r\n");
        Text("Content-Type: text/plain\r\n\r\n");
        output.Write(config);
        Text($"\r\n--{boundary}--\r\n");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
