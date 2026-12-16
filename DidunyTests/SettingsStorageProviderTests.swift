@testable import Diduny
import XCTest

final class SettingsStorageProviderTests: XCTestCase {
    private let transcriptionProviderKey = "transcriptionProvider"
    private let translationProviderKey = "translationProvider"
    private let meetingRealtimeKey = "meetingRealtimeTranscriptionEnabled"
    private let sessionPresentKey = "_diduny_auth_session_present"
    private let dictationRetentionKey = "dictationTranslationHistoryRetentionPolicy"
    private let meetingRetentionKey = "meetingHistoryRetentionPolicy"
    private let favoriteLanguagesKey = "favoriteLanguages"
    private let manualSpeechLanguageHintsKey = "manualSpeechLanguageHints"
    private let disabledDetectedSpeechLanguageHintsKey = "disabledDetectedSpeechLanguageHints"
    private let translationLanguageAKey = "translationLanguageA"
    private let translationLanguageBKey = "translationLanguageB"
    private let translationLanguagePairsKey = "translationLanguagePairs"
    private let defaultTranslationLanguagePairIDKey = "defaultTranslationLanguagePairID"
    private let lastUsedTranslationLanguagePairIDKey = "lastUsedTranslationLanguagePairID"
    private let translationTargetLanguagesKey = "translationTargetLanguages"
    private let voiceTranslationTargetLanguageKey = "voiceTranslationTargetLanguage"
    private let textTranslationSourceLanguageKey = "textTranslationSourceLanguage"
    private let textTranslationTargetLanguageKey = "textTranslationTargetLanguage"
    private var storedProvider: Any?
    private var storedTranslationProvider: Any?
    private var storedMeetingRealtime: Any?
    private var storedSessionPresent: Any?
    private var storedDictationRetention: Any?
    private var storedMeetingRetention: Any?
    private var storedFavoriteLanguages: Any?
    private var storedManualSpeechLanguageHints: Any?
    private var storedDisabledDetectedSpeechLanguageHints: Any?
    private var storedTranslationLanguageA: Any?
    private var storedTranslationLanguageB: Any?
    private var storedTranslationLanguagePairs: Any?
    private var storedDefaultTranslationLanguagePairID: Any?
    private var storedLastUsedTranslationLanguagePairID: Any?
    private var storedTranslationTargetLanguages: Any?
    private var storedVoiceTranslationTargetLanguage: Any?
    private var storedTextTranslationSourceLanguage: Any?
    private var storedTextTranslationTargetLanguage: Any?

    func test_appLanguageUsesSystemUnlessAnAppOverrideIsSelected() throws {
        let name = "diduny.localization-test.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        XCTAssertEqual(AppLanguage.preference(in: defaults, domain: name), .system)
        AppLanguage.ukrainian.save(to: defaults)
        // Read the stored domain: a launch argument such as -testLanguage overrides AppleLanguages in lookups.
        XCTAssertEqual(defaults.persistentDomain(forName: name)?["AppleLanguages"] as? [String], ["uk", "en"])
        XCTAssertEqual(AppLanguage.preference(in: defaults, domain: name), .ukrainian)
        AppLanguage.english.save(to: defaults)
        XCTAssertEqual(AppLanguage.preference(in: defaults, domain: name), .english)
        AppLanguage.system.save(to: defaults)
        XCTAssertNil(defaults.persistentDomain(forName: name)?["AppleLanguages"])
        XCTAssertEqual(AppLanguage.preference(in: defaults, domain: name), .system)
    }

    func test_localizationBundlesContainTypedPaymentAndRecordingMessages() throws {
        let ukPath = try XCTUnwrap(Bundle.main.path(forResource: "uk", ofType: "lproj"))
        let uk = try XCTUnwrap(Bundle(path: ukPath))
        XCTAssertEqual(uk.localizedString(forKey: "Send Code", value: nil, table: nil), "Надіслати код")
        XCTAssertEqual(uk.localizedString(forKey: "%lld recordings", value: nil, table: nil), "Записів: %lld")
        XCTAssertEqual(
            String(format: uk.localizedString(forKey: "%lld recordings", value: nil, table: nil), 3),
            "Записів: 3"
        )
        XCTAssertEqual(Bundle.preferredLocalizations(from: ["en", "uk"], forPreferences: ["uk-UA"]).first, "uk")
        XCTAssertEqual(Bundle.preferredLocalizations(from: ["en", "uk"], forPreferences: ["en-GB"]).first, "en")
        XCTAssertEqual(Bundle.preferredLocalizations(from: ["en", "uk"], forPreferences: ["de-DE"]).first, "en")
    }

