import Foundation

/// The Diduny Cloud limit is used up: say so at the top of the live panel and run the engine on this Mac instead.
extension AppDelegate {
    var cloudLimitUsedUp: Bool {
        QuotaFallback.isUsedUp(signedIn: AuthService.hasStoredSession, usage: UsageService.shared.cachedUsage)
    }

    /// The engine on this Mac that takes over from a used-up Diduny Cloud; nil when none is ready.
    func cloudLimitStandIn() -> EngineID? {
        let whisper = WhisperModelManager.shared
        return QuotaFallback.offlineEngine(
            defaults: SettingsStorage.shared.modeDefaults, readiness: LiveEngineReadinessSource(),
            whisper: .init(downloaded: whisper.downloadedModels, selected: whisper.selectedModel()?.name)
        )
    }

    /// At Start of a dictation or a voice translation: with the limit known to be used up, the recording runs on
    /// the engine on this Mac for this recording only. A translation can go offline only where Whisper translates
    /// into `translateInto` itself, because the Diduny text step uses the same quota.
    func routeAroundUsedUpCloud(job: STTJob, translateInto target: String? = nil) -> QuotaFallback.Decision {
        let offline: EngineID? = if let target {
            JobRequest.whisperTranslationUsable(model: WhisperModelManager.shared.selectedModel()?.name, target: target)
                ? .whisper : nil
        } else {
            cloudLimitStandIn()
        }
        let decision = QuotaFallback.decide(engine: modeRoute(for: job).engine, usedUp: cloudLimitUsedUp, offline: offline)
        if case let .offline(engine) = decision {
            appState.panelEngines[job] = ModeEngineRules.selection(engine: engine, job: job)
            Log.app.notice("Cloud limit used up at Start: \(job.rawValue, privacy: .public) runs on \(engine.rawValue, privacy: .public)")
        }
        return decision
    }

    func showCloudLimitNotice(_ decision: QuotaFallback.Decision) {
        guard let notice = QuotaFallback.notice(for: decision, canDownloadParakeet: ParakeetModelStore.isSupportedHardware)
        else { return }
        DictationOverlayController.shared.showCloudLimitNotice(notice)
    }

    /// Diduny Cloud refused a running dictation: the rest goes to the engine on this Mac through the engine switch
    /// (WP-64), so the audio so far stays and is transcribed after Stop.
    func switchDictationAwayFromUsedUpCloud() {
        guard let switcher = dictationEngineSwitch, switcher.selected.engine == .didunyCloud else { return }
        let decision = QuotaFallback.decide(engine: .didunyCloud, usedUp: true, offline: cloudLimitStandIn())
        if case let .offline(engine) = decision {
            Log.app.notice("Cloud limit used up during dictation: switching to \(engine.rawValue, privacy: .public)")
            switcher.click(DictationSwitchPlan.target(for: engine, elevenLabsLive: false, translating: false))
        }
        showCloudLimitNotice(decision)
    }
}
