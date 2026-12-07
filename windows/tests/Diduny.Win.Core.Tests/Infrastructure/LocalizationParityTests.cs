using System.Xml.Linq;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Infrastructure;

/// <summary>All UI text exists in English and Ukrainian from the first build (AGENTS.md).</summary>
public sealed class LocalizationParityTests
{
    private static Dictionary<string, string> Load(string language)
    {
        var path = Path.Combine(Path.GetDirectoryName(SharedFiles.Path("x"))!, "..", "windows", "src", "Diduny.Win", "Strings", language, "Resources.resw");
        return XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);
    }

    [Fact]
    public void English_and_Ukrainian_have_the_same_keys_and_no_empty_values()
    {
        var en = Load("en-US");
        var uk = Load("uk-UA");
        Assert.Equal(en.Keys.Order(), uk.Keys.Order());
        Assert.All(en.Values.Concat(uk.Values), v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    [Fact]
    public void Format_placeholders_and_access_keys_match()
    {
        var en = Load("en-US");
        var uk = Load("uk-UA");
        foreach (var (key, value) in en)
        {
            Assert.Equal(value.Contains("{0}", StringComparison.Ordinal), uk[key].Contains("{0}", StringComparison.Ordinal));
            // An access key is "&" before a letter; "Modes & shortcuts" has a plain ampersand.
            Assert.Equal(AccessKeys(value), AccessKeys(uk[key]));
        }
    }

    private static int AccessKeys(string value) => System.Text.RegularExpressions.Regex.Count(value, @"&(?=\S)");

    [Fact]
    public void Ukrainian_tray_access_keys_are_unique()
    {
        var uk = Load("uk-UA");
        var menu = new[] { "Tray_Dictation", "Tray_Translation", "Tray_Meeting", "Tray_OpenDiduny", "Tray_Recordings", "Tray_Notes", "Tray_Clipboard", "Tray_CheckForUpdates", "Tray_Settings", "Tray_Exit" };
        var keys = menu.Select(k => char.ToLowerInvariant(uk[k][uk[k].IndexOf('&', StringComparison.Ordinal) + 1])).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }
}
