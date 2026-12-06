namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage+Typing (Diduny/Core/Storage/SettingsStorage+Typing.swift), only the keys Convert reads in
// v1. The rest of the Typing settings come with the Papuga engine (P8).
public sealed partial class SettingsStore
{
    /// <summary>"Convert the selection to the other layout": on until the user turns it off.</summary>
    public bool TypingConvertEnabled
    {
        get => GetBool(Keys.TypingConvertEnabled) ?? true;
        set => Set(Keys.TypingConvertEnabled, value);
    }

    /// <summary>How many times the Convert pair is pressed together: 2 or 3 (1 reads as 2). Unset reads 2.</summary>
    public int TypingConvertPressCount
    {
        get => Math.Max(ValidPressCount(GetInt(Keys.TypingConvertPressCount), fallback: 2), 2);
        set => Set(Keys.TypingConvertPressCount, Math.Clamp(value, 1, 3));
    }

    /// <summary>The hint after a fix or a Convert ("Swapped"). Feeds Papuga's <c>autoFixToastEnabled</c>. Default on.</summary>
    public bool TypingUndoHintEnabled
    {
        get => GetBool(Keys.TypingUndoHintEnabled) ?? true;
        set => Set(Keys.TypingUndoHintEnabled, value);
    }

    public static partial class Keys
    {
        public const string TypingConvertEnabled = "typing.convertEnabled";
        public const string TypingConvertPressCount = "typing.convertPressCount";
        public const string TypingUndoHintEnabled = "typing.undoHintEnabled";
    }
}
