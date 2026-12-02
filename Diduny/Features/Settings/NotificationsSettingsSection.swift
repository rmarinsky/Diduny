import SwiftUI

/// Account > Notifications: what the Diduny bot writes to the linked Telegram.
/// Shown only once Telegram is linked; messages have nowhere to go otherwise.
struct NotificationsSettingsSection: View {
    let authService: AuthService
    var service: NotificationPrefsService = .shared

    var body: some View {
        VStack(spacing: 0) {
            if authService.telegramLink?.linked == true {
                GeneralGroup(heading: "Notifications") {
                    ForEach(NotificationPrefsService.Kind.allCases) { kind in
                        SettingsLineRow(
                            title: title(kind),
                            caption: caption(kind),
                            kind: .toggle,
                            showsHairline: kind != NotificationPrefsService.Kind.allCases.last
                        ) {
                            SettingsSwitch(title: title(kind), isOn: Binding(
                                get: { service.prefs?[kind] ?? false },
                                set: { value in Task { await service.set(kind, value) } }
                            ))
                            .disabled(service.prefs == nil)
                            .accessibilityIdentifier("notifications.\(kind.rawValue)")
                        }
                    }
                    if let error = service.errorMessage {
                        Text(error).font(DS.Font.meta).foregroundStyle(DS.Palette.no).padding(.vertical, 9)
                    }
                }
                .task { await service.refresh() }
            }
        }
        .onChange(of: authService.accountID) { _, _ in service.reset() }
    }

    private func title(_ kind: NotificationPrefsService.Kind) -> LocalizedStringKey {
        switch kind {
        case .quotaLow: "Cloud hours running out"
        case .quotaExhausted: "Cloud hours used up"
        case .billingFailed: "Payment problems"
        case .subscriptionEnding: "Subscription ending"
        case .news: "News"
        }
    }

    private func caption(_ kind: NotificationPrefsService.Kind) -> LocalizedStringKey {
        switch kind {
        case .quotaLow: "When 15 minutes of cloud time are left this month."
        case .quotaExhausted: "When this month's cloud time is used up."
        case .billingFailed: "When a renewal charge doesn't go through."
        case .subscriptionEnding: "Three days before a cancelled subscription ends."
        case .news: "Big updates, every few weeks at most."
        }
    }
}
