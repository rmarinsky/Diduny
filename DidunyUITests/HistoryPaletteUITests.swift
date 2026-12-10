import XCTest

/// The clipboard history window (⌥⌘H). Runs on CI only (`DIDUNY_UI_TESTS=1`).
final class HistoryPaletteUITests: DidunyUITestCase {
    /// Roman, 2026-12-04: Up and Down moved the selection, but Return pasted only while the search
    /// field had the focus. Return must paste the selected row also when the field does not have it.
    func testReturnPastesTheSelectedRowAlsoWhenTheSearchFieldHasNoFocus() {
        launchApp(onboardingCompleted: true, profile: LaunchProfile.standard.adding("--ui-testing-clipboard=sample"))
        app.typeKey("h", modifierFlags: [.command, .option])
        let palette = waitForElement(clipboardHistoryPalette())
        let search = palette.textFields.firstMatch
        waitForElement(search)

        // A click on the footer takes the focus from the search field.
        let footer = waitForElement(palette.descendants(matching: .any).matching(identifier: "historyPalette.footerCount").firstMatch)
        footer.click()
        // The focus moves a moment after the click; reading it at once failed on CI now and then.
        waitForElement(search, toMatch: "hasKeyboardFocus == false", timeout: 3)

        palette.typeKey(.downArrow, modifierFlags: [])
        palette.typeKey(.return, modifierFlags: [])

        waitForDisappearance(palette)
        XCTAssertEqual(probe()["pasteCount"] as? Int, 1, "Return did not paste the selected row")
    }
}
