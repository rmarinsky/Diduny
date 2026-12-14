import SwiftUI

/// Adds an email to an account made through Telegram: an address, then the code sent to it.
struct AddEmailRow: View {
    let authService: AuthService
    /// Why the email is asked for, shown under the field.
    let reason: LocalizedStringKey
    /// Keeps accessibility identifiers unique when two rows share a screen.
    var identifierPrefix = "account"
    var onAdded: () -> Void = {}

    @State private var email = ""
    @State private var code = ""
    @State private var codeSent = false
    @State private var isWorking = false
    @State private var errorMessage: String?
    /// The email opens another account the person proved owning: they can join the two.
    @State private var mergeTicket: AccountMergeTicket?
    @Environment(\.joinAccounts) private var joinAccounts

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if codeSent {
                SettingsLineRow(
                    title: "Enter the code sent to \(email).",
                    caption: "Diduny checks the code when you type the sixth digit.",
                    kind: .button,
                    showsHairline: false
                ) {
                    TextField("6-digit code", text: $code)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.oneTimeCode)
                        .autocorrectionDisabled()
                        .frame(width: 140)
                        .accessibilityLabel("Code from the email")
                        .accessibilityIdentifier("\(identifierPrefix).addEmailCode")
                    Button("Resend Code", action: send)
                        .buttonStyle(.bordered)
                        .disabled(isWorking)
                        .accessibilityIdentifier("\(identifierPrefix).addEmailResend")
                    Button("Change email") {
                        codeSent = false
                        code = ""
                        errorMessage = nil
                    }
                    .buttonStyle(.bordered)
                    .accessibilityIdentifier("\(identifierPrefix).addEmailChange")
                }
            } else {
                SettingsLineRow(title: "Add an email", caption: reason, kind: .button, showsHairline: false) {
                    TextField("Your email address", text: $email)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.emailAddress)
                        .onSubmit(send)
                        .frame(width: 200)
                        .accessibilityLabel("Email address")
                        .accessibilityIdentifier("\(identifierPrefix).addEmail")
                    Button("Send Code", action: send)
                        .buttonStyle(.borderedProminent)
                        .tint(DS.Palette.accent)
                        .disabled(!AuthService.isValidEmail(email) || isWorking)
                        .accessibilityIdentifier("\(identifierPrefix).addEmailSend")
                }
            }
            if isWorking {
                ProgressView().controlSize(.small).padding(.bottom, 9)
                    .accessibilityLabel(codeSent ? "Checking the code" : "Sending the code")
            }
            if let errorMessage {
                Text(errorMessage).font(DS.Font.meta).foregroundStyle(DS.Palette.no).padding(.bottom, 9)
            }
            if let mergeTicket, let joinAccounts {
                HStack(spacing: DS.Space.sm) {
                    Button("Join accounts…") {
                        joinAccounts(AccountMergeRequest(ticket: mergeTicket, origin: .email, retry: send))
                    }
                    .buttonStyle(.borderedProminent)
                    .tint(DS.Palette.accent)
                    .accessibilityIdentifier("\(identifierPrefix).joinAccounts")
                    Button("Use another email") {
                        codeSent = false
                        email = ""
                        code = ""
                        errorMessage = nil
                        self.mergeTicket = nil
                    }
                    .buttonStyle(.bordered)
                }
                .padding(.bottom, 9)
            }
            // Under the message and the join offer: they belong to this row.
            Rectangle().fill(DS.Palette.line).frame(height: 1)
        }
        // A message about the old account goes after a join.
        .onChange(of: authService.accountID) { _, _ in
            errorMessage = nil
            mergeTicket = nil
        }
        .onChange(of: code) { _, value in
            let digits = String(value.filter { $0.isASCII && $0.isNumber }.prefix(6))
            if digits != value { code = digits }
            if digits.count == 6 { verify() }
        }
    }

    private func send() {
        guard !isWorking, AuthService.isValidEmail(email) else { return }
        run {
            try await authService.addEmailSend(email: email)
            codeSent = true
        }
    }

    private func verify() {
        guard !isWorking, code.count == 6 else { return }
        run {
            try await authService.addEmailVerify(email: email, code: code)
            onAdded()
        } onError: {
            code = ""
        }
    }

    private func run(_ action: @escaping () async throws -> Void, onError: @escaping () -> Void = {}) {
        isWorking = true
        errorMessage = nil
        mergeTicket = nil
        Task {
            defer { isWorking = false }
            do { try await action() } catch let offer as AccountMergeOffered where joinAccounts != nil {
                errorMessage = offer.message
                mergeTicket = offer.ticket
                onError()
            } catch is AccountMergeOffered {
                // No page here can show the join (onboarding).
                errorMessage = String(localized: "This email belongs to another Diduny account.")
                onError()
            } catch {
                errorMessage = error.localizedDescription
                onError()
            }
        }
    }
}
