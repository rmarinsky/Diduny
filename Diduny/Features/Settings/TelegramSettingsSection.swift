import AppKit
import SwiftUI

/// Account > Sign-in methods, the Telegram row: link a Telegram account to the Diduny bot,
/// which answers voice messages sent or forwarded to it with their text. Hidden while the
/// server has no bot.
struct TelegramSettingsSection: View {
    let authService: AuthService
    @State private var isWorking = false
    @State private var errorMessage: String?

    var body: some View {
        // A VStack, not a Group: modifiers on an empty Group never run, and the
        // row is empty until the first read.
        VStack(alignment: .leading, spacing: 0) {
            if let link = authService.telegramLink {
                if link.linked {
                    SettingsLineRow(
                        title: "Telegram",
                        caption: linkedCaption(username: link.username),
                        kind: .button,
                        showsHairline: false
                    ) {
                        Button("Unlink") { run { try await authService.unlinkTelegram() } }
                            .buttonStyle(.bordered)
                            .disabled(isWorking)
                            .accessibilityIdentifier("account.unlinkTelegram")
                    }
                } else {
                    SettingsLineRow(
                        title: "Telegram",
                        caption: "Send or forward voice messages to the Diduny bot and get their text back. Uses your cloud hours.",
                        kind: .button,
                        showsHairline: false
                    ) {
                        if isWorking { ProgressView().controlSize(.small) }
                        Button("Connect") {
                            run { _ = NSWorkspace.shared.open(try await authService.telegramConnectURL()) }
                        }
                        .buttonStyle(.bordered)
                        .disabled(isWorking)
                        .accessibilityIdentifier("account.linkTelegram")
                    }
                }
                if let errorMessage {
                    Text(errorMessage).font(DS.Font.meta).foregroundStyle(DS.Palette.no).padding(.bottom, 9)
                }
            }
        }
        .task { await authService.refreshTelegramLink() }
        // The link completes in Telegram: read it again when the user comes back.
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            Task { await authService.refreshTelegramLink() }
        }
        // A message about the old state goes once the link changes.
        .onChange(of: authService.telegramLink) { _, _ in errorMessage = nil }
    }

    private func linkedCaption(username: String?) -> LocalizedStringKey {
        if let username { return "@\(username). Send or forward voice messages to the bot. It replies with text." }
        return "Send or forward voice messages to the bot. It replies with text."
    }

    private func run(_ action: @escaping () async throws -> Void) {
        errorMessage = nil
        isWorking = true
        Task {
            defer { isWorking = false }
            do { try await action() } catch { errorMessage = error.localizedDescription }
        }
    }
}
