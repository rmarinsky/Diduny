import SwiftUI

enum AccountMergeOrigin {
    case email, google, telegram
}

/// A join for the Account page to open: the ticket, where it came from, and how to get a new one.
struct AccountMergeRequest: Identifiable {
    let ticket: AccountMergeTicket
    let origin: AccountMergeOrigin
    /// Gets a new ticket (a new email code, Google again); nil for a ticket from the Telegram bot.
    var retry: (() -> Void)?
    var id: String { ticket.ticket }
}

extension EnvironmentValues {
    /// Opens the join sheet; nil where no page shows it (onboarding).
    @Entry var joinAccounts: ((AccountMergeRequest) -> Void)?
}

/// "Join your two Diduny accounts": both accounts, the one to keep, and what moves.
struct AccountMergeSheet: View {
    let request: AccountMergeRequest
    let authService: AuthService
    let onJoined: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var choice: AccountMergeChoice?
    @State private var error: AccountMergeError?
    @State private var isWorking = false

    private static let supportURL = URL(string: "mailto:newromka@gmail.com?subject=Diduny%20join%20accounts")!

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if let choice, choice.isBlocked {
                blocked(choice)
            } else {
                join
            }
        }
        .padding(28)
        .frame(width: 520)
        .task { await load() }
        .onChange(of: error) { _, error in
            if let error { AccessibilityNotification.Announcement(message(error)).post() }
        }
    }

    // MARK: - Join

    @ViewBuilder
    private var join: some View {
        OnboardingHeading(
            title: "Join your two Diduny accounts",
            subtitle: choice?.canPick == false
                ? "Your Telegram opens another Diduny account. You confirmed the join in the bot. The account on this Mac stays."
                : "Pick the account to keep. The other one moves into it."
        )
        VStack(alignment: .leading, spacing: 0) {
            if let choice {
                row(choice.preview.current, keep: .current, choice: choice)
                row(choice.preview.other, keep: .other, choice: choice)
            } else if isWorking {
                ProgressView().controlSize(.small).padding(.vertical, 9).accessibilityLabel("Loading the accounts")
            }
            if let error {
                Text(message(error)).font(DS.Font.meta).foregroundStyle(DS.Palette.no)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.vertical, 9)
                    .accessibilityIdentifier("merge.error")
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .onboardingCard()
        if let choice {
            VStack(alignment: .leading, spacing: DS.Space.xs) {
                bullet(String(localized: "Sign-in methods of both accounts open \(name(choice.kept))."))
                bullet(String(localized: "Minutes and grants of \(name(choice.closing)) move to it. Its plan moves too when the kept account has none."))
                bullet(String(localized: "\(name(choice.closing)) closes."))
                bullet(String(localized: "Meetings and notes stay on this Mac. They are not on the server."))
            }
        }
        HStack {
            Spacer()
            Button("Cancel") { dismiss() }.buttonStyle(.bordered).keyboardShortcut(.cancelAction)
            if error == .expired {
                if let retry = request.retry {
                    DidunyPrimaryButton(
                        title: request.origin == .google ? "Link Google again" : "Send a new code",
                        isEnabled: true
                    ) {
                        dismiss()
                        retry()
                    }
                }
            } else if let choice {
                DidunyPrimaryButton(title: "Join into \(name(choice.kept))", isEnabled: !isWorking, action: joinAccounts)
                    .keyboardShortcut(.defaultAction)
                    .accessibilityIdentifier("merge.join")
            } else if error != nil {
                DidunyPrimaryButton(title: "Try again", isEnabled: !isWorking) { Task { await load() } }
            }
        }
    }

    /// The onboarding signed-in row; the kept account has the checkmark.
    private func row(_ account: AccountMergeSummary, keep: AccountMergeKeep, choice: AccountMergeChoice) -> some View {
        let selected = choice.keep == keep
        return VStack(spacing: 0) {
            Button { self.choice?.keep = keep } label: {
                AccountIdentityRow(
                    avatar: AccountAvatar(account: nil, email: name(account)),
                    title: name(account),
                    details: [
                        String(localized: "\(plan(account)). \(AccountPlanText.minutes(account.usageMsThisPeriod)) min this month."),
                        String(localized: "Signs in with: \(methods(account)). Since \(since(account))."),
                    ]
                ) {
                    if keep == .current {
                        Text("This Mac").font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
                    }
                    if choice.canPick {
                        Image(systemName: selected ? "checkmark.circle.fill" : "circle")
                            .font(.system(size: 16))
                            .foregroundStyle(selected ? DS.Palette.accent : DS.Palette.secondary)
                            .accessibilityHidden(true)
                    }
                }
                .padding(.vertical, 9)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(!choice.canPick || isWorking)
            .accessibilityAddTraits(selected ? .isSelected : [])
            if keep == .current {
                Rectangle().fill(DS.Palette.line).frame(height: 1)
            }
        }
    }

    private func bullet(_ text: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: DS.Space.sm) {
            Text(verbatim: "•").accessibilityHidden(true)
            Text(verbatim: text).fixedSize(horizontal: false, vertical: true)
        }
        .font(DS.Font.meta)
        .foregroundStyle(DS.Palette.text)
    }

    // MARK: - Both paid

    @ViewBuilder
    private func blocked(_ choice: AccountMergeChoice) -> some View {
        OnboardingHeading(
            title: "Both accounts have a paid plan",
            subtitle: "Diduny does not join them on its own, so that no paid time is lost. Write to support, and we join them for you."
        )
        VStack(alignment: .leading, spacing: 0) {
            ForEach([choice.preview.current, choice.preview.other], id: \.id) { account in
                AccountIdentityRow(
                    avatar: AccountAvatar(account: nil, email: name(account)),
                    title: name(account),
                    details: [plan(account)]
                ) {}
                    .padding(.vertical, 9)
                if account.id == choice.preview.current.id {
                    Rectangle().fill(DS.Palette.line).frame(height: 1)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .onboardingCard()
        HStack {
            Spacer()
            Button("Cancel") { dismiss() }.buttonStyle(.bordered).keyboardShortcut(.cancelAction)
            DidunyPrimaryButton(title: "Write to support", isEnabled: true) { NSWorkspace.shared.open(Self.supportURL) }
                .accessibilityIdentifier("merge.support")
        }
    }

    // MARK: - Actions

    private func load() async {
        guard !isWorking else { return }
        isWorking = true
        error = nil
        defer { isWorking = false }
        do {
            let preview = try await authService.accountMergePreview(request.ticket)
            choice = AccountMergeChoice(preview, keepsCurrentOnly: request.origin == .telegram)
        } catch let failure as AccountMergeError {
            error = failure
        } catch {
            self.error = .failed
        }
    }

    private func joinAccounts() {
        guard let choice, !isWorking else { return }
        isWorking = true
        error = nil
        Task {
            defer { isWorking = false }
            do {
                try await authService.mergeAccounts(request.ticket, keep: choice.keep)
                onJoined()
                dismiss()
            } catch AccountMergeError.bothPaid {
                self.choice?.isBlocked = true
            } catch let failure as AccountMergeError {
                error = failure
            } catch {
                self.error = .failed
            }
        }
    }

    // MARK: - Text

    private func message(_ error: AccountMergeError) -> String {
        switch (error, request.origin) {
        case (.expired, .email):
            String(localized: "The check is older than 10 minutes. Get a new email code to join the accounts.")
        case (.expired, .google):
            String(localized: "The check is older than 10 minutes. Link Google again to join the accounts.")
        case (.expired, .telegram):
            String(localized: "The check is older than 10 minutes. Connect Telegram again to join the accounts.")
        case (.bothPaid, _), (.failed, _):
            String(localized: "Couldn't join the accounts. Nothing changed.")
        }
    }

    private func name(_ account: AccountMergeSummary) -> String {
        account.email ?? account.displayName ?? String(localized: "Diduny account")
    }

    private func plan(_ account: AccountMergeSummary) -> String {
        AccountPlanText.name(account.plan, unlimited: account.isUnlimited)
    }

    private func methods(_ account: AccountMergeSummary) -> String {
        account.methods.map { method in
            switch method {
            case "email": String(localized: "email code")
            case "google": "Google"
            case "telegram": "Telegram"
            default: method
            }
        }.joined(separator: ", ")
    }

    private func since(_ account: AccountMergeSummary) -> String {
        Date(timeIntervalSince1970: TimeInterval(account.createdAt) / 1000).formatted(.dateTime.month(.wide).year())
    }
}

/// Plan name and minutes as the join sheet and Settings > Account show them.
enum AccountPlanText {
    static func name(_ plan: String, unlimited: Bool) -> String {
        if unlimited { return String(localized: "Unlimited") }
        return switch plan {
        case "pro": String(localized: "Pro")
        case "support": String(localized: "Support")
        case "cloud": String(localized: "Cloud")
        default: String(localized: "Free")
        }
    }

    /// Rounded to the nearest minute.
    static func minutes(_ ms: Int64) -> Int {
        Int((ms + 30000) / 60000)
    }
}
