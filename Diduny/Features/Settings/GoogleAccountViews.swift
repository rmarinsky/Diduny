import SwiftUI

/// The Google photo, or the first letter of the name or email when there is none.
struct AccountAvatar: View {
    let account: AuthService.GoogleAccount?
    let email: String?
    var size: CGFloat = 32

    var body: some View {
        AsyncImage(url: account?.pictureURL) { image in
            image.resizable().scaledToFill()
        } placeholder: {
            Text((account?.name ?? email ?? "?").prefix(1).uppercased())
                .font(.system(size: size * 0.45, weight: .semibold))
                .foregroundStyle(DS.Palette.text)
                .frame(width: size, height: size)
                .background(DS.Palette.tint)
        }
        .frame(width: size, height: size)
        .clipShape(Circle())
        .accessibilityHidden(true)
    }
}

/// A neutral button with Google's "G", as Google's sign-in branding asks.
struct GoogleButton: View {
    let title: LocalizedStringKey
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 6) {
                Image("GoogleG").resizable().frame(width: 14, height: 14).accessibilityHidden(true)
                Text(title)
            }
        }
        .buttonStyle(.bordered)
    }
}

/// Lists the apps on this Mac that open web links; a pick is remembered and reported.
struct BrowserMenu: View {
    let title: LocalizedStringKey
    @Binding var browser: BrowserApp?
    var onPick: (BrowserApp) -> Void = { _ in }
    var copyLink: URL?
    /// The button shows the chosen browser's name; `title` is used when there is none.
    var showsChoice = false

    var body: some View {
        Menu {
            ForEach(BrowserApp.installed) { app in
                // A toggle in a menu draws the checkmark itself, which leaves the image for the app icon.
                Toggle(isOn: Binding(get: { app == browser }, set: { _ in
                    BrowserApp.setPreferred(app)
                    browser = app
                    onPick(app)
                })) {
                    Label { Text(verbatim: app.name) } icon: { Image(nsImage: app.icon) }
                }
            }
            if let copyLink {
                Divider()
                Button("Copy the link") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(copyLink.absoluteString, forType: .string)
                }
            }
        } label: {
            if showsChoice, let browser {
                Label { Text(verbatim: browser.name) } icon: { Image(nsImage: browser.icon) }
                    .labelStyle(.titleAndIcon)
            } else {
                Text(title)
            }
        }
        .fixedSize()
        .accessibilityIdentifier("account.browserMenu")
    }
}

/// Shown while Google is open in a browser, for sign-in and for linking.
struct GoogleWaitingRow: View {
    let authService: AuthService
    @Binding var browser: BrowserApp?

    var body: some View {
        SettingsLineRow(
            title: browser.map { "Finish in \($0.name)" } ?? "Finish in your browser",
            caption: "Google is open in a new tab. Diduny comes back to the front when you finish.",
            kind: .button
        ) {
            ProgressView().controlSize(.small).accessibilityLabel("Waiting for Google")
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
}

/// Account > Sign-in methods: the email code always works; Google can be linked and unlinked.
struct SignInMethodsSection: View {
    let authService: AuthService
    @State private var browser = BrowserApp.preferred
    @State private var errorMessage: String?
    /// The Google account opens another account the person proved owning: they can join the two.
    @State private var mergeTicket: AccountMergeTicket?
    @Environment(\.joinAccounts) private var joinAccounts

    var body: some View {
        GeneralGroup(heading: "Sign-in methods") {
            if authService.userEmail != nil {
                SettingsLineRow(title: "Email code", caption: authService.userEmail.map { "A code sent to \($0)." }) {
                    Text("On").font(DS.Font.body).foregroundStyle(DS.Palette.ok)
                }
            } else {
                // An account made through Telegram has no email until it adds one.
                AddEmailRow(authService: authService, reason: "No email yet. You add one before your first payment; it also lets you back in if you lose Telegram.")
            }
            if let google = authService.googleAccount {
                SettingsLineRow(title: "Google", caption: "\(google.email). Sign in with one click.", kind: .button, showsHairline: false) {
                    Button("Unlink") { run { try await authService.unlinkGoogle() } }
                        .buttonStyle(.bordered)
                        .accessibilityIdentifier("account.unlinkGoogle")
                }
            } else if authService.isWaitingForGoogle {
                GoogleWaitingRow(authService: authService, browser: $browser)
            } else {
                SettingsLineRow(
                    title: "Google",
                    caption: browser.map { "Sign in with one click, and show your name and photo here. Opens in \($0.name)." },
                    kind: .button,
                    showsHairline: false
                ) {
                    BrowserMenu(title: "Change browser", browser: $browser, showsChoice: true)
                    GoogleButton(title: "Link Google", action: linkGoogle)
                        .accessibilityIdentifier("account.linkGoogle")
                }
            }
            if let errorMessage {
                Text(errorMessage).font(DS.Font.meta).foregroundStyle(DS.Palette.no).padding(.vertical, 9)
            }
            if let mergeTicket, let joinAccounts {
                Button("Join accounts…") {
                    joinAccounts(AccountMergeRequest(ticket: mergeTicket, origin: .google, retry: linkGoogle))
                }
                .buttonStyle(.borderedProminent)
                .tint(DS.Palette.accent)
                .padding(.bottom, 9)
                .accessibilityIdentifier("account.joinAccounts")
            }
        }
        .task { await authService.refreshAccount() }
    }

    private func linkGoogle() {
        run { try await authService.linkGoogle(browser: browser) }
    }

    private func run(_ action: @escaping () async throws -> Void) {
        errorMessage = nil
        mergeTicket = nil
        Task {
            do { try await action() } catch GoogleSignInError.cancelled {} catch let offer as AccountMergeOffered {
                errorMessage = offer.message
                mergeTicket = offer.ticket
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }
}

/// Account, signed out: what works with no account and what needs one.
struct WithoutAccountSection: View {
    var body: some View {
        GeneralGroup(heading: "Without an account") {
            row("Dictation, meetings, files and URLs", "On this Mac with Parakeet, Whisper or Apple Speech. No limit.", on: true)
            row("Your own ElevenLabs key", "Billed by ElevenLabs.", on: true)
            row("Diduny Cloud: live text and translation", "2 free cloud hours each month with an account.", on: false, last: true)
        }
    }

    private func row(_ title: LocalizedStringKey, _ caption: LocalizedStringKey, on: Bool, last: Bool = false) -> some View {
        SettingsLineRow(title: title, caption: caption, showsHairline: !last) {
            Text(on ? LocalizedStringKey("On") : LocalizedStringKey("Needs an account"))
                .font(DS.Font.body)
                .foregroundStyle(on ? DS.Palette.ok : DS.Palette.secondary)
        }
    }
}