    func test_messageModeDefaultsToChatAndControlsPreparedDeliveryText() {
        let key = "messageFormattingMode"
        let stored = UserDefaults.standard.object(forKey: key)
        defer { restore(stored, key: key) }
        UserDefaults.standard.removeObject(forKey: key)
        XCTAssertEqual(SettingsStorage.shared.messageFormattingMode, .chat)
        XCTAssertEqual(ClipboardService.preparedMessageText("Так."), "так")
        XCTAssertEqual(ClipboardService.preparedText("Так."), "Так.")
        SettingsStorage.shared.messageFormattingMode = .normal
        XCTAssertEqual(UserDefaults.standard.string(forKey: key), "normal")
        XCTAssertEqual(ClipboardService.preparedMessageText("Так."), "Так.")
        UserDefaults.standard.set("unknown", forKey: key)
        XCTAssertEqual(SettingsStorage.shared.messageFormattingMode, .chat)
    }

    func test_unitTestsUseIsolatedPreferencesDomain() throws {
        // CI hosts the tests in a Debug build with its own bundle ID, never in Diduny DEV or Diduny.
        guard ProcessInfo.processInfo.environment["DIDUNY_UI_TESTS"] != nil else { throw XCTSkip("Checked on CI only.") }
        XCTAssertFalse(UITestHarness.realBundleIDs.contains(Bundle.main.bundleIdentifier ?? ""))
    }

    func test_meetingLocalLivePreview_defaultsOnAndPersistsOff() {
        let key = "meetingLocalLivePreviewEnabled"
        let stored = UserDefaults.standard.object(forKey: key)
        defer { restore(stored, key: key) }

        UserDefaults.standard.removeObject(forKey: key)
        XCTAssertTrue(SettingsStorage.shared.meetingLocalLivePreviewEnabled)

        SettingsStorage.shared.meetingLocalLivePreviewEnabled = false
        XCTAssertFalse(SettingsStorage.shared.meetingLocalLivePreviewEnabled)
    }

    func test_meetingsAreGroupedWithSettingsNavigation() {
        XCTAssertTrue(MainSection.settingsItems.contains(.meetings))
        XCTAssertFalse(MainSection.mainItems.contains(.meetings))
    }

    func test_persistedFirstUseDetectionUsesProviderShortcutOrAutoPaste() {
        let defaults = UserDefaults.standard
        let keys = ["transcriptionProvider", "pushToTalkKey", "autoPaste"]
        let storedValues = keys.map { defaults.object(forKey: $0) }
        defer {
            zip(keys, storedValues).forEach { restore($0.1, key: $0.0) }
        }

        keys.forEach { defaults.removeObject(forKey: $0) }
        XCTAssertFalse(SettingsStorage.hasPersistedFirstUseState)

        for key in keys {
            defaults.set("persisted", forKey: key)
            XCTAssertTrue(SettingsStorage.hasPersistedFirstUseState)
            defaults.removeObject(forKey: key)
        }
    }

    func test_newUserDefaults_doNotOverwritePersistedSettings() {
        let defaults = UserDefaults.standard
        let onboardingKey = "onboarding.completed"
        let meetingHotkeyMigrationKey = "didMigrateMeetingHotkeySinglePress"
        let keys = [
            "pushToTalkKey",
            "pushToTalkHoldEnabled",
            "pushToTalkToggleEnabled",
            "translationPushToTalkKey",
            "translationPushToTalkHoldEnabled",
            "translationPushToTalkToggleEnabled",
            "pushToTalkHoldStartDelaySeconds",
            "translationPushToTalkHoldStartDelaySeconds",
            "pushToTalkToggleTapCount",
            "translationPushToTalkToggleTapCount",
            "autoPaste",
            "transcriptionProvider",
            "playSoundOnCompletion",
            "typingSpeedWordsPerMinute"
        ]
        let storedValues = keys.map { defaults.object(forKey: $0) }
        let storedOnboarding = defaults.object(forKey: onboardingKey)
        let storedMeetingHotkeyMigration = defaults.object(forKey: meetingHotkeyMigrationKey)
        defer {
            zip(keys, storedValues).forEach { restore($0.1, key: $0.0) }
            restore(storedOnboarding, key: onboardingKey)
            restore(storedMeetingHotkeyMigration, key: meetingHotkeyMigrationKey)
        }

        keys.forEach { defaults.removeObject(forKey: $0) }
        defaults.removeObject(forKey: onboardingKey)
        defaults.removeObject(forKey: meetingHotkeyMigrationKey)
        SettingsStorage.shared.pushToTalkKey = .rightShift
        SettingsStorage.shared.pushToTalkHoldEnabled = false
        SettingsStorage.shared.translationPushToTalkKey = .leftOption
        SettingsStorage.shared.autoPaste = false
        SettingsStorage.shared.transcriptionProvider = .local
        SettingsStorage.shared.typingSpeedWordsPerMinute = 85

        SettingsStorage.shared.applyNewUserDefaultsIfMissing()

        XCTAssertEqual(SettingsStorage.shared.pushToTalkKey, .rightShift)
        XCTAssertFalse(SettingsStorage.shared.pushToTalkHoldEnabled)
        XCTAssertEqual(SettingsStorage.shared.translationPushToTalkKey, .leftOption)
        XCTAssertFalse(SettingsStorage.shared.autoPaste)
        XCTAssertEqual(SettingsStorage.shared.transcriptionProvider, .local)
        XCTAssertEqual(SettingsStorage.shared.typingSpeedWordsPerMinute, 85)
    }

