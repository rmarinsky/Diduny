import SwiftUI

struct AccountSignInView: View {
    private enum Field {
        case email
        case otp
        case telegramCode
    }

    @State private var email = ""
    @State private var otpCode = ""
    @State private var errorMessage: String?
    @State private var isLoading = false
    @State private var browser = BrowserApp.preferred
    /// A Telegram sign-in waiting for the code the bot sent.
    @State private var telegramLogin: AuthService.MessengerSignIn?
    @State private var telegramCode = ""
    @State private var showsEmailField = false
    @FocusState private var focusedField: Field?

    private let authService: AuthService
    /// Settings shows "Sign in" over the buttons; onboarding has its own heading.
    private let showsHeading: Bool

    @MainActor
    init(authService: AuthService = .shared, showsHeading: Bool = false) {
        self.authService = authService
        self.showsHeading = showsHeading
    }

    var body: some View {
        VStack(alignment: .leading, spacing: DS.Space.sm) {
            switch authService.authState {
            case .loggedOut:
                if authService.showsMigrationNotice {
                    Label(
                        "Diduny's account system changed. Sign in again to continue using Diduny.",
                        systemImage: "person.crop.circle.badge.exclamationmark"
                    )
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.secondary)
                }

                // One step at a time: a pending sign-in hides the other ways until it ends.
                if let login = telegramLogin {
                    telegramCodeStep(login)
                } else if authService.isWaitingForGoogle {
                    googleWaitingStep
                } else {
                    methods
                }

            case .otpSent:
                stepText(
                    "Enter the code sent to \(authService.pendingOtpEmail ?? email).",
                    "Check your inbox and spam folder. Diduny checks the code when you type the sixth digit."
                )
                HStack(spacing: DS.Space.sm) {
                    TextField("Enter 6-digit code", text: $otpCode)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.oneTimeCode)
                        .focused($focusedField, equals: .otp)
                        .onSubmit(verifyOtp)
                        .autocorrectionDisabled()
                        .frame(width: 170)
                        .accessibilityLabel("One-time code")
                        .accessibilityIdentifier("account.otp")

                    Button("Verify", action: verifyOtp)
                        .accessibilityIdentifier("account.verify")
                        .buttonStyle(.borderedProminent)
                        .tint(DS.Palette.accent)
                        .disabled(otpCode.count != 6 || isLoading)
                }
                HStack(spacing: DS.Space.lg) {
                    Button(opensGmail ? LocalizedStringKey("Open Gmail") : LocalizedStringKey("Open Mail"), action: openMail)
                    Button("Resend Code", action: resendOtp)
                        .disabled(isLoading)
                    Button("Change email", action: cancelOtp)
                }
                .buttonStyle(.link)
                .font(DS.Font.meta)

            case .loggedIn:
                HStack(spacing: DS.Space.md) {
                    AccountAvatar(account: authService.googleAccount, email: authService.userEmail ?? handle, size: 40)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(authService.googleAccount?.name
                            ?? authService.userEmail
                            ?? handle
                            ?? String(localized: "Signed in with Telegram"))
                            .font(DS.Font.headline)
                            .foregroundStyle(DS.Palette.text)
                        if authService.googleAccount?.name != nil, let detail = authService.userEmail ?? handle {
                            Text(verbatim: detail)
                                .font(DS.Font.meta)
                                .foregroundStyle(DS.Palette.secondary)
                        }
                    }
                    Spacer(minLength: 0)
                    Button("Sign Out", role: .destructive) {
                        Task { await authService.logout() }
                    }
                    .buttonStyle(.bordered)
                }
                .accessibilityElement(children: .contain)
                .accessibilityIdentifier("account.signedIn")
            }

            if isLoading {
                ProgressView()
                    .controlSize(.small)
                    .accessibilityLabel("Signing in")
            }

            if let errorMessage {
                Text(errorMessage)
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.no)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityIdentifier("account.error")
            }
        }
        .onAppear(perform: focusCurrentField)
        .onChange(of: authService.authState) { _, _ in
            // A sign-in by email or Google ends a pending Telegram one.
            telegramLogin = nil
            telegramCode = ""
            focusCurrentField()
        }
        .onChange(of: telegramLogin) { _, _ in
            focusCurrentField()
        }
        .onChange(of: telegramCode) { _, value in
            let digits = String(value.filter { $0.isASCII && $0.isNumber }.prefix(6))
            if digits != value { telegramCode = digits }
            if digits.count == 6 { verifyTelegram() }
        }
        .onChange(of: otpCode) { _, value in
            let digits = String(value.filter { $0.isASCII && $0.isNumber }.prefix(6))
            if digits != value { otpCode = digits }
            if digits.count == 6 { verifyOtp() }
        }
    }

    private var handle: String? {
        authService.telegramLink?.username.map { "@\($0)" }
    }

    /// Three equal buttons, like a sign-in sheet. Email shows its field after a click.
    @ViewBuilder
    private var methods: some View {
        if showsHeading {
            Text("Sign in")
                .font(DS.Font.groupHeading)
                .foregroundStyle(DS.Palette.text)
                .accessibilityAddTraits(.isHeader)
            Text("Live text, translation and 2 free cloud hours each month. Local models work without an account.")
                .font(DS.Font.meta)
                .foregroundStyle(DS.Palette.secondary)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.bottom, DS.Space.xs)
        }

        Button(action: startTelegram) {
            Label("Continue with Telegram", systemImage: "paperplane.fill")
                .frame(maxWidth: .infinity)
        }
        .buttonStyle(.borderedProminent)
        .controlSize(.large)
        .tint(Color(red: 0.11, green: 0.52, blue: 0.78))
        .disabled(isLoading)
        .accessibilityIdentifier("account.telegram")

        GoogleButton(title: "Continue with Google", fullWidth: true, action: signInWithGoogle)
            .controlSize(.large)
            .accessibilityIdentifier("account.google")
        if browser != nil {
            HStack(spacing: DS.Space.xs) {
                Text("Google opens in")
                BrowserMenu(title: "Change browser", browser: $browser, showsChoice: true)
                    .menuStyle(.borderlessButton)
            }
            .font(DS.Font.meta)
            .foregroundStyle(DS.Palette.secondary)
            .frame(maxWidth: .infinity)
        }

        if showsEmailField {
            HStack(spacing: DS.Space.sm) {
                TextField("Your email address", text: $email)
                    .textFieldStyle(.roundedBorder)
                    .textContentType(.emailAddress)
                    .focused($focusedField, equals: .email)
                    .onSubmit(sendOtp)
                    .accessibilityLabel("Email address")
                    .accessibilityIdentifier("account.email")

                Button("Send Code", action: sendOtp)
                    .buttonStyle(.borderedProminent)
                    .tint(DS.Palette.accent)
                    .accessibilityIdentifier("account.sendCode")
                    .disabled(!AuthService.isValidEmail(email) || isLoading)
            }
            .controlSize(.large)
        } else {
            Button {
                showsEmailField = true
                focusedField = .email
            } label: {
                Text("Continue with email").frame(maxWidth: .infinity)
            }
            .buttonStyle(.bordered)
            .controlSize(.large)
            .accessibilityIdentifier("account.emailOpen")
        }

        Text("The Diduny bot sends you a code. It also turns voice messages into text.")
            .font(DS.Font.meta)
            .foregroundStyle(DS.Palette.secondary)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.top, DS.Space.xs)
    }

    @ViewBuilder
    private func telegramCodeStep(_ login: AuthService.MessengerSignIn) -> some View {
        stepText(
            "Enter the code from Telegram",
            "The Diduny bot sends 6 digits after you press Start. Diduny checks the code when you type the sixth digit."
        )
        TextField("6-digit code", text: $telegramCode)
            .textFieldStyle(.roundedBorder)
            .textContentType(.oneTimeCode)
            .focused($focusedField, equals: .telegramCode)
            .autocorrectionDisabled()
            .frame(width: 170)
            .accessibilityLabel("Code from Telegram")
            .accessibilityIdentifier("account.telegramCode")
        HStack(spacing: DS.Space.lg) {
            Button("Open Telegram again") { NSWorkspace.shared.open(login.url) }
                .accessibilityIdentifier("account.telegramReopen")
            Button("Cancel") {
                telegramLogin = nil
                telegramCode = ""
                errorMessage = nil
            }
            .accessibilityIdentifier("account.telegramCancel")
        }
        .buttonStyle(.link)
        .font(DS.Font.meta)
    }

    @ViewBuilder
    private var googleWaitingStep: some View {
        HStack(spacing: DS.Space.sm) {
            ProgressView().controlSize(.small).accessibilityLabel("Waiting for Google")
            Text(browser.map { "Finish in \($0.name)" } ?? "Finish in your browser")
                .font(DS.Font.headline)
                .foregroundStyle(DS.Palette.text)
        }
        Text("Google is open in a new tab. Diduny comes back to the front when you finish.")
            .font(DS.Font.meta)
            .foregroundStyle(DS.Palette.secondary)
            .fixedSize(horizontal: false, vertical: true)
        HStack(spacing: DS.Space.sm) {
            BrowserMenu(
                title: "Open in another browser",
                browser: $browser,
                onPick: authService.reopenGoogle(in:),
                copyLink: authService.googleAuthorizationURL
            )
            Button("Cancel", action: authService.cancelGoogle)
                .buttonStyle(.bordered)
                .accessibilityIdentifier("account.googleCancel")
        }
    }

    private func stepText(_ title: LocalizedStringKey, _ caption: LocalizedStringKey) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title).font(DS.Font.headline).foregroundStyle(DS.Palette.text)
            Text(caption).font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    private func startTelegram() {
        guard !isLoading else { return }
        isLoading = true
        errorMessage = nil
        Task {
            do {
                let login = try await authService.messengerSignInStart(channel: "telegram")
                telegramLogin = login
                telegramCode = ""
                NSWorkspace.shared.open(login.url)
            } catch {
                errorMessage = error.localizedDescription
            }
            isLoading = false
        }
    }

    private func verifyTelegram() {
        guard !isLoading, let login = telegramLogin, telegramCode.count == 6 else { return }
        isLoading = true
        errorMessage = nil
        Task {
            do {
                try await authService.messengerSignInVerify(loginId: login.loginId, code: telegramCode)
                telegramLogin = nil
                telegramCode = ""
                if authService === AuthService.shared { await AnalyticsService.shared.refresh() }
            } catch MessengerSignInError.expired {
                // Start again: back to the Telegram button.
                errorMessage = MessengerSignInError.expired.localizedDescription
                telegramLogin = nil
                telegramCode = ""
            } catch {
                errorMessage = error.localizedDescription
                telegramCode = ""
            }
            isLoading = false
        }
    }

    private func sendOtp() {
        guard !isLoading, AuthService.isValidEmail(email) else { return }
        isLoading = true
        errorMessage = nil

        Task {
            do {
                try await authService.sendOtp(email: email)
            } catch AuthError.invalidEmail {
                errorMessage = String(localized: "Enter a valid email address.")
            } catch {
                errorMessage = String(localized: "Couldn't send a code. Try again.")
            }
            isLoading = false
        }
    }

    private func signInWithGoogle() {
        errorMessage = nil
        Task {
            do {
                try await authService.signInWithGoogle(browser: browser)
                if authService === AuthService.shared { await AnalyticsService.shared.refresh() }
            } catch GoogleSignInError.cancelled {
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }

    private var opensGmail: Bool {
        let address = (authService.pendingOtpEmail ?? email).lowercased()
        return address.hasSuffix("@gmail.com") || address.hasSuffix("@googlemail.com")
    }

    /// Gmail in the chosen browser for a Gmail address; the default mail app for others.
    private func openMail() {
        if opensGmail, let inbox = URL(string: "https://mail.google.com/") {
            if let browser { browser.open(inbox) } else { NSWorkspace.shared.open(inbox) }
        } else if let mailto = URL(string: "mailto:"), let app = NSWorkspace.shared.urlForApplication(toOpen: mailto) {
            NSWorkspace.shared.openApplication(at: app, configuration: NSWorkspace.OpenConfiguration())
        }
    }

    private func verifyOtp() {
        guard !isLoading, otpCode.count == 6 else { return }
        isLoading = true
        errorMessage = nil

        Task {
            do {
                guard let destination = authService.pendingOtpEmail else {
                    throw AuthError.notAuthenticated
                }
                try await authService.verifyOtp(email: destination, code: otpCode)
                otpCode = ""
                email = ""
                if authService === AuthService.shared { await AnalyticsService.shared.refresh() }
            } catch {
                errorMessage = String(localized: "That code couldn't be verified. Send a new one and try again.")
            }
            isLoading = false
        }
    }

    private func cancelOtp() {
        otpCode = ""
        errorMessage = nil
        authService.cancelOtpFlow()
    }

    private func resendOtp() {
        guard !isLoading else { return }
        otpCode = ""
        isLoading = true
        errorMessage = nil

        Task {
            do {
                try await authService.resendOtp()
            } catch {
                errorMessage = String(localized: "Couldn't send a new code. Try again.")
            }
            isLoading = false
        }
    }

    private func focusCurrentField() {
        focusedField = authService.authState == .otpSent ? .otp : telegramLogin != nil ? .telegramCode : .email
    }
}

@MainActor
struct AnalyticsSettingsSection: View {
    var analytics: AnalyticsService = .shared
    var settings: SettingsStorage = .shared
    /// SettingsStorage is not observable; this mirrors the toggle so it redraws.
    @State private var featureUsageOn = true
    var body: some View {
        GeneralGroup(heading: "Privacy") {
            SettingsLineRow(
                title: "Share usage statistics",
                caption: "On by default. Shares duration, local/cloud mode, feature category and the transcription engine, plus app launches, unexpected quits and error codes with the Diduny version, macOS version and Mac chip type (Apple silicon or Intel), linked to your account and kept for 30 days (error codes 90 days). No audio, text or file names. Cloud limits, payments and necessary security records are handled separately.",
                kind: .toggle
            ) {
                SettingsSwitch(title: "Share usage statistics", isOn: Binding(get: { analytics.enabled }, set: { value in
                    Task { await analytics.setEnabled(value) }
                }))
                .disabled(analytics.isLoading && !analytics.enabled)
            }
            if analytics.enabled, analytics.engineTimeVisible {
                note("The Diduny team sees how much time this account spends on each transcription engine and model, to help with support. Turn off sharing to stop it.")
            }
            SettingsLineRow(
                title: "Share anonymous feature usage",
                caption: "On by default. Counts which features and shortcuts are used each day, so we know what to improve. Sent once a day while you are signed in, so only Diduny accounts can send counts; the server stores the daily totals without your account, and nothing you say or type.",
                kind: .toggle
            ) {
                SettingsSwitch(title: "Share anonymous feature usage", isOn: Binding(
                    get: { featureUsageOn },
                    set: { value in
                        settings.shareFeatureUsage = value
                        if !value { FeatureUsageCounter.shared.discardPending() }
                        featureUsageOn = value
                    }
                ))
                .onAppear { featureUsageOn = settings.shareFeatureUsage }
            }
            if let error = analytics.errorMessage {
                Text(error).font(DS.Font.meta).foregroundStyle(DS.Palette.no).padding(.vertical, 9)
            }
            SettingsLineRow(title: "Refresh sharing preference", kind: .button, showsHairline: false) {
                Button("Refresh") { Task { await analytics.refresh() } }
                    .buttonStyle(.bordered)
                    .disabled(analytics.isLoading)
            }
        }
    }

    private func note(_ text: LocalizedStringKey) -> some View {
        Text(text).font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
            .frame(maxWidth: .infinity, alignment: .leading).padding(.vertical, 9)
    }
}
