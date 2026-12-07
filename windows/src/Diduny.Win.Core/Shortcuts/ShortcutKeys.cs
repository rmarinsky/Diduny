using System.Globalization;
using Diduny.Win.Core.Gestures;

namespace Diduny.Win.Core.Shortcuts;

/// <summary>The actions the hook binds (shared/shortcuts.json action ids).</summary>
public enum ShortcutAction
{
    Dictation,
    VoiceTranslation,
    TranslateInPlace,
    SwapSelectionLayout,
    Cancel,
    TranslateSelectedText,
    Meeting,
    HistoryPalette,
    AddChapter,

    /// <summary>P5: "Stop, paste and send" (Ctrl+Enter, only while recording).</summary>
    ForceSubmit,

    /// <summary>P5: Dictation's "Additional shortcut" (Mac <c>toggleRecording</c>); no default (spec 10 Q28).</summary>
    ToggleRecording,

    /// <summary>P5: Translation's "Additional shortcut" (Mac <c>toggleTranslation</c>); no default.</summary>
    ToggleTranslation,

    /// <summary>P6 S2: Translate meeting (Mac <c>toggleMeetingTranslation</c>, Cmd+Opt+Shift+M); no default.</summary>
    // OPEN-QUESTION Q41: shared/shortcuts.json v4 has no Translate meeting key; the row starts empty and the user records one.
    MeetingTranslation,
}

/// <summary>What kind of keys an action takes; the recorder captures this kind.</summary>
public enum ShortcutKind
{
    /// <summary>One side-specific modifier, held or tapped (dictation, voice translation).</summary>
    ModifierKey,

    /// <summary>Two or more modifier families tapped together (translate in place, swap the layout).</summary>
    ModifierPair,

    /// <summary>Modifiers and one key (Ctrl+Alt+T).</summary>
    KeyChord,

    /// <summary>One key, bare or with modifiers (cancel: Esc).</summary>
    SingleKey,
}

public static class ShortcutActions
{
    public static IReadOnlyList<ShortcutAction> All { get; } = Enum.GetValues<ShortcutAction>();

    /// <summary>The shared/shortcuts.json id, also the log name.</summary>
    public static string Id(this ShortcutAction action) => action switch
    {
        ShortcutAction.Dictation => "dictation",
        ShortcutAction.VoiceTranslation => "voiceTranslation",
        ShortcutAction.TranslateInPlace => "translateInPlace",
        ShortcutAction.SwapSelectionLayout => "swapSelectionLayout",
        ShortcutAction.Cancel => "cancel",
        ShortcutAction.TranslateSelectedText => "translateSelectedText",
        ShortcutAction.Meeting => "meeting",
        ShortcutAction.HistoryPalette => "historyPalette",
        ShortcutAction.AddChapter => "addChapter",
        ShortcutAction.ForceSubmit => "forceSubmit",
        ShortcutAction.ToggleRecording => "toggleRecording",
        ShortcutAction.ToggleTranslation => "toggleTranslation",
        ShortcutAction.MeetingTranslation => "meetingTranslation", // P6 S2
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public static ShortcutKind Kind(this ShortcutAction action) => action switch
    {
        ShortcutAction.Dictation or ShortcutAction.VoiceTranslation => ShortcutKind.ModifierKey,
        ShortcutAction.TranslateInPlace or ShortcutAction.SwapSelectionLayout => ShortcutKind.ModifierPair,
        ShortcutAction.Cancel => ShortcutKind.SingleKey,
        _ => ShortcutKind.KeyChord,
    };

    /// <summary>shared/shortcuts.json gives the action default keys; the additional shortcuts start empty.</summary>
    public static bool HasDefault(this ShortcutAction action) =>
        action is not (ShortcutAction.ToggleRecording or ShortcutAction.ToggleTranslation or ShortcutAction.MeetingTranslation); // P6 S2

    /// <summary>The action takes these keys: a key chord row and the single-key row both take a chord.</summary>
    public static bool Accepts(this ShortcutAction action, ShortcutKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return action.Kind() switch
        {
            ShortcutKind.ModifierKey => keys is ShortcutKeys.Modifier,
            ShortcutKind.ModifierPair => keys is ShortcutKeys.Pair,
            _ => keys is ShortcutKeys.Chord,
        };
    }
}

/// <summary>
/// The keys of one shortcut. Keys are matched by physical scancode (shortcuts.json rules); the virtual key is kept
/// only to name the key. Stored as text: <c>rightAlt</c>, <c>ctrl+alt</c>, <c>ctrl+alt+sc14/54</c>.
/// </summary>
public abstract record ShortcutKeys
{
    private static readonly (ModifierFamilies Family, string Name)[] FamilyNames =
    [
        (ModifierFamilies.Win, "win"),
        (ModifierFamilies.Ctrl, "ctrl"),
        (ModifierFamilies.Alt, "alt"),
        (ModifierFamilies.Shift, "shift"),
    ];

