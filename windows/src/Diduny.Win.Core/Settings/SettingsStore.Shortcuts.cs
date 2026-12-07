using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Settings;

/// <summary>Result of recording new keys for an action.</summary>
public enum ShortcutSaveStatus
{
    Saved,

    /// <summary>Another Diduny shortcut has these keys; the old keys stay.</summary>
    Duplicate,

    /// <summary>A system shortcut (DECISIONS 9); the old keys stay.</summary>
    SystemShortcut,
}

public readonly record struct ShortcutSaveResult(ShortcutSaveStatus Status, ShortcutAction? Other = null);

// Port of: SettingsStorage+Shortcuts (Diduny/Core/Storage/SettingsStorage+Shortcuts.swift) and the Settings > Shortcuts
// store (Diduny/Features/Settings/Shortcuts/SettingsShortcutsStore.swift), Windows keys. Push-to-talk keys keep the Mac
// key names (pushToTalkKey, translationPushToTalkKey); the other keys are Windows-only "<id>ShortcutKeys" texts.
public sealed partial class SettingsStore
{
    /// <summary>The keys of <paramref name="action"/>; the shortcuts.json default when none are stored. Null: no key.</summary>
    public ShortcutKeys? ShortcutKeysFor(ShortcutAction action) => action switch
    {
        ShortcutAction.Dictation => PushToTalkKey == ModifierKey.None ? null : new ShortcutKeys.Modifier(PushToTalkKey),
        ShortcutAction.VoiceTranslation => TranslationPushToTalkKey == ModifierKey.None ? null : new ShortcutKeys.Modifier(TranslationPushToTalkKey),
        _ => ShortcutKeys.Parse(GetString(KeysKey(action))) is { } stored && action.Accepts(stored)
            ? stored
            : action.HasDefault() ? ShortcutRules.Default(action) : null,
    };

    /// <summary>Removes the keys of an action without default keys (the additional shortcuts).</summary>
    public void ClearShortcutKeys(ShortcutAction action)
    {
        if (!action.HasDefault())
        {
            Set<string>(KeysKey(action), null);
        }
    }

    /// <summary>Every action's keys, for the duplicate check.</summary>
    public IReadOnlyDictionary<ShortcutAction, ShortcutKeys?> AllShortcutKeys() =>
        ShortcutActions.All.ToDictionary(a => a, ShortcutKeysFor);

    /// <summary>Saves new keys unless they are a system shortcut or another action's keys (spec 00-plan P2 exit check).</summary>
    // OPEN-QUESTION: a duplicate is refused with a warning and the old keys stay (Mac KeyboardShortcuts behaviour),
    // not swapped or cleared on the other action.
    public ShortcutSaveResult TrySetShortcutKeys(ShortcutAction action, ShortcutKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!action.Accepts(keys))
        {
            throw new ArgumentException("keys of another kind", nameof(keys));
        }

        if (ShortcutRules.IsSystemShortcut(keys))
        {
            return new(ShortcutSaveStatus.SystemShortcut);
        }

        if (ShortcutRules.DuplicateOf(action, keys, AllShortcutKeys()) is { } other)
        {
            return new(ShortcutSaveStatus.Duplicate, other);
        }

        switch (action, keys)
        {
            case (ShortcutAction.Dictation, ShortcutKeys.Modifier m):
                PushToTalkKey = m.Key;
                break;
            case (ShortcutAction.VoiceTranslation, ShortcutKeys.Modifier m):
                TranslationPushToTalkKey = m.Key;
                break;
            default:
                Set(KeysKey(action), keys.Serialize());
                break;
        }