    func test_newUserDefaults_fillMissingCloudCopyOnlyDictationSettings() {
        let defaults = UserDefaults.standard
        let keys = [
            "pushToTalkKey",
            "pushToTalkHoldEnabled",
            "pushToTalkToggleEnabled",
            "pushToTalkToggleTapCount",
            "translationPushToTalkKey",
            "translationPushToTalkHoldEnabled",
            "translationPushToTalkToggleEnabled",
            "translationPushToTalkToggleTapCount",
            "autoPaste",
            "transcriptionProvider"
        ]
        let storedValues = keys.map { defaults.object(forKey: $0) }
        defer {
            zip(keys, storedValues).forEach { restore($0.1, key: $0.0) }
        }

        keys.forEach { defaults.removeObject(forKey: $0) }

        SettingsStorage.shared.applyNewUserDefaultsIfMissing()

        XCTAssertEqual(SettingsStorage.shared.pushToTalkKey, .rightOption)
        XCTAssertTrue(SettingsStorage.shared.pushToTalkHoldEnabled)
        XCTAssertTrue(SettingsStorage.shared.pushToTalkToggleEnabled)
        XCTAssertEqual(SettingsStorage.shared.pushToTalkToggleTapCount, 2)
        XCTAssertEqual(SettingsStorage.shared.translationPushToTalkKey, .rightShift)
        XCTAssertFalse(SettingsStorage.shared.translationPushToTalkHoldEnabled)
        XCTAssertTrue(SettingsStorage.shared.translationPushToTalkToggleEnabled)
        XCTAssertEqual(SettingsStorage.shared.translationPushToTalkToggleTapCount, 2)
        XCTAssertTrue(SettingsStorage.shared.autoPaste)
        XCTAssertEqual(SettingsStorage.shared.transcriptionProvider, .cloud)
    }

    override func setUp() {
        super.setUp()
        storedProvider = UserDefaults.standard.object(forKey: transcriptionProviderKey)
        storedTranslationProvider = UserDefaults.standard.object(forKey: translationProviderKey)
        storedMeetingRealtime = UserDefaults.standard.object(forKey: meetingRealtimeKey)
        storedSessionPresent = UserDefaults.standard.object(forKey: sessionPresentKey)
        storedDictationRetention = UserDefaults.standard.object(forKey: dictationRetentionKey)
        storedMeetingRetention = UserDefaults.standard.object(forKey: meetingRetentionKey)
        storedFavoriteLanguages = UserDefaults.standard.object(forKey: favoriteLanguagesKey)
        storedManualSpeechLanguageHints = UserDefaults.standard.object(forKey: manualSpeechLanguageHintsKey)
        storedDisabledDetectedSpeechLanguageHints = UserDefaults.standard.object(
            forKey: disabledDetectedSpeechLanguageHintsKey
        )
        storedTranslationLanguageA = UserDefaults.standard.object(forKey: translationLanguageAKey)
        storedTranslationLanguageB = UserDefaults.standard.object(forKey: translationLanguageBKey)
        storedTranslationLanguagePairs = UserDefaults.standard.object(forKey: translationLanguagePairsKey)
        storedDefaultTranslationLanguagePairID = UserDefaults.standard.object(
            forKey: defaultTranslationLanguagePairIDKey
        )
        storedLastUsedTranslationLanguagePairID = UserDefaults.standard.object(
            forKey: lastUsedTranslationLanguagePairIDKey
        )
        storedTranslationTargetLanguages = UserDefaults.standard.object(forKey: translationTargetLanguagesKey)
        storedVoiceTranslationTargetLanguage = UserDefaults.standard.object(forKey: voiceTranslationTargetLanguageKey)
        storedTextTranslationSourceLanguage = UserDefaults.standard.object(forKey: textTranslationSourceLanguageKey)
        storedTextTranslationTargetLanguage = UserDefaults.standard.object(forKey: textTranslationTargetLanguageKey)
    }

