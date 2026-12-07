using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.TestSupport;

// Port of: MockAuthURLProtocol, MemoryAuthTokenStore (DidunyTests/AuthServiceTests.swift)

/// <summary>A request as the fake proxy saw it, with the body read before the request was disposed.</summary>
internal sealed record SeenRequest(HttpMethod Method, string Path, string? Authorization, string? ContentType, byte[] Body, string? Platform = null)
{
    public string BodyText => Encoding.UTF8.GetString(Body);
}

/// <summary>Answers each request with <see cref="Handler"/> and records it.</summary>
internal sealed class FakeProxyHandler : HttpMessageHandler
{
    public FakeProxyHandler(Func<SeenRequest, CancellationToken, Task<HttpResponseMessage>> handler) => Handler = handler;

    public FakeProxyHandler(Func<SeenRequest, HttpResponseMessage> handler)
        : this((r, _) => Task.FromResult(handler(r)))
    {
    }

    public Func<SeenRequest, CancellationToken, Task<HttpResponseMessage>> Handler { get; set; }

    public ConcurrentQueue<SeenRequest> Requests { get; } = new();

    public IReadOnlyList<string> Paths => [.. Requests.Select(r => r.Path)];

    public static HttpResponseMessage Json(string body, int status = 200) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    public static HttpResponseMessage Status(int status) => Json("{}", status);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var seen = new SeenRequest(
            request.Method,
            request.RequestUri!.AbsolutePath,
            request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.ToString(),
            body,
            request.Headers.TryGetValues("X-App-Platform", out var platform) ? platform.FirstOrDefault() : null);
        Requests.Enqueue(seen);
        return await Handler(seen, cancellationToken);
    }
}

internal sealed class MemorySecretStore(Dictionary<string, string>? values = null, string? failOnWriteKey = null) : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> values = new(values ?? []);

    public string? Read(string key) => values.TryGetValue(key, out var value) ? value : null;

    public void Write(string key, string value)
    {
        if (key == failOnWriteKey)
        {
            throw new IOException("write failed");
        }

        values[key] = value;
    }

    public void Delete(string key) => values.TryRemove(key, out _);
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>The services wired to a fake proxy at https://api.test, the clock at Unix 1000 s (as the Mac tests).</summary>
internal sealed class FakeProxy
{
    public static readonly ClientIdentity Identity = new("1.0.0", "112", AppChannel.Release, "10.0.26100", "x86_64");

    public FakeProxy(Func<SeenRequest, HttpResponseMessage> handler, MemorySecretStore? store = null, Func<string, IGoogleAuthorization>? google = null)
        : this(new FakeProxyHandler(handler), store, google)
    {
    }

    public FakeProxy(FakeProxyHandler handler, MemorySecretStore? store = null, Func<string, IGoogleAuthorization>? google = null)
    {
        Handler = handler;
        Store = store ?? new MemorySecretStore();
        Transport = new ProxyTransport(ProxyTransport.CreateHttpClient(Identity, handler), () => new Uri("https://api.test/"));
        Auth = new AuthService(Transport, Store, Clock, google);
    }

    public FakeProxyHandler Handler { get; }

    public MemorySecretStore Store { get; }

    public FixedTimeProvider Clock { get; } = new(DateTimeOffset.FromUnixTimeSeconds(1_000));

    public ProxyTransport Transport { get; }

    public AuthService Auth { get; }

    /// <summary>A complete session; the token expires at <paramref name="expiresAt"/> (Unix ms).</summary>
    public static MemorySecretStore SignedIn(long expiresAt = 2_000_000, string access = "access") => new(new()
    {
        [SecretKeys.AccessToken] = access,
        [SecretKeys.AccessTokenExpiresAt] = expiresAt.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [SecretKeys.RefreshToken] = "refresh",
        [SecretKeys.UserEmail] = "roman@example.com",
    });
}
