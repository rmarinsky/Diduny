import AppKit
import SwiftUI

@MainActor
final class OnboardingWindowController {
    static let shared = OnboardingWindowController()

    private weak var appDelegate: AppDelegate?
    private var window: NSWindow?
    private var windowDelegate: OnboardingWindowDelegate?

    private init() {}

    func configure(appDelegate: AppDelegate) {
        self.appDelegate = appDelegate
    }

    func showOnboarding() {
        guard let appDelegate else { return }
        OnboardingManager.shared.showSetupGuide()
        MainWindowController.shared.closeWindow()
        NSApp.setActivationPolicy(.regular)

        if let window {
            present(window)
            return
        }

        let rootView = OnboardingFlowView(
            appDelegate: appDelegate,
            onDismiss: { [weak self] in self?.finish() }
        )
        .environment(appDelegate.appState)
        .preferredColorScheme(.dark)

        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1040, height: 700),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        window.identifier = NSUserInterfaceItemIdentifier("diduny.onboarding")
        window.title = String(localized: "Welcome to Diduny")
        window.contentView = NSHostingView(rootView: rootView)
        window.contentMinSize = NSSize(width: 900, height: 650)
        window.contentMaxSize = NSSize(width: 1600, height: 1100)
        window.isReleasedWhenClosed = false
        window.center()

        windowDelegate = OnboardingWindowDelegate { [weak self] in
            self?.finish(closeWindow: false)
        }
        window.delegate = windowDelegate
        self.window = window
        present(window)
    }

    private func present(_ window: NSWindow) {
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        window.orderFrontRegardless()
        Task { @MainActor [weak window] in
            try? await Task.sleep(for: .milliseconds(150))
            NSApp.activate(ignoringOtherApps: true)
            window?.makeKeyAndOrderFront(nil)
        }
    }

    private func finish(closeWindow: Bool = true) {
        OnboardingManager.shared.hideSetupGuideForSession()
        if closeWindow {
            window?.delegate = nil
            window?.close()
        }
        window = nil
        windowDelegate = nil
        appDelegate?.showMainWindowAfterLaunch()
    }
}

private final class OnboardingWindowDelegate: NSObject, NSWindowDelegate {
    let onClose: () -> Void

    init(onClose: @escaping () -> Void) {
        self.onClose = onClose
    }

    func windowWillClose(_: Notification) {
        onClose()
    }
}

enum OnboardingScreen: Int, CaseIterable {
    case welcome
    case signIn
    case capturePanel
    case permissions
    case practice
    /// After the first dictation, and only for a signed-in user.
    case plans
    case ready
    var next: Self {
        switch self {
        case .welcome: .signIn
        case .signIn: .capturePanel
        case .capturePanel: .permissions
        case .permissions: .practice
        case .practice: .plans
        case .plans, .ready: .ready
        }
    }
}

enum OnboardingTheme {
    static let accent = Color(red: 1, green: 0.36, blue: 0.49)
    static let card = Color(nsColor: .controlBackgroundColor)
    static let background = Color(nsColor: .windowBackgroundColor)
    /// White 9% in dark (onboarding is always dark); black 9% in light Settings.
    static let border = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor.white.withAlphaComponent(0.09) : NSColor.black.withAlphaComponent(0.09)
    })
}

private struct OnboardingFlowView: View {
    let appDelegate: AppDelegate
    let onDismiss: () -> Void

    @State private var screen: OnboardingScreen = Self.initialScreen
    @State private var onboarding = OnboardingManager.shared
    @State private var auth = AuthService.shared
    @State private var billing = BillingService.shared
    @State private var billingNavigation = BillingOfferNavigation()
    @State private var microphoneGranted = false
    @State private var accessibilityGranted = false
    @State private var permissionInFlight: PermissionType?
    @State private var calendar = CalendarConnection.shared
    @State private var showCalendarConsent = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// `--ui-testing-open=onboarding.ready`, `onboarding.signIn` or `onboarding.permissions` (Test build) opens that screen.
    private static var initialScreen: OnboardingScreen {
        #if DEBUG
            if UITestHarness.openTarget == "onboarding.ready" { return .ready }
            if UITestHarness.openTarget == "onboarding.signIn" { return .signIn }
            if UITestHarness.openTarget == "onboarding.permissions" { return .permissions }
        #endif
        return .welcome
    }

