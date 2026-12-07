using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net.Jobs;

/// <summary>A request to the fake jobs proxy, with the headers the tests check.</summary>
internal sealed record JobsRequest(HttpMethod Method, string Path, string? Platform, string? Authorization, string? Accept, string? ContentType, byte[] Body)
{
    public string BodyText => Encoding.UTF8.GetString(Body);
}

/// <summary>A fake proxy for the jobs calls: records each request (after the identity headers) and answers it.</summary>
internal sealed class JobsProxyHandler(Func<JobsRequest, HttpResponseMessage> respond) : HttpMessageHandler
{
    public Func<JobsRequest, HttpResponseMessage> Respond { get; set; } = respond;

    public ConcurrentQueue<JobsRequest> Requests { get; } = new();

    public IReadOnlyList<string> Paths => [.. Requests.Select(r => r.Method + " " + r.Path)];

    public static HttpResponseMessage Json(string body, int status = 200) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    public static HttpResponseMessage Fixture(string name, int status = 200) =>
        Json(Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes(name)), status);

    public static HttpResponseMessage EventStream(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "text/event-stream"),
    };

    /// <summary>The SSE text of <c>jobs.events.frames.json</c>: each item one block, object data as one JSON line.</summary>
    public static string FixtureEventStream()
    {
        var builder = new StringBuilder();
        foreach (var item in SharedFiles.ApiFixture("jobs.events.frames.json")["events"]!.AsArray())
        {
            if (item!["comment"] is { } comment)
            {
                builder.Append(':').Append(comment.GetValue<string>()).Append("\n\n");
                continue;
            }

            var data = item["data"]!;
            builder.Append("event: ").Append(item["event"]!.GetValue<string>()).Append('\n');
            builder.Append("data: ").Append(data is JsonValue value && value.TryGetValue<string>(out var text) ? text : data.ToJsonString()).Append("\n\n");
        }

        return builder.ToString();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var seen = new JobsRequest(
            request.Method,
            request.RequestUri!.AbsolutePath,
            request.Headers.TryGetValues("X-App-Platform", out var platform) ? platform.FirstOrDefault() : null,
            request.Headers.Authorization?.ToString(),
            request.Headers.Accept.ToString(),
            request.Content?.Headers.ContentType?.ToString(),
            body);
        Requests.Enqueue(seen);
        return Respond(seen);
    }
}

/// <summary>The jobs service on the fake proxy at https://api.test, signed in, waits run at once.</summary>
internal sealed class JobsHarness
{
    public JobsHarness(Func<JobsRequest, HttpResponseMessage> respond, Func<string, CancellationToken, Task<bool>>? hasSpeech = null)
    {
        Handler = new JobsProxyHandler(respond);
        var transport = new ProxyTransport(ProxyTransport.CreateHttpClient(FakeProxy.Identity, Handler), () => new Uri("https://api.test/"));
        Auth = new AuthService(transport, FakeProxy.SignedIn(), new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_000)));
        Service = new AsyncTranscriptionJobService(Auth, transport)
        {
            HasSpeech = hasSpeech,
            Delay = (_, _) => Task.CompletedTask,
        };
    }

    public JobsProxyHandler Handler { get; }

    public AuthService Auth { get; }

    public AsyncTranscriptionJobService Service { get; }

    public static string TempAudio(string extension, byte[]? bytes = null)
    {
        var path = Path.Combine(Path.GetTempPath(), "diduny-jobs-test-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllBytes(path, bytes ?? [.. "fLaC"u8, 0, 0, 0, 34, 1, 2, 3, 4, 5, 6, 7, 8]);
        return path;
    }
}
