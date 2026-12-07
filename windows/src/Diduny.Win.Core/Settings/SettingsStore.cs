using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Settings;

/// <summary>
/// settings.json (spec 08 section 9): one JSON object, written atomically, Mac key names. A missing key
/// means the default. Unknown keys are kept. On the first start the Mac first-run values are written
/// (<c>applyNewUserDefaultsIfMissing</c>), so both platforms behave the same.
/// </summary>
public sealed partial class SettingsStore
{
    private readonly string path;
    private readonly object gate = new();
    private readonly JsonObject root;

    private SettingsStore(string path, JsonObject root)
    {
        this.path = path;
        this.root = root;
    }

    public event Action<string>? Changed;

    public static SettingsStore Load(string path)
    {
        JsonObject root;
        try
        {
            root = File.Exists(path)
                ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? []
                : [];
        }
        catch (JsonException ex)
        {
            Log.App.Error($"settings.json unreadable {Log.Error(ex)} - keeping a copy and starting with defaults");
            File.Copy(path, path + ".broken", overwrite: true);
            root = [];
        }

        var store = new SettingsStore(path, root);
        store.ApplyNewUserDefaultsIfMissing();
        return store;
    }

    // Port of: SettingsStorage.applyNewUserDefaultsIfMissing (first-run values, spec 08 section 9).
    private void ApplyNewUserDefaultsIfMissing()
    {
        var changed = false;
        void Default(string key, JsonNode value)
        {
            if (!root.ContainsKey(key))
            {
                root[key] = value;
                changed = true;
            }
        }

        Default(Keys.PushToTalkKey, ModifierKey.RightAlt.SettingsName());
        Default(Keys.PushToTalkHoldEnabled, true);
        Default(Keys.PushToTalkToggleEnabled, true);
        Default(Keys.PushToTalkToggleTapCount, 2);
        Default(Keys.PushToTalkHoldStartDelaySeconds, 1.0);
        Default(Keys.TranslationPushToTalkKey, ModifierKey.RightShift.SettingsName());
        // Windows: always false. An 8-second Shift hold opens the Filter Keys prompt (DECISIONS v4).
        Default(Keys.TranslationPushToTalkHoldEnabled, false);
        Default(Keys.TranslationPushToTalkToggleEnabled, true);
        Default(Keys.TranslationPushToTalkToggleTapCount, 2);

        if (changed)
        {
            Save();
        }
    }

    public string AppLanguage
    {
        get => GetString(Keys.AppLanguage) ?? "system";
        set => Set(Keys.AppLanguage, value);
    }

    public bool AutoPaste
    {
        get => GetBool(Keys.AutoPaste) ?? true;
        set => Set(Keys.AutoPaste, value);
    }

    public ModifierKey PushToTalkKey
    {
        get => ModifierKeyExtensions.ParseSettingsName(GetString(Keys.PushToTalkKey) ?? "rightAlt");
        set => Set(Keys.PushToTalkKey, value.SettingsName());
    }

    public bool PushToTalkHoldEnabled
    {
        get => GetBool(Keys.PushToTalkHoldEnabled) ?? true;
        set => Set(Keys.PushToTalkHoldEnabled, value);
    }

    public bool PushToTalkToggleEnabled
    {
        get => GetBool(Keys.PushToTalkToggleEnabled) ?? true;
        set => Set(Keys.PushToTalkToggleEnabled, value);
    }

    /// <summary>Getter fallback 3 as on the Mac; first-run value 2.</summary>
    public int PushToTalkToggleTapCount
    {
        get => ValidTapCount(GetInt(Keys.PushToTalkToggleTapCount));
        set => Set(Keys.PushToTalkToggleTapCount, value);
    }

    public double PushToTalkHoldStartDelaySeconds
    {
        get => PushToTalkGesture.SanitizedHoldStartDelaySeconds(GetDouble(Keys.PushToTalkHoldStartDelaySeconds) ?? 1.0);
        set => Set(Keys.PushToTalkHoldStartDelaySeconds, PushToTalkGesture.SanitizedHoldStartDelaySeconds(value));
    }

    public ModifierKey TranslationPushToTalkKey
    {
        get => ModifierKeyExtensions.ParseSettingsName(GetString(Keys.TranslationPushToTalkKey) ?? "rightShift");
        set => Set(Keys.TranslationPushToTalkKey, value.SettingsName());
    }

    /// <summary>Windows: never on (DECISIONS v4, Filter Keys).</summary>
    public bool TranslationPushToTalkHoldEnabled => false;

    public bool TranslationPushToTalkToggleEnabled
    {
        get => GetBool(Keys.TranslationPushToTalkToggleEnabled) ?? true;
        set => Set(Keys.TranslationPushToTalkToggleEnabled, value);
    }

    public int TranslationPushToTalkToggleTapCount
    {
        get => ValidTapCount(GetInt(Keys.TranslationPushToTalkToggleTapCount));
        set => Set(Keys.TranslationPushToTalkToggleTapCount, value);
    }

