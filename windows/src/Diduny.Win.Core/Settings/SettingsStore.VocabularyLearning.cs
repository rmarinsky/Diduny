using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage+Typing typingLearnVocabulary, typingCustomReplaceRules
// (Diduny/Core/Storage/SettingsStorage+Typing.swift).
// P8 merge note (S5): S2 owns SettingsStore.Typing.cs and adds the Typing keys there. When S2's file defines
// TypingLearnVocabulary / TypingCustomReplaceRules, delete this file (S5 reads them through the same names).
public sealed partial class SettingsStore
{
    private static readonly JsonSerializerOptions RulesJson = new(JsonSerializerDefaults.Web);

    /// <summary>"Add words I keep typing to Vocabulary" (Mistyping page). Default on.</summary>
    public bool TypingLearnVocabulary
    {
        get => GetBool(Keys.TypingLearnVocabulary) ?? true;
        set => Set(Keys.TypingLearnVocabulary, value);
    }

    /// <summary>"Replace as you type" rules, newest first. Unreadable entries read as no rules.</summary>
    public IReadOnlyList<CustomAutoReplaceRule> TypingCustomReplaceRules
    {
        get
        {
            try
            {
                return GetNode(Keys.TypingCustomReplaceRules) is JsonArray array
                    ? array.Deserialize<List<CustomAutoReplaceRule>>(RulesJson) ?? []
                    : [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        set => SetNode(Keys.TypingCustomReplaceRules, JsonSerializer.SerializeToNode(value, RulesJson));
    }

    public static partial class Keys
    {
        public const string TypingLearnVocabulary = "typing.learnVocabulary";
        public const string TypingCustomReplaceRules = "typing.customReplaceRules";
    }
}
