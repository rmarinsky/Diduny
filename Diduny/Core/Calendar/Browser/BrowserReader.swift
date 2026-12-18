import AppKit
import ApplicationServices

// AX references are used only by the serialized worker, never concurrently.
struct BrowserTarget: @unchecked Sendable {
    let window: AXUIElement
    let pid: pid_t
    let url: URL
}

struct BrowserReadResult: Sendable {
    let target: BrowserTarget
    let snapshot: CalendarSnapshot
    let inspectedNodes: Int
    let eventCandidates: Int
    let incomplete: Bool
    /// The window title at the read (CAL-4: with the URL it tells whether the page may have changed).
    var title: String = ""
}

/// What one walk of the page collected.
struct BrowserWalkResult {
    var nodes: [PageNode] = []
    var count = 0
    var candidates = 0
    var incomplete = false
    var stoppedEarly = false
    var walkError: Error?
}

final class BrowserReader {
    let access: ReadAccess
    private var incompleteAttributes = false
    init(access: ReadAccess) { self.access = access }
    enum Failure: Error, LocalizedError {
        case permission, closed, noPage, changed
        /// CAL-4: a background read found the same page as the last full reads and did not walk it.
        case unchanged
        var errorDescription: String? {
            switch self {
            case .unchanged: return nil
            case .permission: return String(localized: "Allow Diduny Accessibility access in System Settings, then retry reading.")
            case .closed: return String(localized: "Open the selected browser and select its calendar tab.")
            case .noPage: return String(localized: "Could not read the active page. Open the calendar in the selected browser.")
            case .changed: return String(localized: "The named calendar window is not open. Restore that tab, or disconnect and connect the window again.")
            }
        }
    }

    /// - Parameter skip: asked with the window title, the page URL and whether the browser is in front,
    ///   before the walk; true throws `Failure.unchanged` (CAL-4).
    func read(bundleID: String, approved: Bool, target: BrowserTarget? = nil, profileName: String? = nil, saved: SavedConnection? = nil,
              skip: ((_ title: String, _ url: URL, _ frontmost: Bool) -> Bool)? = nil) throws -> BrowserReadResult {
        guard approved else { throw CalendarReadError.consentRequired }
        try access.check()
        guard AXIsProcessTrusted() else { throw Failure.permission }
        guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first else { throw Failure.closed }
        let root = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(root, 1)
        let window: AXUIElement
        if let target {
            guard target.pid == app.processIdentifier,
                  let windows = attribute(root, kAXWindowsAttribute) as? [AXUIElement],
                  windows.contains(where: { CFEqual($0, target.window) }) else { throw Failure.changed }
            window = target.window
        } else if let saved {
            let windows = attribute(root, kAXWindowsAttribute) as? [AXUIElement] ?? []
            let chrome = NativeProfiles(access: access)
            var candidates: [(AXUIElement, URL, String?, String)] = []
            for candidate in windows {
                let title = string(candidate, kAXTitleAttribute) ?? ""
                guard SavedConnection.matchesWindowTitle(title, name: saved.windowName),
                      let page = findPage(candidate), let url = pageURL(page) else { continue }
                candidates.append((candidate, url, chrome.profile(in: candidate, names: [saved.profileName]), title))
            }
            if let index = saved.matchingCandidate(urls: candidates.map { $0.1 }, profiles: candidates.map { $0.2 }, windowTitles: candidates.map { $0.3 }) {
                window = candidates[index].0
            } else {
                throw Failure.changed
            }
        } else {
            guard let selected = element(root, kAXFocusedWindowAttribute) ?? element(root, kAXMainWindowAttribute) else { throw Failure.noPage }
            window = selected
        }
        if let expected = saved?.profileName ?? profileName, !profileAllows(window, expected: expected, required: saved == nil) {
            throw NativeProfiles.Failure.mismatch
        }
        if let saved {
            try saved.validate()
            guard SavedConnection.matchesWindowTitle(string(window, kAXTitleAttribute) ?? "", name: saved.windowName) else { throw Failure.changed }
        }
        // Discover only the selected window's web area. Do not read text before validating its URL.
        guard let page = findPage(window), let url = pageURL(page) else { throw Failure.noPage }
        guard CalendarPage.provider(for: url) != nil else { throw CalendarReadError.wrongPage }
        if let target, !SavedConnection.sameCalendar(target.url, url) { throw Failure.changed }
        if let saved, !SavedConnection.sameCalendar(saved.calendarURL, url) { throw Failure.changed }
        let title = string(window, kAXTitleAttribute) ?? ""
        if let skip {
            let frontmost = NSWorkspace.shared.frontmostApplication?.processIdentifier == app.processIdentifier
            if skip(title, url, frontmost) { throw Failure.unchanged }
        }
        let walked = try Self.walk(
            root: page,
            children: { self.attribute($0, kAXChildrenAttribute) as? [AXUIElement] },
            role: { self.string($0, kAXRoleAttribute) ?? "" },
            label: { self.string($0, kAXDescriptionAttribute) ?? self.string($0, kAXTitleAttribute) ?? "" },
            link: { self.pageURL($0) },
            pageURL: { self.pageURL(page) },
            expected: url,
            isOtherWebArea: { !CFEqual($0, page) },
            check: { try self.access.check() }
        )
        let nodes = walked.nodes, count = walked.count, candidates = walked.candidates, incomplete = walked.incomplete
        if nodes.isEmpty, let walkError = walked.walkError { throw walkError }
        if !walked.stoppedEarly {
            guard let currentPage = findPage(window), CFEqual(currentPage, page), pageURL(currentPage) == url else { throw Failure.changed }
            if let expected = saved?.profileName ?? profileName, !profileAllows(window, expected: expected, required: saved == nil) {
                throw Failure.changed
            }
            try access.check()
        }
        let snapshot = try CalendarExtraction.read(approved: approved, pageURL: url) { nodes }
        return BrowserReadResult(target: BrowserTarget(window: window, pid: app.processIdentifier, url: url), snapshot: snapshot, inspectedNodes: count, eventCandidates: candidates, incomplete: incomplete || incompleteAttributes, title: title)
    }