        return new(ShortcutSaveStatus.Saved);
    }

    /// <summary>The action's switch. Off keeps its keys (spec 05 section 2.5). Dictation is on while hold or tap is on.</summary>
    public bool IsShortcutEnabled(ShortcutAction action) => action switch
    {
        ShortcutAction.Dictation => PushToTalkHoldEnabled || PushToTalkToggleEnabled,
        ShortcutAction.VoiceTranslation => TranslationPushToTalkToggleEnabled,
        ShortcutAction.TranslateInPlace => InplaceTranslationEnabled,
        ShortcutAction.SwapSelectionLayout => GetBool(Keys.TypingConvertEnabled) ?? true,
        ShortcutAction.Cancel => EscapeCancelEnabled,
        ShortcutAction.ForceSubmit => ForceSubmitEnabled,
        _ => GetBool(EnabledKey(action)) ?? true,
    };

    public void SetShortcutEnabled(ShortcutAction action, bool enabled)
    {
        switch (action)
        {
            case ShortcutAction.Dictation:
                PushToTalkToggleEnabled = enabled;
                PushToTalkHoldEnabled = enabled && ShortcutRules.HoldAllowed(PushToTalkKey);
                break;
            case ShortcutAction.VoiceTranslation:
                TranslationPushToTalkToggleEnabled = enabled;
                break;
            case ShortcutAction.TranslateInPlace:
                InplaceTranslationEnabled = enabled;
                break;
            case ShortcutAction.SwapSelectionLayout:
                Set(Keys.TypingConvertEnabled, enabled);
                break;
            case ShortcutAction.Cancel:
                EscapeCancelEnabled = enabled;
                break;
            case ShortcutAction.ForceSubmit:
                ForceSubmitEnabled = enabled;
                break;
            default:
                Set(EnabledKey(action), enabled);
                break;
        }
    }

    /// <summary>How many presses or taps fire the action (shortcuts.json taps or presses).</summary>
    public int ShortcutPressCount(ShortcutAction action)
    {
        var allowed = ShortcutRules.PressCounts(action);
        int Valid(int? stored, int fallback) => stored is int v && allowed.Contains(v) ? v : fallback;
        return action switch
        {
            ShortcutAction.Dictation => PushToTalkToggleTapCount,
            ShortcutAction.VoiceTranslation => TranslationPushToTalkToggleTapCount,
            ShortcutAction.Cancel => EscapeCancelPressCount,
            ShortcutAction.TranslateInPlace => Valid(GetInt(Keys.InplaceTranslationPressCount), DefaultPressCount(action)),
            ShortcutAction.SwapSelectionLayout => Valid(GetInt(Keys.TypingConvertPressCount), DefaultPressCount(action)),
            _ => Valid(GetInt(PressCountKey(action)), DefaultPressCount(action)),
        };
    }

    public void SetShortcutPressCount(ShortcutAction action, int count)
    {
        if (!ShortcutRules.PressCounts(action).Contains(count) && action is not (ShortcutAction.Dictation or ShortcutAction.VoiceTranslation))
        {
            return;
        }

        switch (action)
        {
            case ShortcutAction.Dictation:
                PushToTalkToggleTapCount = Math.Clamp(count, 2, 3);
                break;
            case ShortcutAction.VoiceTranslation:
                TranslationPushToTalkToggleTapCount = Math.Clamp(count, 2, 3);
                break;
            case ShortcutAction.Cancel:
                EscapeCancelPressCount = count;
                break;
            case ShortcutAction.TranslateInPlace:
                Set(Keys.InplaceTranslationPressCount, count);
                break;
            case ShortcutAction.SwapSelectionLayout:
                Set(Keys.TypingConvertPressCount, count);
                break;
            default:
                Set(PressCountKey(action), count);
                break;
        }
    }

    /// <summary>
    /// Apps Diduny ignores (spec 00-plan P2): while one of them is in front, Diduny's shortcuts do nothing and every key
    /// goes to the app. Process file names, lowercase ("winword.exe"). Never logged.
    /// </summary>
    public IReadOnlyList<string> ShortcutPassThroughApps
    {
        get => NormalizedApps(GetStringArray(Keys.ShortcutPassThroughApps) ?? []);
        set => SetStringArray(Keys.ShortcutPassThroughApps, NormalizedApps(value));
    }

    public static IReadOnlyList<string> NormalizedApps(IEnumerable<string> names) =>
        [.. names.Select(n => Path.GetFileName(n.Trim()).ToLowerInvariant()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal)];

    private static int DefaultPressCount(ShortcutAction action)
    {
        if (!action.HasDefault())
        {
            return 1;
        }

        var windows = ShortcutDefaults.Shared.Windows(action.Id())!.Value;
        return windows.TryGetProperty("taps", out var taps) ? taps.GetInt32() : windows.GetProperty("presses").GetInt32();
    }

    private static string KeysKey(ShortcutAction action) => action.Id() + "ShortcutKeys";

    private static string EnabledKey(ShortcutAction action) => action.Id() + "HotkeyEnabled";

    private static string PressCountKey(ShortcutAction action) => action.Id() + "PressCount";

    public static partial class Keys
    {
        public const string InplaceTranslationPressCount = "inplaceTranslationPressCount";
        public const string ShortcutPassThroughApps = "shortcutPassThroughApps";
    }
}