    override func tearDown() {
        restore(storedProvider, key: transcriptionProviderKey)
        restore(storedTranslationProvider, key: translationProviderKey)
        restore(storedMeetingRealtime, key: meetingRealtimeKey)
        restore(storedSessionPresent, key: sessionPresentKey)
        restore(storedDictationRetention, key: dictationRetentionKey)
        restore(storedMeetingRetention, key: meetingRetentionKey)
        restore(storedFavoriteLanguages, key: favoriteLanguagesKey)
        restore(storedManualSpeechLanguageHints, key: manualSpeechLanguageHintsKey)
        restore(storedDisabledDetectedSpeechLanguageHints, key: disabledDetectedSpeechLanguageHintsKey)
        restore(storedTranslationLanguageA, key: translationLanguageAKey)
        restore(storedTranslationLanguageB, key: translationLanguageBKey)
        restore(storedTranslationLanguagePairs, key: translationLanguagePairsKey)
        restore(storedDefaultTranslationLanguagePairID, key: defaultTranslationLanguagePairIDKey)
        restore(storedLastUsedTranslationLanguagePairID, key: lastUsedTranslationLanguagePairIDKey)
        restore(storedTranslationTargetLanguages, key: translationTargetLanguagesKey)
        restore(storedVoiceTranslationTargetLanguage, key: voiceTranslationTargetLanguageKey)
        restore(storedTextTranslationSourceLanguage, key: textTranslationSourceLanguageKey)
        restore(storedTextTranslationTargetLanguage, key: textTranslationTargetLanguageKey)
        super.tearDown()
    }

    func test_endpointOverridesAreIgnoredInReleaseAndNeedHttpsElsewhere() {
        let release = { SettingsStorage.acceptedEndpointOverride($0, allowsOverride: false) }
        let dev = { SettingsStorage.acceptedEndpointOverride($0, allowsOverride: true) }

        XCTAssertNil(release("https://staging.example.com"))
        XCTAssertEqual(dev("https://staging.example.com"), "https://staging.example.com")
        XCTAssertEqual(dev("http://localhost:3000"), "http://localhost:3000")
        XCTAssertEqual(dev("http://127.0.0.1:3000/api/v1/config"), "http://127.0.0.1:3000/api/v1/config")
        XCTAssertNil(dev("http://evil.example.com"))
        XCTAssertNil(dev("ftp://localhost"))
        XCTAssertNil(dev("not a url"))
        XCTAssertNil(dev(nil))
    }

    func test_defaultTranscriptionProvider_isCloud() {
        UserDefaults.standard.removeObject(forKey: transcriptionProviderKey)

        XCTAssertEqual(SettingsStorage.shared.transcriptionProvider, .cloud)
    }

    func test_defaultMeetingSuggestionsEnabled_isTrue() {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer { restore(storedValue, key: key) }
        UserDefaults.standard.removeObject(forKey: key)

        XCTAssertTrue(SettingsStorage.shared.meetingSuggestionsEnabled)
    }

    func test_explicitlyDisabledMeetingSuggestions_areNotOverwrittenByDefaults() {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer { restore(storedValue, key: key) }
        SettingsStorage.shared.meetingSuggestionsEnabled = false

        SettingsStorage.shared.applyNewUserDefaultsIfMissing()

        XCTAssertFalse(SettingsStorage.shared.meetingSuggestionsEnabled)
    }

    func test_changingMeetingSuggestionsSetting_postsNotification() {
        let key = "meetingSuggestionsEnabled"
        let storedValue = UserDefaults.standard.object(forKey: key)
        defer { restore(storedValue, key: key) }
        let changed = expectation(description: "meeting suggestion setting changed")
        let observer = NotificationCenter.default.addObserver(
            forName: .meetingSuggestionsEnabledChanged,
            object: nil,
            queue: nil
        ) { _ in
            changed.fulfill()
        }
        defer { NotificationCenter.default.removeObserver(observer) }

        SettingsStorage.shared.meetingSuggestionsEnabled = false

        wait(for: [changed], timeout: 0.1)
    }

    func test_defaultMeetingRealtimeTranscription_followsTranscriptionProvider() {
        UserDefaults.standard.removeObject(forKey: meetingRealtimeKey)
        SettingsStorage.shared.transcriptionProvider = .cloud

        XCTAssertTrue(SettingsStorage.shared.meetingRealtimeTranscriptionEnabled)

        SettingsStorage.shared.transcriptionProvider = .local
        XCTAssertFalse(SettingsStorage.shared.meetingRealtimeTranscriptionEnabled)
    }

