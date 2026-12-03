using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Tests.TestSupport;

/// <summary>Files in <c>shared/</c> at the repo root (shortcuts.json, the API fixtures).</summary>
internal static class SharedFiles
{
    public static string Path(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(System.IO.Path.Combine(dir.FullName, "shared")))
        {
            dir = dir.Parent;
        }

        return System.IO.Path.Combine([dir!.FullName, "shared", .. parts]);
    }

    /// <summary>A fixture from <c>shared/api/</c> with the note keys (starting with <c>_</c>) removed.</summary>
    public static JsonNode ApiFixture(string name) => StripNotes(JsonNode.Parse(File.ReadAllText(Path("api", name)))!);

    public static byte[] ApiFixtureBytes(string name) => File.ReadAllBytes(Path("api", name));

    /// <summary>Equal as JSON: key order does not matter, notes are ignored.</summary>
    public static void AssertJsonEqual(JsonNode expected, JsonNode? actual)
    {
        var stripped = actual is null ? null : StripNotes(actual.DeepClone());
        Assert.True(
            JsonNode.DeepEquals(expected, stripped),
            $"Expected {expected.ToJsonString()}\nActual   {stripped?.ToJsonString()}");
    }

    private static JsonNode StripNotes(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).Where(k => k.StartsWith('_')).ToList())
                {
                    obj.Remove(key);
                }

                foreach (var (_, value) in obj)
                {
                    if (value is not null)
                    {
                        StripNotes(value);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    if (item is not null)
                    {
                        StripNotes(item);
                    }
                }

                break;
        }

        return node;
    }
}