    private ShortcutKeys()
    {
    }

    /// <summary>The modifier families the shortcut holds.</summary>
    public abstract ModifierFamilies Families { get; }

    public abstract ShortcutKind Kind { get; }

    /// <summary>Order of the families for text and display: Win, Ctrl, Alt, Shift.</summary>
    public static IEnumerable<ModifierFamilies> FamilyOrder(ModifierFamilies families) =>
        FamilyNames.Select(f => f.Family).Where(f => families.HasFlag(f));

    public abstract string Serialize();

    /// <summary>Same physical keys (the virtual key does not count).</summary>
    public abstract bool SameKeys(ShortcutKeys other);

    public static ShortcutKeys? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Trim().Split('+');
        var families = ModifierFamilies.None;
        string? key = null;
        foreach (var part in parts)
        {
            var family = FamilyNames.FirstOrDefault(f => f.Name == part).Family;
            if (family != ModifierFamilies.None)
            {
                families |= family;
            }
            else if (key is null)
            {
                key = part;
            }
            else
            {
                return null;
            }
        }

        if (key is null)
        {
            return CountFamilies(families) >= 2 ? new Pair(families) : null;
        }

        if (key.StartsWith("sc", StringComparison.Ordinal) && key[2..].Split('/') is [var scan, var vk]
            && uint.TryParse(scan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var scanCode)
            && uint.TryParse(vk, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var virtualKey)
            && (scanCode & 0xFF) != 0)
        {
            return new Chord(families, scanCode & 0xFF, (scanCode & 0xE000) == 0xE000, virtualKey);
        }

        return families == ModifierFamilies.None && ModifierKeyExtensions.ParseSettingsName(key) is var modifier && modifier != ModifierKey.None
            ? new Modifier(modifier)
            : null;
    }

    public static int CountFamilies(ModifierFamilies families) => FamilyOrder(families).Count();

    private static string FamiliesText(ModifierFamilies families) =>
        string.Join('+', FamilyNames.Where(f => families.HasFlag(f.Family)).Select(f => f.Name));

    /// <summary>One side-specific modifier: Right Alt.</summary>
    public sealed record Modifier(ModifierKey Key) : ShortcutKeys
    {
        public override ModifierFamilies Families => Key.Family();

        public override ShortcutKind Kind => ShortcutKind.ModifierKey;

        public override string Serialize() => Key.SettingsName();

        public override bool SameKeys(ShortcutKeys other) => other is Modifier m && m.Key == Key;
    }

    /// <summary>Modifier families tapped together: Ctrl+Alt.</summary>
    public sealed record Pair(ModifierFamilies Modifiers) : ShortcutKeys
    {
        public override ModifierFamilies Families => Modifiers;

        public override ShortcutKind Kind => ShortcutKind.ModifierPair;

        public override string Serialize() => FamiliesText(Modifiers);

        public override bool SameKeys(ShortcutKeys other) => other is Pair p && p.Modifiers == Modifiers;
    }

    /// <summary>Modifiers (maybe none) and one key, by set-1 scancode.</summary>
    public sealed record Chord(ModifierFamilies Modifiers, uint ScanCode, bool Extended, uint VirtualKey) : ShortcutKeys
    {
        public override ModifierFamilies Families => Modifiers;

        public override ShortcutKind Kind => Modifiers == ModifierFamilies.None ? ShortcutKind.SingleKey : ShortcutKind.KeyChord;

        public override string Serialize()
        {
            var scan = (Extended ? 0xE000u : 0u) | ScanCode;
            var key = string.Create(CultureInfo.InvariantCulture, $"sc{scan:x2}/{VirtualKey:x2}");
            return Modifiers == ModifierFamilies.None ? key : FamiliesText(Modifiers) + "+" + key;
        }

        public override bool SameKeys(ShortcutKeys other) =>
            other is Chord c && c.Modifiers == Modifiers && c.ScanCode == ScanCode && c.Extended == Extended;

        /// <summary>The same physical key, whatever the modifiers.</summary>
        public bool IsKey(uint scanCode, bool extended) => scanCode == ScanCode && extended == Extended;
    }
}
