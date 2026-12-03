using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Infrastructure;

/// <summary>Contract test against shared/api/common.headers.json (spec 07 section 2).</summary>
public sealed class ClientIdentityTests
{
    [Fact]
    public async Task Every_request_carries_the_windows_identity_headers_of_the_fixture()
    {
        var fixture = JsonNode.Parse(File.ReadAllText(SharedPath("api", "common.headers.json")))!["windows"]!.AsObject();
        var identity = new ClientIdentity(
            (string)fixture["X-App-Version"]!,
            (string)fixture["X-App-Build"]!,
            AppChannel.Release,
            (string)fixture["X-OS-Version"]!,
            (string)fixture["X-App-Arch"]!);

        var capture = new CaptureHandler();
        using var client = new HttpClient(new ClientIdentityHandler(identity, capture));
        await client.GetAsync(new Uri("https://proxy.invalid/api/v1/config"), TestContext.Current.CancellationToken);
        await client.GetAsync(new Uri("https://proxy.invalid/api/v1/config"), TestContext.Current.CancellationToken);

        var first = capture.Requests[0];
        foreach (var (name, value) in fixture)
        {
            if (name is "X-Request-Id" or "Authorization")
            {
                continue;
            }

            Assert.Equal((string)value!, Assert.Single(first.Headers.GetValues(name)));
        }

        var ids = capture.Requests.Select(r => Assert.Single(r.Headers.GetValues("X-Request-Id"))).ToList();
        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", id));
        Assert.NotEqual(ids[0], ids[1]);
    }

    [Fact]
    public void Arch_and_os_keep_the_Mac_alphabet()
    {
        Assert.Equal("x86_64", ClientIdentity.ArchName(Architecture.X64));
        Assert.Equal("arm64", ClientIdentity.ArchName(Architecture.Arm64));
        Assert.Equal("10.0.26100", ClientIdentity.OsVersionText(new Version(10, 0, 26100, 0)));
    }

    internal static string SharedPath(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "shared")))
        {
            dir = dir.Parent;
        }

        return Path.Combine([dir!.FullName, "shared", .. parts]);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }
}
