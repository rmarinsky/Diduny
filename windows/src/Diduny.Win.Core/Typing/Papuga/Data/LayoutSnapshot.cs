using System.Globalization;
using System.Text.Json;

namespace Diduny.Win.Core.Typing.Papuga.Data;

/// <summary>
/// A keyboard layout map read from a <c>shared/papuga/layouts/&lt;KLID&gt;.json</c> snapshot (spec 13 section 1.3), written
/// by <c>windows/tools/layout-dump</c> from ToUnicodeEx. The map is built through <see cref="KeyboardLayoutMap.Build"/>
/// with the same scan codes and probe order as the live map (<c>Native/Input/KeyboardLayouts</c>), so Core tests (and
/// Linux CI) see the real Windows layouts.
/// </summary>
public sealed class LayoutSnapshot
{
    private static readonly string[] StateNames = ["none", "shift", "altGr", "shiftAltGr"];

    private LayoutSnapshot(string klid, string? name, KeyboardLayoutMap map, IReadOnlyDictionary<KeyStroke, KeyOutput> outputs)
    {
        Klid = klid;
        Name = name;
        Map = map;
        Outputs = outputs;
    }

    /// <summary>The Windows layout id, for example "00020422".</summary>
    public string Klid { get; }

    /// <summary>The layout name from the registry ("Ukrainian (Enhanced)").</summary>
    public string? Name { get; }

    public KeyboardLayoutMap Map { get; }

    /// <summary>What each stroke types from a clean state (dead keys flagged).</summary>
    public IReadOnlyDictionary<KeyStroke, KeyOutput> Outputs { get; }

    public static LayoutSnapshot Load(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var schema = root.GetProperty("schemaVersion").GetInt32();
        if (schema != 1)
        {
            throw new FormatException($"Unsupported layout snapshot schema {schema}.");
        }

        var codes = new List<ushort>();
        var texts = new Dictionary<KeyStroke, string>();
        foreach (var key in root.GetProperty("keys").EnumerateArray())
        {
            var code = ParseCode(key.GetProperty("scanCode").GetString());
            codes.Add(code);
            foreach (var state in StateNames)
            {
                if (key.GetProperty(state).GetString() is { } text)
                {
                    texts[Stroke(code, state)] = text;
                }
            }
        }

        var deadKeys = new HashSet<KeyStroke>();
        var compositions = new Dictionary<(KeyStroke, KeyStroke), string>();
        foreach (var dead in root.GetProperty("deadKeys").EnumerateArray())
        {
            var deadStroke = Stroke(ParseCode(dead.GetProperty("scanCode").GetString()), dead.GetProperty("state").GetString());
            deadKeys.Add(deadStroke);
            foreach (var composition in dead.GetProperty("compositions").EnumerateArray())
            {
                var next = Stroke(
                    ParseCode(composition.GetProperty("scanCode").GetString()),
                    composition.GetProperty("state").GetString());
                compositions[(deadStroke, next)] = composition.GetProperty("text").GetString() ?? string.Empty;
            }
        }

        var outputs = texts.ToDictionary(pair => pair.Key, pair => new KeyOutput(pair.Value, deadKeys.Contains(pair.Key)));
        var map = KeyboardLayoutMap.Build(
            codes,
            stroke => outputs.TryGetValue(stroke, out var output) ? output : null,
            (dead, next) => compositions.TryGetValue((dead, next), out var text) ? text : null);

        return new LayoutSnapshot(
            root.GetProperty("klid").GetString() ?? string.Empty,
            root.TryGetProperty("name", out var name) ? name.GetString() : null,
            map,
            outputs);
    }

    private static ushort ParseCode(string? hex) =>
        ushort.Parse(hex ?? throw new FormatException("Missing scan code."), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static KeyStroke Stroke(ushort code, string? state) => state switch
    {
        "none" => new KeyStroke(code),
        "shift" => new KeyStroke(code, Shift: true),
        "altGr" => new KeyStroke(code, AltGr: true),
        "shiftAltGr" => new KeyStroke(code, Shift: true, AltGr: true),
        _ => throw new FormatException($"Unknown key state '{state}'."),
    };
}
