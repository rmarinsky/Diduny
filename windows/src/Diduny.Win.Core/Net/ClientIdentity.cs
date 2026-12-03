using System.Net.Http.Headers;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Net;

// Port of: ClientIdentity (Diduny/Core/Utilities/HTTPLogger.swift), with X-App-Platform for Windows (DECISIONS 4).
/// <summary>The identity headers on every proxy request (spec 07 section 2), also on public calls and the WebSocket upgrade.</summary>
public sealed record ClientIdentity(string AppVersion, string AppBuild, AppChannel Channel, string OsVersion, string Arch)
{
    public const string Platform = "windows";

    public IReadOnlyList<KeyValuePair<string, string>> Headers() =>
    [
        new("X-App-Version", AppVersion),
        new("X-App-Build", AppBuild),
        new("X-App-Channel", Channel.HeaderValue()),
        new("X-OS-Version", OsVersion),
        new("X-App-Arch", Arch),
        new("X-App-Platform", Platform),
    ];

    /// <summary>Adds the identity headers and a fresh lowercase X-Request-Id.</summary>
    public void Apply(HttpRequestHeaders headers)
    {
        foreach (var (name, value) in Headers())
        {
            headers.Remove(name);
            headers.TryAddWithoutValidation(name, value);
        }

        headers.Remove("X-Request-Id");
        headers.TryAddWithoutValidation("X-Request-Id", Guid.NewGuid().ToString("D"));
    }

    /// <summary>Keep the Mac alphabet: x86_64 or arm64.</summary>
    public static string ArchName(System.Runtime.InteropServices.Architecture architecture) => architecture switch
    {
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        _ => "x86_64",
    };

    /// <summary><c>10.0.&lt;build&gt;</c>, for example 10.0.26100.</summary>
    public static string OsVersionText(Version version) => $"{version.Major}.{version.Minor}.{version.Build}";
}

/// <summary>A message handler that stamps the identity headers on every request. All cloud calls go through the proxy.</summary>
public sealed class ClientIdentityHandler(ClientIdentity identity, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        identity.Apply(request.Headers);
        return base.SendAsync(request, cancellationToken);
    }
}