    func test_explicitLocalMeetingMode_isPreservedWhenOtherProvidersUseCloud() {
        UserDefaults.standard.set(TranscriptionProvider.cloud.rawValue, forKey: transcriptionProviderKey)
        UserDefaults.standard.set(TranscriptionProvider.cloud.rawValue, forKey: translationProviderKey)
        UserDefaults.standard.set(false, forKey: meetingRealtimeKey)

        XCTAssertFalse(SettingsStorage.shared.meetingRealtimeTranscriptionEnabled)
    }

    func test_explicitLocalTranscriptionProvider_isPreserved() {
        UserDefaults.standard.set(TranscriptionProvider.local.rawValue, forKey: transcriptionProviderKey)

        XCTAssertEqual(SettingsStorage.shared.transcriptionProvider, .local)
    }

    /// Decision 12 DEFAULT: Processing writes what "Use one engine for everything" writes; legacy keys stay.
    func test_menuBarProcessingModeSelection_updatesDisplayedAndStoredProviders() {
        let suite = "MenuBarProcessing.\(UUID().uuidString)"
        let settings = SettingsStorage(defaults: UserDefaults(suiteName: suite)!)
        defer { UserDefaults().removePersistentDomain(forName: suite) }
        settings.transcriptionProvider = .local
        var selection = MenuBarProcessingModeSelection(settings: settings)

        selection.select(.local)
        XCTAssertEqual(selection.provider, .local)
        for job in [STTJob.dictation, .dictationTranslation, .file] {
            XCTAssertEqual(settings.modeDefaults.engine(for: job), .whisper, "\(job)")
        }
        // Meeting translation is cloud only, so Local leaves it on Diduny Cloud.
        XCTAssertEqual(settings.modeDefaults.engine(for: .meetingTranslation), .didunyCloud)
        XCTAssertEqual(settings.modeDefaults.meetingStartsIn, .thisMac)
        XCTAssertEqual(settings.modeDefaults.engine(for: .thisMac), .whisper)

        selection.select(.cloud)
        XCTAssertEqual(selection.provider, .cloud)
        for job in [STTJob.dictation, .dictationTranslation, .meetingTranslation] {
            XCTAssertEqual(settings.modeDefaults.engine(for: job), .didunyCloud, "\(job)")
        }
        XCTAssertEqual(settings.modeDefaults.engine(for: .file), .whisper, "Files keep an engine on this Mac")
        XCTAssertEqual(settings.modeDefaults.meetingStartsIn, .cloud)
        XCTAssertEqual(settings.modeDefaults.engine(for: .cloud), .didunyCloud)
        XCTAssertEqual(settings.transcriptionProvider, .local, "legacy key is not written")

        settings.modeDefaults.apply([.engine(.dictation, JobProviderSelection(providerID: "parakeet-v3"))])
        XCTAssertNil(MenuBarProcessingModeSelection(settings: settings).provider, "different per mode shows no tick")
    }

    func test_defaultHistoryRetentionPolicies_areForever() {
        UserDefaults.standard.removeObject(forKey: dictationRetentionKey)
        UserDefaults.standard.removeObject(forKey: meetingRetentionKey)

        XCTAssertEqual(SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy, .forever)
        XCTAssertEqual(SettingsStorage.shared.meetingHistoryRetentionPolicy, .forever)
    }

    func test_explicitHistoryRetentionPolicies_arePreserved() {
        SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .days30
        SettingsStorage.shared.meetingHistoryRetentionPolicy = .year1

        XCTAssertEqual(SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy, .days30)
        XCTAssertEqual(SettingsStorage.shared.meetingHistoryRetentionPolicy, .year1)
    }

    func test_invalidHistoryRetentionPolicy_fallsBackToForever() {
        UserDefaults.standard.set("invalid", forKey: dictationRetentionKey)
        UserDefaults.standard.set("invalid", forKey: meetingRetentionKey)

        XCTAssertEqual(SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy, .forever)
        XCTAssertEqual(SettingsStorage.shared.meetingHistoryRetentionPolicy, .forever)
    }

