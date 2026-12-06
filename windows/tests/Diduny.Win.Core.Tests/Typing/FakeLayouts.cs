using Diduny.Win.Core.Typing;

namespace Diduny.Win.Core.Tests.Typing;

/// <summary>Fake layout maps built through <see cref="KeyboardLayoutMap.Build"/> from per-scan-code tables.</summary>
internal static class FakeLayouts
{
    // Scan codes of the letter rows: 0x29 (grave), 0x10-0x1B, 0x1E-0x28, 0x2B, 0x2C-0x35.
    private static readonly ushort[] Codes =
        [0x29, .. Seq(0x10, 12), .. Seq(0x1E, 11), 0x2B, .. Seq(0x2C, 10), 0x39, 0x02, 0x03, 0x04];

    // Unshifted / shifted characters in the order of Codes.
    private const string UsLower = "`qwertyuiop[]asdfghjkl;'\\zxcvbnm,./ 123";
    private const string UsUpper = "~QWERTYUIOP{}ASDFGHJKL:\"|ZXCVBNM<>? !@#";

    // Ukrainian (Enhanced), 00020422.
    private const string UkLower = "'йцукенгшщзхїфівапролджє\\ячсмитьбю. 123";
    private const string UkUpper = "₴ЙЦУКЕНГШЩЗХЇФІВАПРОЛДЖЄ/ЯЧСМИТЬБЮ, !\"№";

    public static KeyboardLayoutMap EnUs { get; } = FromTables(UsLower, UsUpper);

    public static KeyboardLayoutMap UkUa { get; } = FromTables(UkLower, UkUpper);

    /// <summary>US International: ' (0x28) is a dead key; ' + e = é, ' + space = '.</summary>
    public static KeyboardLayoutMap UsInternational { get; } = FromTables(UsLower, UsUpper, deadAcute: true);

    public static IReadOnlyDictionary<string, KeyboardLayoutMap> ById { get; } =
        new Dictionary<string, KeyboardLayoutMap> { ["en"] = EnUs, ["uk"] = UkUa };

    private static KeyboardLayoutMap FromTables(string lower, string upper, bool deadAcute = false)
    {
        var lowerElements = lower.Select(c => c.ToString()).ToArray();
        var upperElements = upper.Select(c => c.ToString()).ToArray();
        var acute = new KeyStroke(0x28);
        return KeyboardLayoutMap.Build(
            Codes,
            stroke =>
            {
                var index = Array.IndexOf(Codes, stroke.ScanCode);
                if (stroke.AltGr || index < 0)
                {
                    return null;
                }

                if (deadAcute && stroke == acute)
                {
                    return new KeyOutput("'", IsDead: true);
                }

                return new KeyOutput(stroke.Shift ? upperElements[index] : lowerElements[index]);
            },
            (dead, next) => dead == acute && next == new KeyStroke(0x12) ? "é" : null);
    }

    private static IEnumerable<ushort> Seq(int first, int count) => Enumerable.Range(first, count).Select(c => (ushort)c);
}