    /// The page URL is read again for the first button or link, then for every 32nd (CAL-4); before, it was
    /// read for every one. A navigation in the middle is caught a few elements later or by the final check
    /// after the walk; both throw `.changed`, so rows of two pages never mix.
    static let urlCheckInterval = 32

    /// The walk of the page, generic over the node so tests can run it on a fake tree. Same logic as before
    /// CAL-4 except how often `pageURL` is asked.
    static func walk<Node>(
        root: Node,
        children: (Node) -> [Node]?,
        role: (Node) -> String,
        label: (Node) -> String,
        link: (Node) -> URL?,
        pageURL: () -> URL?,
        expected url: URL,
        isOtherWebArea: (Node) -> Bool,
        check: () throws -> Void,
        urlCheckInterval: Int = BrowserReader.urlCheckInterval
    ) throws -> BrowserWalkResult {
        var result = BrowserWalkResult()
        var stack: [(Node, Int)] = [(root, 0)]
        var checks = 0
        while let (node, depth) = stack.popLast() {
            do { try check() } catch is CancellationError { throw CancellationError() } catch {
                result.walkError = error
                result.incomplete = true
                result.stoppedEarly = true
                break
            }
            guard result.count < 12000 else { result.incomplete = true; break }
            result.count += 1
            let nodeRole = role(node)
            // Embedded documents are excluded: their contents are not the approved top-level page.
            if nodeRole == "AXWebArea", isOtherWebArea(node) { continue }
            if nodeRole == kAXButtonRole || nodeRole == "AXLink" {
                checks += 1
                if urlCheckInterval <= 1 || checks % urlCheckInterval == 1 {
                    // A missing URL here is the read budget running out, not a navigation. Keep the rows already collected.
                    guard let live = pageURL() else { result.incomplete = true; result.stoppedEarly = true; break }
                    guard live == url else { throw Failure.changed }
                }
                let text = label(node)
                if nodeRole == kAXButtonRole, text.contains(":") { result.candidates += 1 }
                result.nodes.append(PageNode(role: nodeRole, label: text, url: nodeRole == "AXLink" ? link(node) : nil))
            }
            if depth >= 60 { result.incomplete = true; continue }
            if let children = children(node) {
                stack.append(contentsOf: children.reversed().map { ($0, depth + 1) })
            }
        }
        return result
    }

    /// A restored window is already named. An unreadable profile control does not make it a different window.
    /// The first connect still has to see the chosen profile.
    private func profileAllows(_ window: AXUIElement, expected: String, required: Bool) -> Bool {
        let seen = NativeProfiles(access: access).profile(in: window, names: [expected])
        if seen == expected { return true }
        return seen == nil && !required
    }

    private func attribute(_ element: AXUIElement, _ key: String) -> CFTypeRef? {
        guard (try? access.check()) != nil else { return nil }
        var value: CFTypeRef?
        let status = AXUIElementCopyAttributeValue(element, key as CFString, &value)
        guard status == .success else {
            if status != .noValue && status != .attributeUnsupported { incompleteAttributes = true }
            return nil
        }
        return value
    }
    private func string(_ node: AXUIElement, _ key: String) -> String? {
        guard let value = attribute(node, key) as? String, !value.isEmpty else { return nil }
        return value
    }
    private func element(_ node: AXUIElement, _ key: String) -> AXUIElement? {
        guard let value = attribute(node, key), CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
        return (value as! AXUIElement)
    }
    private func pageURL(_ node: AXUIElement) -> URL? {
        guard let value = attribute(node, kAXURLAttribute) else { return nil }
        if let url = value as? URL { return url }
        if let text = value as? String { return URL(string: text) }
        return nil
    }
    private func findPage(_ window: AXUIElement) -> AXUIElement? {
        var queue: [(AXUIElement, Int)] = [(window, 0)], cursor = 0
        while cursor < queue.count, cursor < 400 {
            guard (try? access.check()) != nil else { return nil }
            let (node, depth) = queue[cursor]; cursor += 1
            if string(node, kAXRoleAttribute) == "AXWebArea" { return node }
            if depth < 15, let children = attribute(node, kAXChildrenAttribute) as? [AXUIElement] {
                queue.append(contentsOf: children.map { ($0, depth + 1) })
            }
        }
        return nil
    }
}