    func test_historyRetentionPolicy_routesRecordingTypesToExpectedBuckets() {
        SettingsStorage.shared.dictationTranslationHistoryRetentionPolicy = .days7
        SettingsStorage.shared.meetingHistoryRetentionPolicy = .days90

        XCTAssertEqual(SettingsStorage.shared.historyRetentionPolicy(for: .voice), .days7)
        XCTAssertEqual(SettingsStorage.shared.historyRetentionPolicy(for: .translation), .days7)
        XCTAssertEqual(SettingsStorage.shared.historyRetentionPolicy(for: .fileTranscription), .days7)
        XCTAssertEqual(SettingsStorage.shared.historyRetentionPolicy(for: .meeting), .days90)
        XCTAssertEqual(SettingsStorage.shared.historyRetentionPolicy(for: .meetingTranslation), .days90)
    }

    func test_keyboardLanguageDetector_prefersInputSourceLanguagesAndNormalizes() {
        let codes = KeyboardLanguageDetector.languageCodes(
            inputSourceLanguages: ["en-US", "uk-UA", "zz-ZZ", "EN"],
            inputSourceID: "com.apple.keylayout.French",
            localizedName: "French"
        )

        XCTAssertEqual(codes, ["en", "uk"])
    }

    func test_keyboardLanguageDetector_fallsBackToInputSourceMetadata() {
        XCTAssertEqual(
            KeyboardLanguageDetector.languageCodes(
                inputSourceLanguages: [],
                inputSourceID: "com.apple.keylayout.Ukrainian-PC",
                localizedName: "Ukrainian - PC"
            ),
            ["uk"]
        )
        XCTAssertEqual(
            KeyboardLanguageDetector.languageCodes(
                inputSourceLanguages: [],
                inputSourceID: "com.apple.keylayout.Unsupported",
                localizedName: "Unsupported"
            ),
            []
        )
    }

    func test_keyboardLanguageDetector_ignoresBloatedLanguagePropertyForKnownLayout() {
        let codes = KeyboardLanguageDetector.languageCodes(
            inputSourceLanguages: ["gl", "hi", "id", "it", "ms", "no", "pt", "sq", "sv"],
            inputSourceID: "com.apple.keylayout.US",
            localizedName: "U.S."
        )

        XCTAssertEqual(codes, ["en"])
    }

    func test_translationTargets_defaultFromLegacyPairAndFavoriteLanguages() throws {
        let (defaults, storage) = try isolatedStorage()
        defaults.set("en", forKey: translationLanguageAKey)
        defaults.set("uk", forKey: translationLanguageBKey)
        defaults.set(["en", "fr", "es"], forKey: favoriteLanguagesKey)

        XCTAssertEqual(storage.translationTargetLanguages, ["en", "uk", "fr", "es"])
        XCTAssertEqual(storage.voiceTranslationTargetLanguage, "uk")
        // Your languages come from the pair; favorites are only the fallback when no pair is stored.
        XCTAssertEqual(storage.yourLanguages, ["en", "uk"])
        XCTAssertEqual(storage.offeredTranslationPairs, [TranslationLanguagePair(languageA: "en", languageB: "uk")])
        // Unset, the target is the first of Your languages; the migration keeps Language B for existing users.
        XCTAssertEqual(storage.defaultTranslationTargetLanguage, "en")
        SettingsMigration.migrateLanguages(defaults: defaults)
        XCTAssertEqual(storage.defaultTranslationTargetLanguage, "uk")
    }

    func test_translationPairs_migrateFromLegacyPair() {
        resetLanguageDefaults()
        UserDefaults.standard.set("en-US", forKey: translationLanguageAKey)
        UserDefaults.standard.set("uk-UA", forKey: translationLanguageBKey)

        XCTAssertEqual(
            SettingsStorage.shared.translationLanguagePairs,
            [TranslationLanguagePair(languageA: "en", languageB: "uk")]
        )
        XCTAssertEqual(SettingsStorage.shared.defaultTranslationLanguagePair.displayLabel, "EN ⇄ UK")
    }

    func test_speechHints_areYourLanguagesInOrder() throws {
        let (_, storage) = try isolatedStorage()
        storage.yourLanguages = ["fr", "EN", "invalid"]

        XCTAssertEqual(storage.speechLanguageHints, ["fr", "en"])
    }

