import XCTest

/// Base for Diduny UI tests: launches the app in a known state, waits for
/// expected UI instead of sleeping, and attaches a screenshot of every test.
class DidunyUITestCase: XCTestCase {
    /// Nothing listens here, so cloud calls fail fast instead of reaching production.
    static let unreachableProxyURL = "http://127.0.0.1:9"
    static let defaultTimeout: TimeInterval = 15

    private(set) var app: XCUIApplication!
    /// Last bridge command number (`bridge(_:_:)`).
    var bridgeSequence = 0

    override func setUpWithError() throws {
        // UI tests take over the screen, so they run only on CI (`DIDUNY_UI_TESTS=1`).
        try XCTSkipUnless(ProcessInfo.processInfo.environment["DIDUNY_UI_TESTS"] == "1", "UI tests run on CI only")
        continueAfterFailure = false
    }

    override func tearDownWithError() throws {
        if let app {
            let attachment = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
            attachment.name = "\(name) - final state"
            attachment.lifetime = .keepAlways
            add(attachment)
            app.terminate()
        }
    }

    /// - Parameters:
    ///   - freshInstall: wipes this build's settings, sign-in and library first.
    ///   - onboardingCompleted: skips the setup guide so the main window opens.
    @discardableResult
    func launchApp(
        freshInstall: Bool = true,
        onboardingCompleted: Bool = false,
        proxyURL: String = DidunyUITestCase.unreachableProxyURL,
        appearance: String? = nil,
        profile: LaunchProfile? = nil,
        open target: String? = nil,
        arguments: [String] = [],
        environment: [String: String] = [:]
    ) -> XCUIApplication {
        let app = XCUIApplication()
        app.launchArguments = [
            "-AppleLanguages", "(en)",
            "-AppleLocale", "en_US",
            "-proxyBaseURL", proxyURL,
            // An update alert would cover windows and take focus.
            "-SUEnableAutomaticChecks", "NO",
        ]
        if freshInstall {
            app.launchArguments.append("--ui-testing-reset")
        }
        if onboardingCompleted {
            app.launchArguments += ["-onboarding.completed", "YES", "-onboarding.version", "1"]
        }
        if let appearance {
            app.launchArguments += ["-AppleInterfaceStyle", appearance]
        }
        if let profile {
            app.launchArguments += profile.flags
            app.launchEnvironment["DIDUNY_UI_TEST_SEED"] = profile.seedJSON
        }
        if let target {
            app.launchArguments.append("--ui-testing-open=\(target)")
        }
        app.launchArguments += arguments
        app.launchEnvironment.merge(environment) { _, new in new }
        app.launch()
        self.app = app
        return app
    }

    /// Fails the test unless `element` appears within `timeout`.
    @discardableResult
    func waitForElement(
        _ element: XCUIElement,
        timeout: TimeInterval = DidunyUITestCase.defaultTimeout,
        _ message: String? = nil,
        file: StaticString = #filePath,
        line: UInt = #line
    ) -> XCUIElement {
        XCTAssertTrue(
            element.waitForExistence(timeout: timeout),
            message ?? "Timed out waiting for \(element)",
            file: file,
            line: line
        )
        return element
    }

    /// Fails the test unless `predicate` holds for `element` within `timeout`,
    /// e.g. `"isEnabled == false"` or `"label == 'Sign in'"`.
    func waitForElement(
        _ element: XCUIElement,
        toMatch predicate: String,
        timeout: TimeInterval = DidunyUITestCase.defaultTimeout,
        file: StaticString = #filePath,
        line: UInt = #line
    ) {
        let expectation = XCTNSPredicateExpectation(predicate: NSPredicate(format: predicate), object: element)
        guard XCTWaiter().wait(for: [expectation], timeout: timeout) != .completed else { return }
        // Read attributes only when the element is there; a missing element would raise a second error.
        let state = element.exists ? "label=\(element.label), value=\(String(describing: element.value))" : "element missing"
        XCTFail("\(element) never matched \(predicate); \(state)", file: file, line: line)
    }

    /// Fails the test unless `element` disappears within `timeout`.
    func waitForDisappearance(
        _ element: XCUIElement,
        timeout: TimeInterval = DidunyUITestCase.defaultTimeout,
        file: StaticString = #filePath,
        line: UInt = #line
    ) {
        waitForElement(element, toMatch: "exists == false", timeout: timeout, file: file, line: line)
    }

    /// Scrolls the scroll view under `container` by the distance between their centres, then waits
    /// until `element` is hittable. One computed scroll, no retry loop.
    func scrollIntoView(
        _ element: XCUIElement,
        in container: XCUIElement,
        file: StaticString = #filePath,
        line: UInt = #line
    ) {
        waitForElement(element, file: file, line: line)
        guard !element.isHittable else { return }
        // Aim at the upper quarter, not the middle: on the 768 pt CI screen the window's lower part sits
        // behind the Dock, so an element scrolled to the container's middle can still be covered.
        let target = container.frame.minY + container.frame.height / 4
        container.scroll(byDeltaX: 0, deltaY: target - element.frame.midY)
        waitForElement(element, toMatch: "isHittable == true", file: file, line: line)
    }

    /// Clipboard History is a borderless panel: XCTest `windows[title]` does not see it.
    /// The panel and the SwiftUI root share identifier `historyPalette`.
    func clipboardHistoryPalette() -> XCUIElement {
        // The panel window and its SwiftUI root both carry the id; the first is the window.
        app.descendants(matching: .any).matching(identifier: "historyPalette").firstMatch
    }

    /// The static text with `identifier` showing `text`. SwiftUI on macOS exposes
    /// a Text's string as the element's value, not its label.
    func text(_ text: String, identifier: String, in container: XCUIElement) -> XCUIElement {
        container.staticTexts
            .matching(NSPredicate(format: "identifier == %@ AND value == %@", identifier, text))
            .firstMatch
    }

    /// Waits until the element with `identifier` shows `text`. A header (panel title) carries its
    /// string as the label, other SwiftUI text as the value.
    func waitForText(
        _ text: String,
        identifier: String,
        in container: XCUIElement,
        file: StaticString = #filePath,
        line: UInt = #line
    ) {
        let element = container.descendants(matching: .any)[identifier]
        waitForElement(element, toMatch: "label == '\(text)' OR value == '\(text)'", file: file, line: line)
    }
}
