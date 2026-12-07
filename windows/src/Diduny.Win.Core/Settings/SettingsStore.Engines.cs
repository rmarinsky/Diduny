using System.Text.Json.Nodes;
using Diduny.Win.Core.Engines;

namespace Diduny.Win.Core.Settings;

// Port of: the Whisper keys of SettingsStorage (Diduny/Core/Storage/SettingsStorage.swift) and the storage of
// ProviderDefaultsStore (Diduny/Core/Providers/ProviderDefaultsStore.swift). Spec 10 §9.4, §8.3, §17.1.
public sealed partial class SettingsStore
{
    public const string DefaultWhisperPrompt = "remove all uh, e, and other mimic words";

    /// <summary>Catalog name of the selected Whisper model; "" when none.</summary>
    public string SelectedWhisperModel
    {
        get => GetString(Keys.SelectedWhisperModel) ?? string.Empty;
        set => Set(Keys.SelectedWhisperModel, value ?? string.Empty);
    }

    /// <summary>A Whisper language code or "auto".</summary>
    public string WhisperLanguage
    {
        get => GetString(Keys.WhisperLanguage) is { Length: > 0 } language ? language : "auto";
        set => Set(Keys.WhisperLanguage, string.IsNullOrEmpty(value) ? "auto" : value);
    }

    public string WhisperPrompt
    {
        get => GetString(Keys.WhisperPrompt) ?? DefaultWhisperPrompt;
        set => Set(Keys.WhisperPrompt, value ?? string.Empty);
    }

    /// <summary>"30", "60", "120", "300", "600" seconds or "never".</summary>
    public string WhisperModelUnloadPolicy
    {
        get => GetString(Keys.WhisperModelUnloadPolicy) is { } policy && WhisperUnloadPolicies.Contains(policy) ? policy : "60";
        set => Set(Keys.WhisperModelUnloadPolicy, WhisperUnloadPolicies.Contains(value) ? value : "60");
    }

    public static readonly IReadOnlyList<string> WhisperUnloadPolicies = ["30", "60", "120", "300", "600", "never"];

    /// <summary>The idle time before the model is unloaded; null = keep loaded.</summary>
    public TimeSpan? WhisperModelUnloadAfter =>
        int.TryParse(WhisperModelUnloadPolicy, out var seconds) ? TimeSpan.FromSeconds(seconds) : null;

    /// <summary>A stored <c>sttJobDefault.*</c> value: <c>{"modelID":…,"providerID":…}</c> with sorted keys.</summary>
    public JobProviderSelection? GetJobSelection(string key) =>
        GetNode(key) is JsonObject obj
        && obj["providerID"] is JsonValue provider && provider.TryGetValue<string>(out var providerId)
            ? new JobProviderSelection(providerId, obj["modelID"] is JsonValue model && model.TryGetValue<string>(out var modelId) ? modelId : null)
            : null;

    public void SetJobSelection(string key, JobProviderSelection? selection)
    {
        if (selection is null)
        {
            SetNode(key, null);
            return;
        }

        var obj = new JsonObject();
        if (selection.ModelId is not null)
        {
            obj["modelID"] = selection.ModelId;
        }

        obj["providerID"] = selection.ProviderId;
        SetNode(key, obj);
    }

    public static partial class Keys
    {
        public const string SelectedWhisperModel = "selectedWhisperModel";
        public const string WhisperLanguage = "whisperLanguage";
        public const string WhisperPrompt = "whisperPrompt";
        public const string WhisperModelUnloadPolicy = "whisperModelUnloadPolicy";
    }
}
