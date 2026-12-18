@testable import Diduny
import ApplicationServices
import Foundation
import Testing

/// CAL-4: the page walk asks the page URL once per 32 buttons or links and still keeps two pages apart.
struct BrowserReaderWalkTests {
    /// A fake page: node 0 is the root; 5 000 nodes, every 5th a button (1 000 buttons).
    private struct Tree {
        let size = 5000
        func children(_ node: Int) -> [Int]? {
            let first = node * 10 + 1
            guard first < size else { return nil }
            return Array(first..<min(first + 10, size))
        }
        func role(_ node: Int) -> String { node > 0 && node % 5 == 0 ? (node % 10 == 0 ? "AXLink" : "AXButton") : "AXGroup" }
        func label(_ node: Int) -> String { "10:\(node % 60) row \(node)" }
    }

    private let url = URL(string: "https://calendar.google.com/calendar/r/week")!

    private func walk(_ tree: Tree, interval: Int = BrowserReader.urlCheckInterval,
                      pageURL: @escaping (Int) -> URL?) throws -> (BrowserWalkResult, Int) {
        var asked = 0
        let result = try BrowserReader.walk(
            root: 0, children: tree.children, role: tree.role, label: tree.label,
            link: { _ in URL(string: "https://meet.google.com/abc-defg-hij") },
            pageURL: { asked += 1; return pageURL(asked) },
            expected: url, isOtherWebArea: { _ in false }, check: {}, urlCheckInterval: interval
        )
        return (result, asked)
    }

    @Test func asksThePageURLOncePer32Elements() throws {
        let (result, asked) = try walk(Tree()) { _ in url }
        #expect(result.nodes.count == 999)
        #expect(asked <= 1000 / 32 + 2)
        #expect(!result.incomplete)
    }

    @Test func aNavigationMidWalkThrowsChanged() {
        let other = URL(string: "https://calendar.google.com/calendar/r/month")!
        #expect(throws: BrowserReader.Failure.changed) {
            _ = try walk(Tree()) { asked in asked >= 500 / 32 ? other : url }
        }
    }

    @Test func aMissingURLKeepsTheRowsCollectedSoFar() throws {
        let (result, _) = try walk(Tree()) { asked in asked >= 500 / 32 ? nil : url }
        #expect(result.incomplete)
        #expect(result.stoppedEarly)
        #expect(!result.nodes.isEmpty)
        #expect(result.nodes.count < 999)
    }

    @Test func sameNodesAsAWalkThatChecksEveryElement() throws {
        let (cheap, _) = try walk(Tree()) { _ in url }
        let (reference, asked) = try walk(Tree(), interval: 1) { _ in url }
        #expect(asked == 999)
        #expect(cheap.nodes.map(\.label) == reference.nodes.map(\.label))
        #expect(cheap.nodes.map(\.role) == reference.nodes.map(\.role))
        #expect(cheap.nodes.map(\.url) == reference.nodes.map(\.url))
        #expect(cheap.count == reference.count)
        #expect(cheap.candidates == reference.candidates)
    }
}
