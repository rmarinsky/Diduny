import Foundation

/// A ticket to join two accounts of one person; the server gives it for 10 minutes.
nonisolated struct AccountMergeTicket: Decodable, Equatable {
    let ticket: String
    let expiresAt: Int64

    /// The `merge` of a 409 "taken" body. Only present when the caller proved owning both accounts.
    static func fromConflict(_ data: Data) -> AccountMergeTicket? {
        struct Conflict: Decodable { let merge: AccountMergeTicket? }
        return (try? JSONDecoder().decode(Conflict.self, from: data))?.merge
    }
}

nonisolated enum AccountMergeKeep: String, Codable {
    /// The account signed in on this Mac.
    case current
    case other
}

nonisolated struct AccountMergeSummary: Decodable, Equatable {
    let id: String
    let displayName: String?
    let email: String?
    let plan: String
    let isUnlimited: Bool
    let usageMsThisPeriod: Int64
    let methods: [String]
    let createdAt: Int64
}

nonisolated struct AccountMergePreview: Decodable, Equatable {
    let current: AccountMergeSummary
    let other: AccountMergeSummary
    let suggestedKeep: AccountMergeKeep
    /// `both_paid`, or nil.
    let blocker: String?
}

/// The join sheet's choice: the suggested account first; any blocker stops the join in the app.
nonisolated struct AccountMergeChoice: Equatable {
    let preview: AccountMergePreview
    var keep: AccountMergeKeep
    /// False for a ticket from the Telegram bot: the server keeps only this Mac's account then.
    let canPick: Bool
    /// From the preview, or from a join that answered 409 both_paid.
    var isBlocked: Bool

    init(_ preview: AccountMergePreview, keepsCurrentOnly: Bool = false) {
        self.preview = preview
        canPick = !keepsCurrentOnly
        keep = keepsCurrentOnly ? .current : preview.suggestedKeep
        isBlocked = preview.blocker != nil
    }

    var kept: AccountMergeSummary { keep == .current ? preview.current : preview.other }
    var closing: AccountMergeSummary { keep == .current ? preview.other : preview.current }
}

nonisolated enum AccountMergeError: Error, Equatable {
    case expired, bothPaid, failed
}