    public bool EscapeCancelEnabled
    {
        get => GetBool(Keys.EscapeCancelEnabled) ?? true;
        set => Set(Keys.EscapeCancelEnabled, value);
    }

    public int EscapeCancelPressCount
    {
        get => ValidPressCount(GetInt(Keys.EscapeCancelPressCount), fallback: 3);
        set => Set(Keys.EscapeCancelPressCount, ValidPressCount(value, fallback: 3));
    }

    // Port of: SettingsStorage.validPressCount (Diduny/Core/Storage/SettingsStorage+Shortcuts.swift).
    // A value outside 1...3 reads as the fallback, not the nearest bound (so a stored 0 never means 1x).
    private static int ValidPressCount(int? value, int fallback) =>
        value is int v && v is >= 1 and <= 3 ? v : fallback;

    public bool EscapeCancelSaveAudio
    {
        get => GetBool(Keys.EscapeCancelSaveAudio) ?? true;
        set => Set(Keys.EscapeCancelSaveAudio, value);
    }

    public bool ForceSubmitEnabled
    {
        get => GetBool(Keys.ForceSubmitEnabled) ?? true;
        set => Set(Keys.ForceSubmitEnabled, value);
    }

    public bool InplaceTranslationEnabled
    {
        get => GetBool(Keys.InplaceTranslationEnabled) ?? true;
        set => Set(Keys.InplaceTranslationEnabled, value);
    }

    public bool PlaySoundOnCompletion
    {
        get => GetBool(Keys.PlaySoundOnCompletion) ?? true;
        set => Set(Keys.PlaySoundOnCompletion, value);
    }

    /// <summary>Windows stores it and the app writes the HKCU Run value (spec 08 section 9).</summary>
    public bool LaunchAtLogin
    {
        get => GetBool(Keys.LaunchAtLogin) ?? false;
        set => Set(Keys.LaunchAtLogin, value);
    }

    public MessageFormattingMode MessageFormattingMode
    {
        get => MessageFormatting.ParseMode(GetString(Keys.MessageFormattingMode));
        set => Set(Keys.MessageFormattingMode, value.SettingsName());
    }

    /// <summary>Preferred microphone (the MMDevice id). Null = System Default.</summary>
    public string? PreferredDeviceUid
    {
        get => GetString(Keys.PreferredDeviceUid);
        set => Set(Keys.PreferredDeviceUid, string.IsNullOrEmpty(value) ? null : value);
    }

    /// <summary>Port of: SettingsStorage.showLiveTranscriptModal ("Open the panel when a recording starts"); default true.</summary>
    public bool ShowLiveTranscriptModal
    {
        get => GetBool(Keys.ShowLiveTranscriptModal) ?? true;
        set => Set(Keys.ShowLiveTranscriptModal, value);
    }

