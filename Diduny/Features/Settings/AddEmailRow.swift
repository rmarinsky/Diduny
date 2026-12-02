import SwiftUI

/// Adds an email to an account made through Telegram: an address, then the code sent to it.
struct AddEmailRow: View {
    let authService: AuthService
    /// Why the email is asked for, shown under the field.
    let reason: LocalizedStringKey
    var onAdded: () -> Void = {}

    @State private var email = ""
    @State private var code = ""
    @State private var codeSent = false
    @State private var isWorking = false
    @State private var errorMessage: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if codeSent {
                SettingsLineRow(
                    title: "Enter the code sent to \(email).",
                    caption: "Diduny checks the code when you type the sixth digit.",
                    kind: .button
                ) {
                    TextField("6-digit code", text: $code)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.oneTimeCode)
                        .autocorrectionDisabled()
                        .frame(width: 140)
                        .accessibilityLabel("Code from the email")
                        .accessibilityIdentifier("account.addEmailCode")
                    Button("Change email") {
                        codeSent = false
                        code = ""
                        errorMessage = nil
                    }
                    .buttonStyle(.bordered)
                }
            } else {
                SettingsLineRow(title: "Add an email", caption: reason, kind: .button) {
                    TextField("Your email address", text: $email)
                        .textFieldStyle(.roundedBorder)
                        .textContentType(.emailAddress)
                        .onSubmit(send)
                        .frame(width: 200)
                        .accessibilityLabel("Email address")
                        .accessibilityIdentifier("account.addEmail")
                    Button("Send Code", action: send)
                        .buttonStyle(.borderedProminent)
                        .tint(DS.Palette.accent)
                        .disabled(!AuthService.isValidEmail(email) || isWorking)
                        .accessibilityIdentifier("account.addEmailSend")
                }
            }
            if isWorking {
                ProgressView().controlSize(.small).padding(.vertical, 9).accessibilityLabel("Adding the email")
            }
            if let errorMessage {
                Text(errorMessage).font(DS.Font.meta).foregroundStyle(DS.Palette.no).padding(.vertical, 9)
            }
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
        Task {
            defer { isWorking = false }
            do { try await action() } catch {
                errorMessage = error.localizedDescription
                onError()
            }
        }
    }
}
