using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Settings;

// Port of: the voice translation command settings of SettingsStorage (Diduny/Core/Storage/SettingsStorage.swift):
// voiceTranslationCommandsEnabled, voiceTranslationCommandPosition, voiceTranslationCommandTargets,
// voiceTranslationCommandLanguages.
public sealed partial class SettingsStore
{
    /// <summary>"Translate by voice"; default on.</summary>
    public bool VoiceTranslationCommandsEnabled
    {
        get => GetBool(Keys.VoiceTranslationCommandsEnabled) ?? true;
        set => Set(Keys.VoiceTranslationCommandsEnabled, value);
    }

    /// <summary>"Listen for the command"; default at the start and end.</summary>
    public VoiceTranslationCommandPosition VoiceTranslationCommandPosition
    {
        get => GetString(Keys.VoiceTranslationCommandPosition) switch
        {
            "endOnly" => VoiceTranslationCommandPosition.EndOnly,
            "anywhere" => VoiceTranslationCommandPosition.Anywhere,
            _ => VoiceTranslationCommandPosition.StartAndEnd,
        };
        set => Set(Keys.VoiceTranslationCommandPosition, value switch
        {
            VoiceTranslationCommandPosition.EndOnly => "endOnly",
            VoiceTranslationCommandPosition.Anywhere => "anywhere",
            _ => "startAndEnd",
        });
    }

    /// <summary>"Languages you can ask for"; default any supported language.</summary>
    public VoiceTranslationCommandTargets VoiceTranslationCommandTargets
    {
        get => GetString(Keys.VoiceTranslationCommandTargets) == "translationPairsOnly"
            ? VoiceTranslationCommandTargets.TranslationPairsOnly
            : VoiceTranslationCommandTargets.AnySupported;
        set => Set(Keys.VoiceTranslationCommandTargets, value == VoiceTranslationCommandTargets.TranslationPairsOnly ? "translationPairsOnly" : "anySupported");
    }

    /// <summary>Languages a spoken translation command may name.</summary>
    public IReadOnlySet<string> VoiceTranslationCommandLanguages => VoiceTranslationCommandTargets == VoiceTranslationCommandTargets.AnySupported
        ? new HashSet<string>(SupportedLanguage.CloudLanguageCodes)
        : new HashSet<string>(TranslationLanguagePairs.SelectMany(pair => new[] { pair.LanguageA, pair.LanguageB }));

    public static partial class Keys
    {
        public const string VoiceTranslationCommandsEnabled = "voiceTranslationCommandsEnabled";
        public const string VoiceTranslationCommandPosition = "voiceTranslationCommandPosition";
        public const string VoiceTranslationCommandTargets = "voiceTranslationCommandTargets";
    }
}