    private var allPermissionsGranted: Bool {
        microphoneGranted && accessibilityGranted
    }

    var body: some View {
        VStack(spacing: 0) {
            progress
                .padding(.horizontal, 36)
                .padding(.top, 18)

            ScrollView {
                screenContent
                    .frame(maxWidth: screen == .plans ? .infinity : 620, minHeight: 390, alignment: .topLeading)
                    .padding(.horizontal, 36)
                    .padding(.vertical, 26)
            }

            footer
                .padding(.horizontal, 36)
                .padding(.bottom, 24)
        }
        .frame(minWidth: 900, minHeight: 650)
        .background(OnboardingTheme.background)
        .task { await refreshPermissions() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            Task { await refreshPermissions() }
        }
        .onChange(of: appDelegate.appState.recordingState) { _, state in
            if screen == .practice, onboarding.shouldShowReadyAfterPractice(recordingState: state) {
                move(to: auth.isLoggedIn ? .plans : .ready)
            }
        }
    }

    private var progress: some View {
        HStack(spacing: 7) {
            ForEach(OnboardingScreen.allCases, id: \.rawValue) { item in
                Capsule()
                    .fill(item.rawValue <= screen.rawValue ? OnboardingTheme.accent : Color.white.opacity(0.12))
                    .frame(height: 3)
                    .accessibilityHidden(true)
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityIdentifier("onboarding.progress")
        .accessibilityLabel("Onboarding progress")
        .accessibilityValue(String(
            format: String(localized: "Step %d of %d"),
            screen.rawValue + 1,
            OnboardingScreen.allCases.count
        ))
    }

    @ViewBuilder
    private var screenContent: some View {
        switch screen {
        case .welcome:
            welcomeScreen
        case .capturePanel:
            capturePanelScreen
        case .permissions:
            permissionsScreen
        case .signIn:
            signInScreen
        case .plans:
            Form { BillingSettingsSection(
                isLoggedIn: auth.isLoggedIn, billing: billing, navigation: billingNavigation, plansTrigger: .other
            ) }
                .formStyle(.grouped).frame(minWidth: 930, minHeight: 480)
        case .practice:
            practiceScreen
        case .ready:
            readyScreen
        }
    }

    private var welcomeScreen: some View {
        VStack(alignment: .leading, spacing: 22) {
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(LinearGradient(
                    colors: [OnboardingTheme.accent, Color.pink],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                ))
                .frame(width: 64, height: 64)
                .overlay {
                    Image(systemName: "mic.fill")
                        .font(.system(size: 28, weight: .semibold))
                        .foregroundStyle(.white)
                }
                .accessibilityHidden(true)

            VStack(alignment: .leading, spacing: 8) {
                Text("Meet Diduny")
                    .font(.largeTitle.bold())
                    .accessibilityIdentifier("onboarding.heading")
                Text("The voice-first assistant that turns speech into finished work.")
                    .font(.title3)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            HStack(spacing: 10) {
                feature("Dictate", icon: "waveform")
                feature("Translate", icon: "character.bubble")
                feature("Record meetings", icon: "record.circle")
            }
        }
    }

    private var capturePanelScreen: some View {
        VStack(alignment: .leading, spacing: 18) {
            OnboardingHeading(
                title: "One control for your voice work",
                subtitle: "Move the pointer to Diduny to open quick actions, or use a shortcut from anywhere."
            )

            OnboardingPanelReveal {
                move(to: .permissions)
            }

            HStack(spacing: 12) {
                OnboardingShortcutBadge(keys: "⇧  ⇧", title: "Double Shift", subtitle: "Dictate")
                OnboardingShortcutBadge(keys: "⌥  ⌥", title: "Double Option", subtitle: "Translate automatically")
            }
        }
    }

    private var permissionsScreen: some View {
        VStack(alignment: .leading, spacing: 18) {
            OnboardingHeading(
                title: "Allow Diduny to work with you",
                subtitle: "Each permission is used only for the feature described here. Diduny asks for screen recording later, the first time you record a meeting."
            )

            VStack(spacing: 10) {
                OnboardingPermissionRow(
                    icon: "mic.fill",
                    title: "Microphone",
                    detail: "Records your voice for dictation and meetings.",
                    isGranted: microphoneGranted,
                    isLoading: permissionInFlight == .microphone,
                    action: { request(.microphone) }
                )
                OnboardingPermissionRow(
                    icon: "accessibility",
                    title: "Accessibility",
                    detail: "Pastes completed text into the app you are using.",
                    isGranted: accessibilityGranted,
                    isLoading: permissionInFlight == .accessibility,
                    action: { request(.accessibility) }
                )
            }

            // Not needed to continue: the calendar can also be connected later in Settings.
            VStack(alignment: .leading, spacing: 8) {
                Text("Optional").font(.caption).foregroundStyle(.secondary)
                OnboardingPermissionRow(
                    icon: "calendar",
                    title: "Calendar",
                    detail: "Reminds you 5 minutes before a meeting and when it starts.",
                    isGranted: calendar.configuration.connected,
                    isLoading: calendar.busy,
                    action: { showCalendarConsent = true }
                )
                .accessibilityIdentifier("onboarding.permission.calendar")
                if let error = calendar.error {
                    Text(error).font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .sheet(isPresented: $showCalendarConsent) {
            CalendarConsentSheet(onCancel: { showCalendarConsent = false },
                                 onConnect: { showCalendarConsent = false; Task { await calendar.connect() } })
        }
    }

    private var signInScreen: some View {
        VStack(alignment: .leading, spacing: 22) {
            OnboardingHeading(
                title: "Sign in",
                subtitle: "An account turns on Diduny Cloud: live text, translation and 2 free cloud hours each month. Local models work without an account and have no limit."
            )
            AccountSignInView()
                .onboardingCard()
            if !auth.isLoggedIn {
                Button("Use local models without an account") { move(to: screen.next) }
                    .buttonStyle(.link)
                    .accessibilityIdentifier("onboarding.skipSignIn")
            }
        }
    }

    private var practiceScreen: some View {
        VStack(alignment: .leading, spacing: 18) {
            OnboardingHeading(
                title: practiceTitle,
                subtitle: "Choose Transcribe below or press Double Shift, say a short phrase, then stop."
            )
            OnboardingCapturePanel(
                isSignedIn: auth.isLoggedIn,
                recordingState: appDelegate.appState.recordingState,
                onTranscribe: startPractice,
                onMeeting: { appDelegate.toggleMeetingRecording() }
            )

            if appDelegate.appState.recordingState == .error {
                Label(
                    appDelegate.appState.errorMessage ?? String(localized: "Dictation failed. Try again."),
                    systemImage: "exclamationmark.triangle.fill"
                )
                .foregroundStyle(.red)
                .accessibilityAddTraits(.updatesFrequently)
            }
        }
    }

    private var readyScreen: some View {
        VStack(alignment: .leading, spacing: 20) {
            Image(systemName: "checkmark.circle.fill")
                .font(.system(size: 58))
                .foregroundStyle(.green)
                .accessibilityHidden(true)
            OnboardingHeading(
                title: "Diduny is ready",
                subtitle: "Your first dictation is saved in Recordings. Use Double Shift to dictate and Double Option to translate from anywhere."
            )
            OnboardingShortcutBadge(keys: "⇧  ⇧", title: "Double Shift", subtitle: "Start dictation")
            OnboardingShortcutBadge(keys: "⌥  ⌥", title: "Double Option", subtitle: "Translate automatically")
            if !auth.isLoggedIn {
                NoticeRow(text: "Diduny Cloud is off. Sign in to get live text and translation.", buttonTitle: "Sign in") {
                    move(to: .signIn)
                }
            }
            OnboardingParakeetOffer()
        }
        .accessibilityElement(children: .contain)
    }

    private var footer: some View {
        HStack {
            if screen != .ready {
                Button("Set up later", action: onDismiss)
                    .buttonStyle(.pressScale)
                    .foregroundStyle(.secondary)
                    .accessibilityHint(String(localized: "Closes setup for this launch without marking it complete"))
                    .accessibilityIdentifier("onboarding.setUpLater")
            }

            Spacer()

            if screen != .welcome, screen != .ready {
                Button("Back") {
                    move(to: OnboardingScreen(rawValue: screen.rawValue - 1) ?? .welcome)
                }
                .buttonStyle(.bordered)
                .accessibilityIdentifier("onboarding.back")
            }

            DidunyPrimaryButton(title: primaryButtonTitle, isEnabled: canContinue) {
                continueFlow()
            }
            .accessibilityIdentifier("onboarding.primary")
        }
    }

    private var primaryButtonTitle: LocalizedStringKey {
        switch screen {
        case .welcome: "Get started"
        case .capturePanel: "Continue"
        case .permissions: "Continue"
        case .signIn: "Continue"
        case .plans:
            switch billingNavigation.primaryAction {
            case .compare: "Compare Free, Support, Cloud and Pro"
            case .continueFree: "Continue with current plan"
            case .checkout: "Continue to WayForPay"
            }
        case .practice: "Try a dictation"
        case .ready: "Open Diduny"
        }
    }

    private var canContinue: Bool {
        switch screen {
        case .permissions: allPermissionsGranted
        case .signIn: auth.isLoggedIn
        case .plans:
            auth.isLoggedIn && !billing.isLoading && (billingNavigation.primaryAction != .checkout ||
                (billing.checkoutAvailable && billing.state.map { billingNavigation.selectedPlan($0) != nil || $0.pendingOrderReference != nil } == true))
        case .practice:
            onboarding.canStartPractice(
                microphoneGranted: microphoneGranted,
                accessibilityGranted: accessibilityGranted
            ) && (appDelegate.appState.recordingState == .idle || appDelegate.appState.recordingState == .error)
        case .welcome, .capturePanel, .ready: true
        }
    }

    private var practiceTitle: LocalizedStringKey {
        switch appDelegate.appState.recordingState {
        case .recording: "Now speak"
        case .processing: "Transcribing…"
        case .success: "That worked"
        case .error: "Let's try again"
        case .idle: "Try a short dictation"
        }
    }

    private func continueFlow() {
        switch screen {
        case .welcome: move(to: .signIn)
        case .capturePanel: move(to: .permissions)
        case .permissions: move(to: .practice)
        case .signIn: move(to: screen.next)
        case .plans:
            switch billingNavigation.primaryAction {
            case .compare: billingNavigation.comparePlans()
            case .continueFree: move(to: screen.next)
            case .checkout:
                Task {
                    guard let state = billing.state else { return }
                    let selection = billingNavigation.purchaseSelection(state)
                    if let url = await billing.checkout(selection.interval,
                         paymentMode: selection.paymentMode,
                         product: selection.product) {
                        NSWorkspace.shared.open(url); await billing.refresh()
                    }
                }
            }
        case .practice: startPractice()
        case .ready: onDismiss()
        }
    }

    private func move(to destination: OnboardingScreen) {
        if reduceMotion {
            screen = destination
        } else {
            withAnimation(.easeInOut(duration: 0.22)) {
                screen = destination
            }
        }
    }

    private func startPractice() {
        guard onboarding.canStartPractice(
            microphoneGranted: microphoneGranted,
            accessibilityGranted: accessibilityGranted
        ) else {
            move(to: .permissions)
            return
        }
        appDelegate.toggleRecording()
    }

    private func feature(_ title: LocalizedStringKey, icon: String) -> some View {
        Label(title, systemImage: icon)
            .font(.subheadline.weight(.medium))
            .padding(.horizontal, 12)
            .frame(height: 38)
            .background(OnboardingTheme.card, in: RoundedRectangle(cornerRadius: 9, style: .continuous))
    }

    private func request(_ type: PermissionType) {
        guard permissionInFlight == nil else { return }
        permissionInFlight = type
        Task {
            switch type {
            case .microphone:
                if await PermissionManager.shared.requestMicrophonePermission() == false {
                    PermissionManager.shared.openSystemSettingsForPermission(.microphone)
                }
            case .accessibility:
                PermissionManager.shared.requestAccessibilityPermission()
                try? await Task.sleep(for: .milliseconds(700))
            case .screenRecording:
                if await PermissionManager.shared.requestScreenRecordingPermission() == false {
                    PermissionManager.shared.openSystemSettingsForPermission(.screenRecording)
                }
            case .inputMonitoring:
                _ = PermissionManager.shared.requestInputMonitoringAccess()
            case .calendars, .speechRecognition:
                PermissionManager.shared.openSystemSettingsForPermission(type)
            }
            await refreshPermissions()
            permissionInFlight = nil
        }
    }

    private func refreshPermissions() async {
        await PermissionManager.shared.refreshStatus()
        let status = PermissionManager.shared.status
        microphoneGranted = status.microphone
        accessibilityGranted = status.accessibility
    }
}

extension View {
    /// The rounded card of onboarding; Settings > Account and the join sheet use it too.
    func onboardingCard() -> some View {
        padding(18)
            .background(OnboardingTheme.card, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay {
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .stroke(OnboardingTheme.border, lineWidth: 1)
            }
    }
}

struct OnboardingHeading: View {
    let title: LocalizedStringKey
    let subtitle: LocalizedStringKey

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title)
                .font(.title2.bold())
                .accessibilityIdentifier("onboarding.heading")
            Text(subtitle)
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}

struct DidunyPrimaryButton: View {
    let title: LocalizedStringKey
    let isEnabled: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.body.weight(.semibold))
                .foregroundStyle(.white)
                .padding(.horizontal, 18)
                .frame(minHeight: 32)
                .background(
                    isEnabled ? OnboardingTheme.accent : Color.secondary.opacity(0.35),
                    in: RoundedRectangle(cornerRadius: 8, style: .continuous)
                )
        }
        .buttonStyle(.pressScale)
        .disabled(!isEnabled)
    }
}

private struct OnboardingPermissionRow: View {
    let icon: String
    let title: LocalizedStringKey
    let detail: LocalizedStringKey
    let isGranted: Bool
    let isLoading: Bool
    let action: () -> Void

    var body: some View {
        HStack(spacing: 14) {
            Image(systemName: icon)
                .font(.system(size: 17, weight: .semibold))
                .foregroundStyle(isGranted ? .green : OnboardingTheme.accent)
                .frame(width: 36, height: 36)
                .background(Color.white.opacity(0.06), in: RoundedRectangle(cornerRadius: 9, style: .continuous))
                .accessibilityHidden(true)

            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.body.weight(.semibold))
                Text(detail)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()

            if isLoading {
                ProgressView().controlSize(.small)
            } else if isGranted {
                Label("Allowed", systemImage: "checkmark.circle.fill")
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.green)
            } else {
                Button("Allow", action: action)
                    .buttonStyle(.borderedProminent)
                    .tint(OnboardingTheme.accent)
            }
        }
        .padding(12)
        .background(OnboardingTheme.card, in: RoundedRectangle(cornerRadius: 11, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 11, style: .continuous)
                .stroke(OnboardingTheme.border, lineWidth: 1)
        }
        .accessibilityElement(children: .combine)
        .accessibilityValue(isGranted ? "Allowed" : "Not allowed")
    }
}

private struct OnboardingShortcutBadge: View {
    let keys: String
    let title: LocalizedStringKey
    let subtitle: LocalizedStringKey

