import XCTest

/// The clipboard history window (⌥⌘H). Runs on CI only (`DIDUNY_UI_TESTS=1`).
final class HistoryPaletteUITests: DidunyUITestCase {
    /// Roman, 2026-12-04: Up and Down moved the selection, but Return pasted only while the search
    /// field had the focus. Return must paste the selected row also when the field does not have it.
    func testReturnPastesTheSelectedRowAlsoWhenTheSearchFieldHasNoFocus() {
        launchApp(onboardingCompleted: true, profile: LaunchProfile.standard.adding("--ui-testing-clipboard=sample"))
        app.typeKey("h", modifierFlags: [.command, .option])
        let palette = waitForElement(app.windows["Clipboard history"])
        let search = palette.textFields.firstMatch
        waitForElement(search)

        // A click on the footer takes the focus from the search field.
        palette.staticTexts.matching(NSPredicate(format: "value CONTAINS 'item(s)' OR label CONTAINS 'item(s)'")).firstMatch.click()
        XCTAssertFalse(search.value(forKey: "hasKeyboardFocus") as? Bool ?? true, "Precondition: the search field still has the focus")

        palette.typeKey(.downArrow, modifierFlags: [])
        palette.typeKey(.return, modifierFlags: [])

        waitForDisappearance(palette)
        XCTAssertEqual(probe()["pasteCount"] as? Int, 1, "Return did not paste the selected row")
    }
}
