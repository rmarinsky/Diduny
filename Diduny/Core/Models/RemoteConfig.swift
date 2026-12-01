import Foundation

struct RemoteConfig: Codable {
    let version: Int?
    let messages: Messages?

    struct Messages: Codable {
        let maintenanceMessage: String?
    }
}