    /// <summary>The stored proxy URL override (spec 07 section 1). Only dev and test builds read it; see <see cref="ProxyBaseUrl"/>.</summary>
    public string? ProxyBaseUrlOverride
    {
        get => GetString(Keys.ProxyBaseUrl);
        set => Set(Keys.ProxyBaseUrl, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    /// <summary>
    /// The proxy base URL for this channel: a valid http(s) override in dev and test builds, else the channel default.
    /// A trailing slash is trimmed (spec 07 section 1).
    /// </summary>
    public Uri ProxyBaseUrl(AppChannel channel)
    {
        if (channel.AllowsEndpointOverride()
            && ProxyBaseUrlOverride is string text
            && Uri.TryCreate(text.TrimEnd('/'), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return uri;
        }

        return channel.DefaultProxyBaseUrl();
    }

    public string? EdgePanelDockEdge
    {
        get => GetString(Keys.EdgePanelDockEdge);
        set => Set(Keys.EdgePanelDockEdge, value);
    }

    public double? EdgePanelDockOffset
    {
        get => GetDouble(Keys.EdgePanelDockOffset);
        set => Set(Keys.EdgePanelDockOffset, value);
    }

    /// <summary>Windows only (spec 04 section 3.1): the monitor device name of the dock.</summary>
    public string? EdgePanelDockMonitor
    {
        get => GetString(Keys.EdgePanelDockMonitor);
        set => Set(Keys.EdgePanelDockMonitor, value);
    }

    /// <summary>Windows only (spec 05 section 6.2): the close-to-tray toast showed once. Never reset by an update.</summary>
    public bool CloseToTrayToastShown
    {
        get => GetBool(Keys.CloseToTrayToastShown) ?? false;
        set => Set(Keys.CloseToTrayToastShown, value);
    }

    /// <summary>Spec 08 section 10: says at start whether a session exists, without reading secrets.</summary>
    public bool AuthSessionPresent
    {
        get => GetBool(Keys.AuthSessionPresent) ?? false;
        set => Set(Keys.AuthSessionPresent, value);
    }

    /// <summary>Spec 08 section 3.5. Missing or unknown reads as <c>forever</c>.</summary>
    public HistoryRetentionPolicy DictationTranslationHistoryRetentionPolicy
    {
        get => HistoryRetentionPolicyExtensions.ParseRawValue(GetString(Keys.DictationTranslationHistoryRetentionPolicy));
        set => Set(Keys.DictationTranslationHistoryRetentionPolicy, value.RawValue());
    }

    public HistoryRetentionPolicy MeetingHistoryRetentionPolicy
    {
        get => HistoryRetentionPolicyExtensions.ParseRawValue(GetString(Keys.MeetingHistoryRetentionPolicy));
        set => Set(Keys.MeetingHistoryRetentionPolicy, value.RawValue());
    }

    // Port of: SettingsStorage.historyRetentionPolicy(for:) (Diduny/Core/Storage/SettingsStorage.swift)
    public HistoryRetentionPolicy HistoryRetentionPolicyFor(RecordingType type) =>
        type.IsMeetingLike() ? MeetingHistoryRetentionPolicy : DictationTranslationHistoryRetentionPolicy;

    // Port of: SettingsStorage tap-count getters: missing or 0 reads as 3, the rest clamps to 2...3.
    private static int ValidTapCount(int? stored) => stored is int v && v != 0 ? Math.Clamp(v, 2, 3) : 3;

    public string? GetString(string key)
    {
        lock (gate)
        {
            return root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        }
    }

    public bool? GetBool(string key)
    {
        lock (gate)
        {
            return root[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        }
    }

    public int? GetInt(string key)
    {
        lock (gate)
        {
            if (root[key] is not JsonValue v)
            {
                return null;
            }

            if (v.TryGetValue<int>(out var i))
            {
                return i;
            }

            return v.TryGetValue<double>(out var d) && double.IsFinite(d) ? (int)d : null;
        }
    }

    public double? GetDouble(string key)
    {
        lock (gate)
        {
            if (root[key] is not JsonValue v)
            {
                return null;
            }

            if (v.TryGetValue<double>(out var d))
            {
                return d;
            }

            return v.TryGetValue<int>(out var i) ? i : null;
        }
    }

    public void Set<T>(string key, T? value)
    {
        lock (gate)
        {
            if (value is null)
            {
                root.Remove(key);
            }
            else
            {
                root[key] = JsonValue.Create(value);
            }

            Save();
        }

        Changed?.Invoke(key);
    }

    /// <summary>Atomic write: tmp file, flush to disk, replace.</summary>
    private void Save()
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tmp = path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            root.WriteTo(writer);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        File.Move(tmp, path, overwrite: true);
    }

    public static partial class Keys
    {
        public const string AppLanguage = "appLanguage";
        public const string AutoPaste = "autoPaste";
        public const string PushToTalkKey = "pushToTalkKey";
        public const string PushToTalkHoldEnabled = "pushToTalkHoldEnabled";
        public const string PushToTalkToggleEnabled = "pushToTalkToggleEnabled";
        public const string PushToTalkToggleTapCount = "pushToTalkToggleTapCount";
        public const string PushToTalkHoldStartDelaySeconds = "pushToTalkHoldStartDelaySeconds";
        public const string TranslationPushToTalkKey = "translationPushToTalkKey";
        public const string TranslationPushToTalkHoldEnabled = "translationPushToTalkHoldEnabled";
        public const string TranslationPushToTalkToggleEnabled = "translationPushToTalkToggleEnabled";
        public const string TranslationPushToTalkToggleTapCount = "translationPushToTalkToggleTapCount";
        public const string EscapeCancelEnabled = "escapeCancelEnabled";
        public const string EscapeCancelPressCount = "escapeCancelPressCount";
        public const string EscapeCancelSaveAudio = "escapeCancelSaveAudio";
        public const string ForceSubmitEnabled = "forceSubmitEnabled";
        public const string InplaceTranslationEnabled = "inplaceTranslationEnabled";
        public const string EdgePanelDockEdge = "edgePanelDockEdge";
        public const string EdgePanelDockOffset = "edgePanelDockOffset";
        public const string EdgePanelDockMonitor = "edgePanelDockMonitor";
        public const string CloseToTrayToastShown = "closeToTrayToastShown";
        public const string PlaySoundOnCompletion = "playSoundOnCompletion";
        public const string LaunchAtLogin = "launchAtLogin";
        public const string MessageFormattingMode = "messageFormattingMode";
        public const string PreferredDeviceUid = "preferredDeviceUID";
        public const string ShowLiveTranscriptModal = "showLiveTranscriptModal";
        public const string DictationTranslationHistoryRetentionPolicy = "dictationTranslationHistoryRetentionPolicy";
        public const string MeetingHistoryRetentionPolicy = "meetingHistoryRetentionPolicy";
        public const string ProxyBaseUrl = "proxyBaseURL";
        public const string AuthSessionPresent = "_diduny_auth_session_present";
    }
}
