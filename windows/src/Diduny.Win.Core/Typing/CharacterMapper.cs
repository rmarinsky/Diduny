using System.Text;

namespace Diduny.Win.Core.Typing;

/// <summary>One physical key press: a scan code with Shift and AltGr (Mac <c>KeyMapping</c>: keyCode, Shift, Option).</summary>
public readonly record struct KeyStroke(ushort ScanCode, bool Shift = false, bool AltGr = false);

/// <summary>What a key press types from a clean state. <see cref="IsDead"/>: a dead key; <see cref="Text"/> is then its
/// spacing accent (what it types before a space).</summary>
public readonly record struct KeyOutput(string Text, bool IsDead = false);

/// <summary>
/// The character table of one keyboard layout, read from the OS once (Windows: ToUnicodeEx per scan code and shift
/// state). Pure data, so Core and its tests need no Windows API.
/// </summary>
public sealed class KeyboardLayoutMap
{
    private readonly Dictionary<string, KeyStroke[]> sequences;
    private readonly Dictionary<KeyStroke, KeyOutput> outputs;
    private readonly Dictionary<(KeyStroke Dead, KeyStroke Next), string> compositions;

    private KeyboardLayoutMap(
        Dictionary<string, KeyStroke[]> sequences,
        Dictionary<KeyStroke, KeyOutput> outputs,
        Dictionary<(KeyStroke, KeyStroke), string> compositions)
    {
        this.sequences = sequences;
        this.outputs = outputs;
        this.compositions = compositions;
    }

    // Port of: CharacterMapper.buildMap (Packages/PapugaKit/Sources/PapugaKit/Engine/CharacterMapper.swift)
    /// <summary>
    /// Builds the map. <paramref name="scanCodes"/> are tried for every shift state; <paramref name="type"/> returns what
    /// a stroke types from a clean state (null = nothing); <paramref name="typeAfterDeadKey"/> returns what a stroke
    /// types right after a dead key (null = nothing). Direct ordinary keys win over AltGr variants and dead-key
    /// sequences, as on the Mac.
    /// </summary>
    public static KeyboardLayoutMap Build(
        IEnumerable<ushort> scanCodes,
        Func<KeyStroke, KeyOutput?> type,
        Func<KeyStroke, KeyStroke, string?> typeAfterDeadKey)
    {
        ArgumentNullException.ThrowIfNull(scanCodes);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(typeAfterDeadKey);

        var codes = scanCodes.ToList();
        var forward = new Dictionary<string, KeyStroke[]>(StringComparer.Ordinal);
        var outputs = new Dictionary<KeyStroke, KeyOutput>();
        var compositions = new Dictionary<(KeyStroke, KeyStroke), string>();
        var deadKeys = new List<KeyStroke>();
        var strokes = new List<KeyStroke>();

        foreach (var altGr in new[] { false, true })
        {
            foreach (var shift in new[] { false, true })
            {
                foreach (var code in codes)
                {
                    var stroke = new KeyStroke(code, shift, altGr);
                    strokes.Add(stroke);
                    if (type(stroke) is not { } output)
                    {
                        continue;
                    }

                    outputs[stroke] = output;
                    if (output.IsDead)
                    {
                        deadKeys.Add(stroke);
                    }
                    else if (SingleCharacter(output.Text) is { } character)
                    {
                        forward.TryAdd(character, [stroke]);
                    }
                }
            }
        }

        // Recover a composed source character as its physical dead-key sequence.
        foreach (var deadKey in deadKeys)
        {
            foreach (var stroke in strokes)
            {
                if (typeAfterDeadKey(deadKey, stroke) is not { } text)
                {
                    continue;
                }

                compositions[(deadKey, stroke)] = text;
                if (SingleCharacter(text) is { } character)
                {
                    forward.TryAdd(character, [deadKey, stroke]);
                }
            }
        }

        return new KeyboardLayoutMap(forward, outputs, compositions);
    }

    /// <summary>Port of: CharacterMapper.mapping(for:sourceID:) != nil. Can this layout type the character.</summary>
    public bool CanType(string character) => sequences.ContainsKey(character);

    internal bool TryGetStrokes(string character, out KeyStroke[] strokes) => sequences.TryGetValue(character, out strokes!);

    internal KeyOutput? Output(KeyStroke stroke) => outputs.TryGetValue(stroke, out var output) ? output : null;

    /// <summary>What <paramref name="next"/> types after <paramref name="dead"/>: the composition, else the accent
    /// followed by the key's own text (Windows ToUnicodeEx behaviour).</summary>
    internal string Compose(KeyStroke dead, KeyStroke next) =>
        compositions.TryGetValue((dead, next), out var text)
            ? text
            : (Output(dead)?.Text ?? string.Empty) + (Output(next) is { IsDead: false } o ? o.Text : string.Empty);

    /// <summary>Port of: CharacterMapper.singleCharacter. One text element, not a newline, no control characters.</summary>
    private static string? SingleCharacter(string text)
    {
        var elements = TextElements.Of(text).Take(2).ToList();
        if (elements.Count != 1)
        {
            return null;
        }

        var element = elements[0];
        foreach (var rune in element.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || rune.Value is 0x2028 or 0x2029 or 0x85)
            {
                return null;
            }
        }

        return element;
    }
}

// Port of: CharacterMapper.convert (Packages/PapugaKit/Sources/PapugaKit/Engine/CharacterMapper.swift)
/// <summary>Retypes text from one layout on another through the same physical keys.</summary>
public static class CharacterMapper
{
    public static string Convert(string text, KeyboardLayoutMap from, KeyboardLayoutMap to)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (ReferenceEquals(from, to))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        KeyStroke? pending = null;

        void Flush()
        {
            // A dead key before a space types its spacing accent.
            if (pending is { } dead)
            {
                result.Append(to.Output(dead)?.Text);
                pending = null;
            }
        }

        foreach (var character in TextElements.Of(text))
        {
            if (!from.TryGetStrokes(character, out var strokes))
            {
                Flush();
                result.Append(character);
                continue;
            }

            foreach (var stroke in strokes)
            {
                if (pending is { } dead)
                {
                    pending = null;
                    result.Append(to.Compose(dead, stroke));
                    continue;
                }

                switch (to.Output(stroke))
                {
                    case { IsDead: true }:
                        pending = stroke;
                        break;
                    case { } output:
                        result.Append(output.Text);
                        break;

                        // A key that types nothing on the target layout types nothing (UCKeyTranslate gives "").
                }
            }
        }

        Flush();
        return result.ToString();
    }
}