    func test_translationPairResolver_usesKeyboardDefaultLastUsedAndFallbacks() throws {
        let (_, storage) = try isolatedStorage()
        let englishUkrainian = TranslationLanguagePair(languageA: "en", languageB: "uk")
        let englishPolish = TranslationLanguagePair(languageA: "en", languageB: "pl")
        let germanFrench = TranslationLanguagePair(languageA: "de", languageB: "fr")
        storage.translationLanguagePairs = [englishUkrainian, englishPolish, germanFrench]

        storage.defaultTranslationLanguagePairID = englishUkrainian.id
        storage.lastUsedTranslationLanguagePairID = englishPolish.id
        XCTAssertEqual(
            storage.resolveTranslationLanguagePair(currentKeyboardLanguage: "en-US"),
            englishUkrainian
        )
        XCTAssertEqual(storage.translationPair, englishUkrainian)

        storage.defaultTranslationLanguagePairID = germanFrench.id
        XCTAssertEqual(
            storage.resolveTranslationLanguagePair(currentKeyboardLanguage: "en-US"),
            englishPolish
        )
        // The one pair (plan 3.4) replaces the last-used tie-break: it is the default pair,
        // whatever the keyboard or the last recording used.
        XCTAssertEqual(storage.translationPair, germanFrench)

        storage.lastUsedTranslationLanguagePairID = nil
        XCTAssertEqual(
            storage.resolveTranslationLanguagePair(currentKeyboardLanguage: "en-US"),
            englishUkrainian
        )

        XCTAssertEqual(
            storage.resolveTranslationLanguagePair(currentKeyboardLanguage: "it-IT"),
            germanFrench
        )
        XCTAssertEqual(storage.translationPair, germanFrench)
    }

    func test_translationLanguageHints_includeSpeechHintsAndPairLanguages() throws {
        let (_, storage) = try isolatedStorage()
        storage.yourLanguages = ["pl"]
        let pair = TranslationLanguagePair(languageA: "en", languageB: "uk")

        let hints = storage.translationLanguageHints(for: pair)

        XCTAssertEqual(hints, ["pl", "en", "uk"])
    }

    func test_cloudTranscriptionConfig_includesStrictLanguageHints() {
        let config = CloudTranscriptionService.makeTranscriptionConfig(
            languageConfig: CloudLanguageConfig(hints: ["en", "uk"], strict: false)
        )

        XCTAssertEqual(config["mode"] as? String, "transcribe")
        XCTAssertEqual(config["language_hints"] as? [String], ["en", "uk"])
        XCTAssertEqual(config["language_hints_strict"] as? Bool, true)
    }

    func test_cloudTranscriptionConfig_sendsFillerWordsOnlyWhenSet() {
        let language = CloudLanguageConfig(hints: [], strict: false)
        let withWords = CloudTranscriptionService.makeTranscriptionConfig(languageConfig: language, fillerWords: ["ну", "тіпа"])
        XCTAssertEqual(withWords["fillerWords"] as? [String], ["ну", "тіпа"])
        XCTAssertNil(CloudTranscriptionService.makeTranscriptionConfig(languageConfig: language)["fillerWords"])
    }

    func test_cloudTwoWayTranslationConfig_includesPairAndStrictLanguageHints() {
        let pair = TranslationLanguagePair(languageA: "en", languageB: "uk")
        let config = CloudTranscriptionService.makeTwoWayTranslationConfig(
            languagePair: pair,
            languageConfig: CloudLanguageConfig(hints: ["pl", "en", "uk"], strict: true)
        )
        let translation = config["translation"] as? [String: Any]

        XCTAssertEqual(config["mode"] as? String, "translate")
        XCTAssertEqual(config["language_hints"] as? [String], ["pl", "en", "uk"])
        XCTAssertEqual(config["language_hints_strict"] as? Bool, true)
        XCTAssertEqual(translation?["type"] as? String, "two_way")
        XCTAssertEqual(translation?["language_a"] as? String, "en")
        XCTAssertEqual(translation?["language_b"] as? String, "uk")
    }

    func test_oneWayTranslationAllowsTargetLanguageSpeechWithStrictSourceHints() {
        let config = CloudTranscriptionService.makeOneWayTranslationConfig(
            targetLanguage: "en",
            languageConfig: CloudLanguageConfig(hints: ["uk"], strict: true)
        )
        XCTAssertEqual(config["language_hints"] as? [String], ["uk", "en"])
        XCTAssertEqual(config["language_hints_strict"] as? Bool, true)
        XCTAssertEqual(config["translation"] as? [String: String], ["type": "one_way", "target_language": "en"])
    }

    func test_oneWayTranslationPreservesAutomaticSourceLanguageDetection() {
        let config = CloudTranscriptionService.makeOneWayTranslationConfig(
            targetLanguage: "en",
            languageConfig: CloudLanguageConfig(hints: [], strict: false)
        )
        XCTAssertNil(config["language_hints"])
        XCTAssertNil(config["language_hints_strict"])
    }

    func test_resolveLanguageConfig_trimsForcedHintsAndTreatsThemAsStrict() {
        let config = CloudTranscriptionService.resolveLanguageConfig(forcedLanguageHints: [" pl ", "", "en"])

        XCTAssertEqual(config.hints, ["pl", "en"])
        XCTAssertTrue(config.strict)
    }