    var body: some View {
        HStack(spacing: 12) {
            Text(keys)
                .font(.system(.body, design: .rounded, weight: .bold))
                .padding(.horizontal, 10)
                .frame(height: 32)
                .background(Color.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
            VStack(alignment: .leading, spacing: 1) {
                Text(title).font(.subheadline.weight(.semibold))
                Text(subtitle).font(.caption).foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
        }
        .padding(11)
        .frame(maxWidth: .infinity)
        .background(OnboardingTheme.card, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        .accessibilityElement(children: .combine)
    }
}

private struct OnboardingPanelReveal: View {
    let onAction: () -> Void

    @State private var expanded = false
    @State private var cursorMoved = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ZStack(alignment: .topTrailing) {
            OnboardingProductionPanelPreview(onAction: onAction)
                .opacity(expanded ? 1 : 0)
                .scaleEffect(expanded ? 1 : 0.96, anchor: .topTrailing)
                .allowsHitTesting(expanded)
                .accessibilityHidden(!expanded)

            if !expanded {
                Capsule()
                    .fill(OnboardingTheme.accent)
                    .frame(width: 8, height: 72)
                    .accessibilityLabel("Diduny edge control")
            }

            Image(systemName: "cursorarrow")
                .font(.system(size: 23, weight: .medium))
                .offset(x: cursorMoved ? -6 : -150, y: cursorMoved ? 20 : 110)
                .opacity(expanded ? 0 : 1)
                .accessibilityHidden(true)
        }
        .frame(height: 250)
        .task {
            if reduceMotion {
                expanded = true
                return
            }
            withAnimation(.easeInOut(duration: 0.8)) { cursorMoved = true }
            try? await Task.sleep(for: .milliseconds(900))
            withAnimation(.spring(response: 0.35, dampingFraction: 0.86)) { expanded = true }
        }
    }
}

private struct OnboardingProductionPanelPreview: View {
    let onAction: () -> Void
    @State private var model: EdgeCommandPanelModel

    @MainActor
    init(onAction: @escaping () -> Void) {
        self.onAction = onAction
        _model = State(initialValue: EdgeCommandPanelModel(
            pair: SettingsStorage.shared.resolveTranslationLanguagePair(),
            // Signed in, so the preview's tiles stay clickable as before (signed out disables them).
            isSignedIn: true
        ))
    }

    var body: some View {
        EdgeCommandExpandedView(
            model: model,
            liveStore: DictationOverlayController.shared.store,
            onAction: { _ in onAction() },
            capabilities: EdgeCommandPanelController.engineCapabilities,
            readiness: EdgeCommandPanelController.engineReadiness,
            onEngineRow: { _ in onAction() },
            onTarget: { _ in },
            onRecordings: onAction,
            onSettings: onAction,
            onSignIn: onAction,
            onCopy: {},
            onStop: {},
            onDismissLive: {},
            onMinimizeLive: {},
            onSelectOutput: { _ in },
            onStartMeetingSuggestion: { _ in },
            onDismissMeetingSuggestion: { _ in },
            onMeetingSuggestionsEnabled: { _ in },
            onCollapse: {},
            onDrag: {},
            onDragEnd: {}
        )
        .frame(width: 286, height: 250)
    }
}

private struct OnboardingCapturePanel: View {
    let isSignedIn: Bool
    let recordingState: RecordingState
    let onTranscribe: () -> Void
    let onMeeting: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 10) {
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(OnboardingTheme.accent)
                    .frame(width: 34, height: 34)
                    .overlay { Image(systemName: "mic.fill").foregroundStyle(.white) }
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 1) {
                    Text("Diduny").font(.headline)
                    Text("What do you want to capture?").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
            }

            HStack(spacing: 7) {
                Text("Provider").font(.caption).foregroundStyle(.secondary)
                Label(isSignedIn ? LocalizedStringKey("Cloud") : LocalizedStringKey("On this Mac"), systemImage: isSignedIn ? "cloud" : "desktopcomputer")
                    .font(.caption.weight(.semibold))
                    .padding(.horizontal, 9)
                    .frame(height: 26)
                    .background(Color.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
            }

            HStack(spacing: 8) {
                captureAction(
                    title: transcriptionActionTitle,
                    subtitle: transcriptionActionSubtitle,
                    icon: recordingState == .recording ? "stop.circle.fill" : "waveform",
                    action: onTranscribe
                )
                captureAction(
                    title: "Record meeting",
                    subtitle: "System + mic",
                    icon: "record.circle",
                    action: onMeeting
                )
            }

            Label("Batch files & URLs", systemImage: "tray")
                .font(.caption.weight(.medium))
                .foregroundStyle(.secondary)
                .frame(maxWidth: .infinity)
        }
        .padding(16)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .stroke(OnboardingTheme.border, lineWidth: 1)
        }
    }

    private var transcriptionActionTitle: LocalizedStringKey {
        switch recordingState {
        case .recording: "Stop and transcribe"
        case .processing: "Transcribing…"
        case .success: "Transcribed"
        case .error: "Try again"
        case .idle: "Transcribe"
        }
    }

    private var transcriptionActionSubtitle: LocalizedStringKey {
        recordingState == .recording ? "Listening…" : "Voice → text"
    }

    private func captureAction(
        title: LocalizedStringKey,
        subtitle: LocalizedStringKey,
        icon: String,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 6) {
                Image(systemName: icon)
                    .foregroundStyle(OnboardingTheme.accent)
                Text(title).font(.subheadline.weight(.semibold))
                Text(subtitle).font(.caption2).foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, minHeight: 66, alignment: .leading)
            .padding(10)
            .background(Color.white.opacity(0.055), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        }
        .buttonStyle(.pressScale)
        .disabled(recordingState == .processing)
    }
}
