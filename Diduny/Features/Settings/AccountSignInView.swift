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
    @FocusState private var focusedField: Field?

    private let authService: AuthService

    @MainActor
    init(authService: AuthService = .shared) {
        self.authService = authService
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            switch authService.authState {
            case .loggedOut:
                if authService.showsMigrationNotice {
                    Label(
                        "Diduny's account system changed. Sign in again to continue using Diduny.",
                        systemImage: "person.crop.circle.badge.exclamationmark"
                    )
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.secondary)
                    .padding(.vertical, 9)
                }

                telegramRow

                if authService.isWaitingForGoogle {
                    GoogleWaitingRow(authService: authService, browser: $browser)
                } else {
                    SettingsLineRow(
                        title: "Sign in with Google",
                        caption: browser.map { "Opens in \($0.name). Diduny comes back to the front when you finish." },
                        kind: .button
                    ) {
                        BrowserMenu(title: "Change browser", browser: $browser, showsChoice: true)
                        GoogleButton(title: "Continue with Google", action: signInWithGoogle)
                            .accessibilityIdentifier("account.google")
                    }
                }

                SettingsLineRow(title: "Or use an email code", kind: .button) {
                    TextField("Your email address", text: $email)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.emailAddress)
                        .focused($focusedField, equals: .email)
                        .onSubmit(sendOtp)
                        .frame(width: 200)
                        .accessibilityLabel("Email address")
                        .accessibilityIdentifier("account.email")

                    Button("Send Code", action: sendOtp)
                        .buttonStyle(.borderedProminent)
                        .tint(DS.Palette.accent)
                        .accessibilityIdentifier("account.sendCode")
                        .disabled(!AuthService.isValidEmail(email) || isLoading)
                }

            case .otpSent:
                SettingsLineRow(
                    title: "Enter the code sent to \(authService.pendingOtpEmail ?? email).",
                    caption: "Check your inbox and spam folder. Diduny checks the code when you type the sixth digit.",
                    kind: .button
                ) {
                    TextField("Enter 6-digit code", text: $otpCode)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.oneTimeCode)
                        .focused($focusedField, equals: .otp)
                        .onSubmit(verifyOtp)
                        .autocorrectionDisabled()
                        .frame(width: 140)
                        .accessibilityLabel("One-time code")
                        .accessibilityIdentifier("account.otp")

                    Button("Verify", action: verifyOtp)
                        .accessibilityIdentifier("account.verify")
                        .buttonStyle(.borderedProminent)
                        .tint(DS.Palette.accent)
                        .disabled(otpCode.count != 6 || isLoading)
                }
                // Their own line: five controls in one row leave the text no width in onboarding.
                HStack(spacing: DS.Space.md) {
                    Button(opensGmail ? LocalizedStringKey("Open Gmail") : LocalizedStringKey("Open Mail"), action: openMail)
                        .buttonStyle(.bordered)

                    Button("Resend Code", action: resendOtp)
                        .buttonStyle(.bordered)
                        .disabled(isLoading)

                    Button("Change email", action: cancelOtp)
                        .buttonStyle(.bordered)
                }
                .padding(.vertical, 9)

            case .loggedIn:
                HStack(spacing: DS.Space.md) {
                    AccountAvatar(account: authService.googleAccount, email: authService.userEmail)
                    VStack(alignment: .leading, spacing: 2) {
                        if let name = authService.googleAccount?.name {
                            Text(name).font(DS.Font.body).foregroundStyle(DS.Palette.text)
                        }
                        Text(authService.userEmail
                            ?? authService.telegramLink?.username.map { "@\($0)" }
                            ?? String(localized: "Signed in with Telegram"))
                            .font(authService.googleAccount?.name == nil ? DS.Font.body : DS.Font.meta)
                            .foregroundStyle(authService.googleAccount?.name == nil ? DS.Palette.text : DS.Palette.secondary)
                        Text("Credentials are stored in the macOS Keychain.")
                            .font(DS.Font.meta)
                            .foregroundStyle(DS.Palette.secondary)
                    }
                    Spacer(minLength: 0)
                    Button("Sign Out", role: .destructive) {
                        Task { await authService.logout() }
                    }
                    .buttonStyle(.bordered)
                }
                .padding(.vertical, 9)
                .accessibilityElement(children: .contain)
                .accessibilityIdentifier("account.signedIn")
            }

            if isLoading {
                ProgressView()
                    .controlSize(.small)
                    .padding(.vertical, 9)
                    .accessibilityLabel("Signing in")
            }

            if let errorMessage {
                Text(errorMessage)
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.no)
                    .padding(.vertical, 9)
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

    /// Telegram first: the bot sends a code, typed here. Google and email stay below.
    @ViewBuilder
    private var telegramRow: some View {
        if let login = telegramLogin {
            SettingsLineRow(
                title: "Enter the code from Telegram",
                caption: "The Diduny bot sends 6 digits after you press Start. Diduny checks the code when you type the sixth digit.",
                kind: .button
            ) {
                TextField("6-digit code", text: $telegramCode)
                    .textFieldStyle(.roundedBorder)
                    .textContentType(.oneTimeCode)
                    .focused($focusedField, equals: .telegramCode)
                    .autocorrectionDisabled()
                    .frame(width: 140)
                    .accessibilityLabel("Code from Telegram")
                    .accessibilityIdentifier("account.telegramCode")
                Button("Open Telegram again") { NSWorkspace.shared.open(login.url) }
                    .buttonStyle(.bordered)
                    .accessibilityIdentifier("account.telegramReopen")
                Button("Cancel") {
                    telegramLogin = nil
                    telegramCode = ""
                    errorMessage = nil
                }
                .buttonStyle(.bordered)
                .accessibilityIdentifier("account.telegramCancel")
            }
        } else {
            SettingsLineRow(
                title: "Sign in with Telegram",
                caption: "Opens the Diduny bot in Telegram. Press Start, and it sends you a code. The bot also turns voice messages into text.",
                kind: .button
            ) {
                Button(action: startTelegram) {
                    Label("Continue with Telegram", systemImage: "paperplane.fill")
                }
                .buttonStyle(.borderedProminent)
                .tint(Color(red: 0.11, green: 0.52, blue: 0.78))
                .disabled(isLoading)
                .accessibilityIdentifier("account.telegram")
            }
        }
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