    func test_realtimeTranslationConfig_includesTwoWayPayloadAndStrictLanguageHints() {
        let config = CloudRealtimeService.makeConnectionConfig(
            languageHints: ["en", "uk"],
            strictLanguageHints: false,
            audioConfig: .defaultPCM16kMono,
            translationConfig: RealtimeTranslationConfig(mode: .twoWay(languageA: "en", languageB: "uk")),
            enableSpeakerDiarization: false
        )
        let translation = config["translation"] as? [String: Any]

        XCTAssertEqual(config["language_hints"] as? [String], ["en", "uk"])
        XCTAssertEqual(config["language_hints_strict"] as? Bool, true)
        XCTAssertEqual(translation?["type"] as? String, "two_way")
        XCTAssertEqual(translation?["language_a"] as? String, "en")
        XCTAssertEqual(translation?["language_b"] as? String, "uk")
    }

    func test_translationTargetSetterNormalizesAndAddsToShortlist() throws {
        let (defaults, storage) = try isolatedStorage()
        defaults.set(["uk"], forKey: translationTargetLanguagesKey)
        defaults.removeObject(forKey: voiceTranslationTargetLanguageKey)

        storage.voiceTranslationTargetLanguage = " FR "

        XCTAssertEqual(storage.voiceTranslationTargetLanguage, "fr")
        XCTAssertEqual(storage.translationTargetLanguages, ["uk", "fr"])

        // The one default target: normalized, and added to Your languages (the new shortlist).
        storage.defaultTranslationTargetLanguage = " DE "
        XCTAssertEqual(storage.defaultTranslationTargetLanguage, "de")
        XCTAssertEqual(storage.yourLanguages, ["en", "uk", "de"])
    }

    func test_textTranslationSourceDefaultsToAutoAndAcceptsManualLanguage() {
        UserDefaults.standard.removeObject(forKey: textTranslationSourceLanguageKey)
        XCTAssertEqual(SettingsStorage.shared.textTranslationSourceLanguage, "auto")

        SettingsStorage.shared.textTranslationSourceLanguage = "ES"
        XCTAssertEqual(SettingsStorage.shared.textTranslationSourceLanguage, "es")

        SettingsStorage.shared.textTranslationSourceLanguage = "invalid"
        XCTAssertEqual(SettingsStorage.shared.textTranslationSourceLanguage, "auto")
    }

    @MainActor
    func test_textTranslationSwap_swapsLanguagesAndEditableText() {
        SettingsStorage.shared.translationTargetLanguages = ["en", "fr"]
        SettingsStorage.shared.textTranslationSourceLanguage = "en"
        SettingsStorage.shared.textTranslationTargetLanguage = "fr"

        let viewModel = TextTranslationViewModel(sourceText: "hello")
        viewModel.translatedText = "bonjour"

        viewModel.swapLanguagesAndText()

        XCTAssertEqual(viewModel.sourceText, "bonjour")
        XCTAssertEqual(viewModel.translatedText, "hello")
        XCTAssertEqual(viewModel.sourceLanguageCode, "fr")
        XCTAssertEqual(viewModel.targetLanguageCode, "en")
        XCTAssertEqual(SettingsStorage.shared.textTranslationSourceLanguage, "fr")
        XCTAssertEqual(SettingsStorage.shared.textTranslationTargetLanguage, "en")
    }

    private func restore(_ value: Any?, key: String) {
        if let value {
            UserDefaults.standard.set(value, forKey: key)
        } else {
            UserDefaults.standard.removeObject(forKey: key)
        }
    }

    /// A store over its own suite (test-plan 7.6), removed when the test ends.
    private func isolatedStorage() throws -> (UserDefaults, SettingsStorage) {
        let name = "SettingsStorageProviderTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        addTeardownBlock { defaults.removePersistentDomain(forName: name) }
        return (defaults, SettingsStorage(
            defaults: defaults,
            migrationEnvironment: .init(hasProviderKey: { _ in false }, isAppleSilicon: true)
        ))
    }

    private func resetLanguageDefaults() {
        [
            favoriteLanguagesKey,
            manualSpeechLanguageHintsKey,
            disabledDetectedSpeechLanguageHintsKey,
            translationLanguageAKey,
            translationLanguageBKey,
            translationLanguagePairsKey,
            defaultTranslationLanguagePairIDKey,
            lastUsedTranslationLanguagePairIDKey,
            translationTargetLanguagesKey,
            voiceTranslationTargetLanguageKey,
            textTranslationSourceLanguageKey,
            textTranslationTargetLanguageKey
        ].forEach { UserDefaults.standard.removeObject(forKey: $0) }
    }
}
