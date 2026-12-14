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
        VStack(alignment: .leading, spacing: DS.Space.md) {
            if let choice, choice.isBlocked {
                blocked(choice)
            } else {
                join
            }
        }
        .padding(DS.Space.xl)
        .frame(width: 480)
        .task { await load() }
        .onChange(of: error) { _, error in
            if let error { AccessibilityNotification.Announcement(message(error)).post() }
        }
    }

    // MARK: - Join

    @ViewBuilder
    private var join: some View {
        Text("Join your two Diduny accounts").font(DS.Font.groupHeading)
        if let choice {
            Text(choice.canPick
                ? "Pick the account to keep. The other one moves into it."
                : "Your Telegram opens another Diduny account. You confirmed the join in the bot. The account on this Mac stays.")
                .font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
            row(choice.preview.current, keep: .current, choice: choice)
            row(choice.preview.other, keep: .other, choice: choice)
            VStack(alignment: .leading, spacing: DS.Space.xs) {
                bullet(String(localized: "Sign-in methods of both accounts open \(name(choice.kept))."))
                bullet(String(localized: "Minutes and grants of \(name(choice.closing)) move to it. Its plan moves too when the kept account has none."))
                bullet(String(localized: "\(name(choice.closing)) closes."))
                bullet(String(localized: "Meetings and notes stay on this Mac. They are not on the server."))
            }
        } else if isWorking {
            ProgressView().controlSize(.small).accessibilityLabel("Loading the accounts")
        }
        if let error {
            Text(message(error)).font(DS.Font.meta).foregroundStyle(DS.Palette.no)
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityIdentifier("merge.error")
        }
        HStack {
            Spacer()
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            if error == .expired {
                if let retry = request.retry {
                    Button(request.origin == .google ? LocalizedStringKey("Link Google again") : LocalizedStringKey("Send a new code")) {
                        dismiss()
                        retry()
                    }
                    .buttonStyle(.borderedProminent).tint(DS.Palette.accent)
                }
            } else if let choice {
                Button(String(localized: "Join into \(name(choice.kept))"), action: joinAccounts)
                    .buttonStyle(.borderedProminent).tint(DS.Palette.accent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(isWorking)
                    .accessibilityIdentifier("merge.join")
            } else if error != nil {
                Button("Try again") { Task { await load() } }
                    .buttonStyle(.borderedProminent).tint(DS.Palette.accent)
                    .disabled(isWorking)
            }
        }
    }

    private func row(_ account: AccountMergeSummary, keep: AccountMergeKeep, choice: AccountMergeChoice) -> some View {
        let selected = choice.keep == keep
        return Button { self.choice?.keep = keep } label: {
            HStack(alignment: .top, spacing: DS.Space.sm) {
                if choice.canPick {
                    Image(systemName: selected ? "largecircle.fill.circle" : "circle")
                        .foregroundStyle(selected ? DS.Palette.accent : DS.Palette.secondary)
                        .accessibilityHidden(true)
                }
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: DS.Space.xs) {
                        Text(verbatim: name(account)).font(DS.Font.headline).foregroundStyle(DS.Palette.text)
                        if keep == .current {
                            Text("This Mac").font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
                        }
                    }
                    Text(String(localized: "\(plan(account)). \(minutes(account)) min this month."))
                    Text(String(localized: "Signs in with: \(methods(account)). Since \(since(account))."))
                }
                .font(DS.Font.meta)
                .foregroundStyle(DS.Palette.secondary)
                Spacer(minLength: 0)
            }
            .padding(DS.Space.sm)
            .background(RoundedRectangle(cornerRadius: DS.Radius.field)
                .strokeBorder(selected ? DS.Palette.accent : DS.Palette.cardBorder))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(!choice.canPick || isWorking)
        .accessibilityAddTraits(selected ? .isSelected : [])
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
        Text("Both accounts have a paid plan").font(DS.Font.groupHeading)
        ForEach([choice.preview.current, choice.preview.other], id: \.id) { account in
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: name(account)).font(DS.Font.headline).foregroundStyle(DS.Palette.text)
                Text(verbatim: plan(account)).font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
            }
        }
        Text("Diduny does not join them on its own, so that no paid time is lost. Write to support, and we join them for you.")
            .font(DS.Font.meta).foregroundStyle(DS.Palette.secondary)
            .fixedSize(horizontal: false, vertical: true)
        HStack {
            Spacer()
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Write to support") { NSWorkspace.shared.open(Self.supportURL) }
                .buttonStyle(.borderedProminent).tint(DS.Palette.accent)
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
        if account.isUnlimited { return String(localized: "Unlimited") }
        return switch account.plan {
        case "pro": String(localized: "Pro")
        case "support": String(localized: "Support")
        case "cloud": String(localized: "Cloud")
        default: String(localized: "Free")
        }
    }

    private func minutes(_ account: AccountMergeSummary) -> Int {
        Int((account.usageMsThisPeriod + 30000) / 60000)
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
