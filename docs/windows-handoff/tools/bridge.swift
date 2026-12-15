import Foundation
// Posts a Diduny UI-test bridge command: bridge '<json>'
DistributedNotificationCenter.default().postNotificationName(
    Notification.Name("ua.com.rmarinsky.diduny.dev.bridge"), object: CommandLine.arguments[1], userInfo: nil, deliverImmediately: true)
RunLoop.current.run(until: Date().addingTimeInterval(0.3))
