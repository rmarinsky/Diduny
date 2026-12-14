import Foundation

/// The Diduny Cloud limit is used up: which engine takes over a dictation, a voice translation or a meeting, and the
/// line the live panel shows at the top. Pure over its inputs.
enum QuotaFallback {
    enum Decision: Equatable {
        /// Quota left, not known yet, or the recording does not run on Diduny Cloud.
        case keep
        /// The engine on this Mac that runs instead.
        case offline(EngineID)
        /// Diduny Cloud is used up and no engine on this Mac is ready.
        case noOfflineEngine
    }

    /// A line at the top of the live panel; `link` is the one action that helps.
    struct Notice: Equatable {
        enum Link: Equatable { case plans, downloadParakeet }
        let message: String
        let link: Link

        var linkTitle: String {
            switch link {
            case .plans: String(localized: "Plans")
            case .downloadParakeet: String(localized: "Download Parakeet")
            }
        }
    }

    /// Known used up: signed in, usage fetched, no time left and no unlimited plan. Unknown usage is not used up.
    static func isUsedUp(signedIn: Bool, usage: UsageResponse?) -> Bool {
        signedIn && !UsageService.canOfferCloudTranscription(hasStoredSession: true, usage: usage)
    }

    static func decide(engine: EngineID, usedUp: Bool, offline: EngineID?) -> Decision {
        guard engine == .didunyCloud, usedUp else { return .keep }
        return offline.map(Decision.offline) ?? .noOfflineEngine
    }

    /// The order the app already uses for a missing Parakeet (`EffectiveEngineResolver`): Parakeet, then Whisper
    /// Large v3 Turbo, then the selected Whisper model, then Apple Speech. Nil when none is ready.
    @MainActor
    static func offlineEngine(
        defaults: ModeDefaults, readiness: any EngineReadinessSource, whisper: EffectiveEngineResolver.WhisperState
    ) -> EngineID? {
        switch EffectiveEngineResolver.resolve(
            job: .dictation, override: JobProviderSelection(providerID: EngineID.parakeet.rawValue, modelID: nil),
            allowsStandIn: true, defaults: defaults, readiness: readiness, whisper: whisper
        ) {
        case let .engine(id, _), let .fallback(id, _, _): id
        case .none: nil
        }
    }

    static func notice(for decision: Decision, canDownloadParakeet: Bool) -> Notice? {
        switch decision {
        case .keep:
            return nil
        case let .offline(engine):
            let name = MeetingPanelState.name(engine)
            return Notice(message: String(localized: "Cloud limit used up — using the offline \(name) model"), link: .plans)
        case .noOfflineEngine:
            return Notice(message: String(localized: "Cloud limit used up, and no offline model is on this Mac."),
                          link: canDownloadParakeet ? .downloadParakeet : .plans)
        }
    }
}
